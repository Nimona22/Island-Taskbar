using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Windows.System;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using Windows.Win32;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>Windows Calendar &amp; Notification Center handoff (Win+N), notification settings, and honest OD-014 live feed listener (US-018).</summary>
    internal sealed class Win32NotificationService : INotificationService
    {
        private const int VirtualKeyN = 0x4E;
        private const uint ErrorSuccess = 0;
        private const uint ErrorInsufficientBuffer = 122;
        private const uint AppModelErrorNoPackage = 15700;

        private readonly Func<nint> _owner;
        private readonly bool _hasPackageIdentity;
        private readonly object _gate = new();
        private UserNotificationListener? _listener;
        private bool _listenerSubscribed;
        private bool _disposed;
        private int _inFlight;
        private NotificationFeedSnapshot _currentFeed;

        internal Win32NotificationService(Func<nint> owner)
        {
            ArgumentNullException.ThrowIfNull(owner);
            _owner = owner;
            (_hasPackageIdentity, Capability) = ProbeCapability();
            _currentFeed = NotificationFeedSnapshot.FromCapability(Capability);
            if (_hasPackageIdentity && Capability.AccessStatus == NotificationAccessStatus.Available)
                EnsureListenerSubscribed();
        }

        public event EventHandler? FeedChanged;

        public NotificationSnapshot Capability { get; private set; }

        public NotificationFeedSnapshot CurrentFeed
        {
            get { lock (_gate) return _currentFeed; }
        }

        public async Task<ShellExperienceResult> OpenCalendarAndNotificationsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0) return new(ShellExperienceStatus.Busy);
            // Capture the HWND on the caller's UI context. The worker never reads a XAML object.
            try
            {
                nint owner = _owner();
                return await Win32ShellExperienceLauncher.DispatchShortcutAsync(
                    owner, VirtualKeyN, ShellShortcut.SendNotificationCenter, cancellationToken).ConfigureAwait(false);
            }
            finally { Volatile.Write(ref _inFlight, 0); }
        }

        public async Task<bool> OpenNotificationSettingsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await Launcher.LaunchUriAsync(new Uri("ms-settings:notifications"))
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification settings launch failed: {failure.GetType().Name}.");
                return false;
            }
        }

        public async Task<NotificationFeedSnapshot> RefreshFeedAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_hasPackageIdentity)
            {
                // APPMODEL_ERROR_NO_PACKAGE (15700): never call UserNotificationListener.Current unpackaged (OD-014).
                return UpdateFeed(NotificationFeedSnapshot.FromCapability(NotificationSnapshot.RequiresPackageIdentity));
            }

            if (_disposed) return CurrentFeed;

            try
            {
                UserNotificationListener listener = GetOrCreateListener();
                UserNotificationListenerAccessStatus status = listener.GetAccessStatus();
                if (status != UserNotificationListenerAccessStatus.Allowed)
                {
                    UnsubscribeListener();
                    NotificationSnapshot denied = NotificationSnapshot.AccessDenied;
                    Capability = denied;
                    return UpdateFeed(NotificationFeedSnapshot.FromCapability(denied));
                }

                EnsureListenerSubscribed();
                IReadOnlyList<UserNotification> raw = await listener.GetNotificationsAsync(NotificationKinds.Toast)
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);

                DateTimeOffset now = DateTimeOffset.Now;
                var items = ImmutableArray.CreateBuilder<UserNotificationItem>(raw.Count);
                foreach (UserNotification entry in raw)
                {
                    items.Add(MapNotification(entry, now));
                }

                ImmutableArray<UserNotificationItem> sorted = items
                    .OrderByDescending(static item => item.Timestamp)
                    .ThenByDescending(static item => item.Id)
                    .ToImmutableArray();

                var available = new NotificationSnapshot(true, NotificationAccessStatus.Available, null);
                Capability = available;
                return UpdateFeed(new NotificationFeedSnapshot(true, NotificationAccessStatus.Available, null, sorted));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification listener refresh failed: {failure.GetType().Name}.");
                UnsubscribeListener();
                NotificationSnapshot unavailable = NotificationSnapshot.Unavailable;
                Capability = unavailable;
                return UpdateFeed(NotificationFeedSnapshot.FromCapability(unavailable));
            }
        }

        public async Task<bool> RequestAccessAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_hasPackageIdentity || _disposed) return false;

            try
            {
                UserNotificationListener listener = GetOrCreateListener();
                UserNotificationListenerAccessStatus status = await listener.RequestAccessAsync()
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);

                if (status == UserNotificationListenerAccessStatus.Allowed)
                {
                    var available = new NotificationSnapshot(true, NotificationAccessStatus.Available, null);
                    Capability = available;
                    EnsureListenerSubscribed();
                    return true;
                }

                UnsubscribeListener();
                NotificationSnapshot denied = NotificationSnapshot.AccessDenied;
                Capability = denied;
                UpdateFeed(NotificationFeedSnapshot.FromCapability(denied));
                return false;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification listener access request failed: {failure.GetType().Name}.");
                return false;
            }
        }

        public Task<bool> DismissNotificationAsync(uint notificationId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_hasPackageIdentity || _disposed) return Task.FromResult(false);

            try
            {
                UserNotificationListener listener = GetOrCreateListener();
                if (listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed)
                    return Task.FromResult(false);

                listener.RemoveNotification(notificationId);
                lock (_gate)
                {
                    if (_currentFeed.IsLiveAccessSupported && !_currentFeed.Items.IsDefaultOrEmpty)
                    {
                        _currentFeed = _currentFeed with
                        {
                            Items = _currentFeed.Items.Where(item => item.Id != notificationId).ToImmutableArray()
                        };
                    }
                }
                return Task.FromResult(true);
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification dismiss failed: {failure.GetType().Name}.");
                return Task.FromResult(false);
            }
        }

        public Task<bool> ClearAllNotificationsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_hasPackageIdentity || _disposed) return Task.FromResult(false);

            try
            {
                UserNotificationListener listener = GetOrCreateListener();
                if (listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed)
                    return Task.FromResult(false);

                listener.ClearNotifications();
                lock (_gate)
                {
                    if (_currentFeed.IsLiveAccessSupported)
                    {
                        _currentFeed = _currentFeed with { Items = ImmutableArray<UserNotificationItem>.Empty };
                    }
                }
                return Task.FromResult(true);
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification clear-all failed: {failure.GetType().Name}.");
                return Task.FromResult(false);
            }
        }

        private UserNotificationListener GetOrCreateListener()
        {
            lock (_gate)
            {
                return _listener ??= UserNotificationListener.Current;
            }
        }

        private void EnsureListenerSubscribed()
        {
            if (!_hasPackageIdentity || _disposed) return;
            lock (_gate)
            {
                if (_disposed || _listenerSubscribed) return;
                UserNotificationListener listener = _listener ??= UserNotificationListener.Current;
                listener.NotificationChanged += OnListenerNotificationChanged;
                _listenerSubscribed = true;
            }
        }

        private void UnsubscribeListener()
        {
            lock (_gate)
            {
                if (!_listenerSubscribed || _listener is null) return;
                try
                {
                    _listener.NotificationChanged -= OnListenerNotificationChanged;
                }
                catch (Exception failure) when (failure is COMException or InvalidOperationException)
                {
                    Debug.WriteLine($"Notification listener unsubscribe failed: {failure.GetType().Name}.");
                }
                finally
                {
                    _listenerSubscribed = false;
                }
            }
        }

        private void OnListenerNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
        {
            if (!_disposed) FeedChanged?.Invoke(this, EventArgs.Empty);
        }

        private NotificationFeedSnapshot UpdateFeed(NotificationFeedSnapshot next)
        {
            lock (_gate)
            {
                _currentFeed = next;
                return _currentFeed;
            }
        }

        private static (bool HasPackageIdentity, NotificationSnapshot Capability) ProbeCapability()
        {
            try
            {
                using var process = Process.GetCurrentProcess();
                uint length = 0;
                uint result = (uint)PInvoke.GetPackageFullName(process.SafeHandle, ref length, Span<char>.Empty);
                // APPMODEL_ERROR_NO_PACKAGE (15700): unpackaged process (OD-014); avoid UserNotificationListener 0x80070490.
                if (result == AppModelErrorNoPackage)
                    return (false, NotificationSnapshot.RequiresPackageIdentity);
                if (result == ErrorSuccess || result == ErrorInsufficientBuffer)
                {
                    UserNotificationListenerAccessStatus status = UserNotificationListener.Current.GetAccessStatus();
                    return status == UserNotificationListenerAccessStatus.Allowed
                        ? (true, new NotificationSnapshot(true, NotificationAccessStatus.Available, null))
                        : (true, NotificationSnapshot.AccessDenied);
                }
                return (false, NotificationSnapshot.Unavailable);
            }
            catch (Exception failure) when (failure is InvalidOperationException or Win32Exception
                or UnauthorizedAccessException or COMException or NotSupportedException)
            {
                Debug.WriteLine($"Notification capability probe failed: {failure.GetType().Name}.");
                return (false, NotificationSnapshot.Unavailable);
            }
        }

        private static UserNotificationItem MapNotification(UserNotification entry, DateTimeOffset now)
        {
            string appName = "Notification";
            try
            {
                string? displayName = entry.AppInfo?.DisplayInfo?.DisplayName;
                if (!string.IsNullOrWhiteSpace(displayName))
                    appName = displayName.Trim();
            }
            catch (Exception failure) when (failure is COMException or InvalidOperationException or UnauthorizedAccessException)
            {
                // Transient or unpackaged toast senders may omit AppInfo metadata.
            }

            string title = string.Empty;
            string body = string.Empty;
            try
            {
                var binding = entry.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
                var textElements = binding?.GetTextElements();
                if (textElements is { Count: > 0 })
                {
                    title = textElements[0].Text?.Trim() ?? string.Empty;
                    if (textElements.Count > 1)
                    {
                        body = string.Join(" ", textElements
                            .Skip(1)
                            .Select(static element => element.Text?.Trim())
                            .Where(static text => !string.IsNullOrEmpty(text)));
                    }
                }
            }
            catch (Exception failure) when (failure is COMException or InvalidOperationException or ArgumentException)
            {
                // Fall back to empty title/body while preserving the notification identity and timestamp.
            }

            if (string.IsNullOrEmpty(title)) title = appName;
            DateTimeOffset timestamp = entry.CreationTime;
            return new UserNotificationItem(
                entry.Id,
                appName,
                title,
                body,
                timestamp,
                FormatTimestamp(timestamp, now));
        }

        private static string FormatTimestamp(DateTimeOffset timestamp, DateTimeOffset now)
        {
            DateTime local = timestamp.ToLocalTime().DateTime;
            DateTime localNow = now.ToLocalTime().DateTime;
            CultureInfo culture = CultureInfo.CurrentCulture;
            return local.Date == localNow.Date
                ? local.ToString("t", culture)
                : local.ToString("MMM d, t", culture);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            UnsubscribeListener();
        }
    }
}
