using System;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    /// <summary>UI-context-owned Calendar &amp; Notification Center commands, live feed, and honest capability state (US-018).</summary>
    internal sealed class NotificationViewModel : INotifyPropertyChanged, IAsyncDisposable
    {
        private readonly NotificationService _service;
        private readonly TimeProvider _clock;
        private readonly Action<Action> _dispatcher;
        private readonly CancellationTokenSource _lifetime = new();
        private Task<bool>? _active;
        private Task<bool>? _activeFeed;
        private Task? _disposal;
        private CancellationTokenSource? _requestCancellation;
        private long? _lastCompletion;
        private bool _disposed;
        private int _feedRefreshInFlight;
        private string _status = "";
        private NotificationFeedSnapshot _feed;

        internal NotificationViewModel(
            NotificationService service,
            TimeProvider? clock = null,
            Action<Action>? dispatcher = null)
        {
            ArgumentNullException.ThrowIfNull(service);
            _service = service;
            _clock = clock ?? TimeProvider.System;
            _dispatcher = dispatcher ?? (static action => action());
            Items = new ObservableCollection<UserNotificationItem>();
            _feed = _service.CurrentFeed;
            SyncItemsFromFeed(_feed);
            _service.FeedChanged += OnServiceFeedChanged;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public ObservableCollection<UserNotificationItem> Items { get; }
        public bool IsBusy { get; private set; }
        public bool CanOpen => !_disposed && !IsBusy;
        public bool CanOpenSettings => !_disposed && !IsBusy;
        public bool CanClearAll => !_disposed && !IsBusy && IsLiveAccessSupported && Items.Count > 0;
        public bool CanRequestAccess => !_disposed && !IsBusy && ShowPermissionAction;
        public string StatusText => _status;
        public bool HasStatus => !string.IsNullOrEmpty(_status);
        public NotificationSnapshot Capability => new(_feed.IsLiveAccessSupported, _feed.AccessStatus, _feed.LimitationReason);
        public bool IsLiveAccessSupported => _feed.IsLiveAccessSupported;
        public NotificationAccessStatus AccessStatus => _feed.AccessStatus;
        public string? LimitationReason => _feed.LimitationReason;
        public bool HasItems => Items.Count > 0;
        public int NotificationCount => Items.Count;
        public bool HasCountBadge => Items.Count > 0;
        public string CountBadgeText => Items.Count > 0 ? Items.Count.ToString(CultureInfo.InvariantCulture) : "";
        public bool ShowPermissionAction => _feed.AccessStatus == NotificationAccessStatus.AccessDenied;
        public bool ShowFallbackInfo => _feed.AccessStatus is NotificationAccessStatus.RequiresPackageIdentity or NotificationAccessStatus.Unavailable;
        public bool ShowEmptyState => _feed.IsLiveAccessSupported && Items.Count == 0;

        public Task<bool> OpenCalendarAndNotificationsAsync()
        {
            // A shared gate + 800ms cooldown prevents double-click/key-repeat from toggling Calendar & Notifications shut.
            if (!CanOpen || (_lastCompletion is { } last &&
                _clock.GetElapsedTime(last) < TimeSpan.FromMilliseconds(800))) return Task.FromResult(false);
            IsBusy = true;
            _status = "Opening Calendar & Notifications…";
            Notify();
            return _active = OpenCalendarCoreAsync();
        }

        public Task<bool> OpenSettingsAsync()
        {
            if (!CanOpenSettings) return Task.FromResult(false);
            IsBusy = true;
            _status = "Opening Notification settings…";
            Notify();
            return _active = OpenSettingsCoreAsync();
        }

        public Task<bool> RefreshFeedAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed) return Task.FromResult(false);
            if (Interlocked.CompareExchange(ref _feedRefreshInFlight, 1, 0) != 0)
                return _activeFeed ?? Task.FromResult(false);
            return _activeFeed = RefreshFeedCoreAsync(cancellationToken);
        }

        public Task<bool> RequestAccessAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed || IsBusy || !ShowPermissionAction) return Task.FromResult(false);
            IsBusy = true;
            _status = "Requesting notification access…";
            Notify();
            return _active = RequestAccessCoreAsync(cancellationToken);
        }

        public Task<bool> DismissNotificationAsync(uint notificationId, CancellationToken cancellationToken = default)
        {
            if (_disposed || !IsLiveAccessSupported) return Task.FromResult(false);
            return _activeFeed = DismissNotificationCoreAsync(notificationId, cancellationToken);
        }

        public Task<bool> ClearAllNotificationsAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed || !CanClearAll) return Task.FromResult(false);
            IsBusy = true;
            _status = "Clearing notifications…";
            Notify();
            return _active = ClearAllCoreAsync(cancellationToken);
        }

        private void OnServiceFeedChanged(object? sender, EventArgs e)
        {
            if (_disposed) return;
            _dispatcher(() =>
            {
                if (_disposed) return;
                _ = RefreshFeedAsync();
            });
        }

        private async Task<bool> RefreshFeedCoreAsync(CancellationToken cancellationToken)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            try
            {
                NotificationFeedSnapshot next = await _service.RefreshFeedAsync(request.Token).ConfigureAwait(false);
                if (_disposed) return false;
                Dispatch(() =>
                {
                    if (_disposed) return;
                    ApplyFeed(next);
                });
                return !_disposed && next.IsLiveAccessSupported;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception failure) when (failure is InvalidOperationException or Win32Exception
                or UnauthorizedAccessException or COMException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification feed refresh failed: {failure.GetType().Name}.");
                Dispatch(() =>
                {
                    if (_disposed) return;
                    ApplyFeed(NotificationFeedSnapshot.FromCapability(NotificationSnapshot.Unavailable));
                });
                return false;
            }
            finally
            {
                Volatile.Write(ref _feedRefreshInFlight, 0);
            }
        }

        private async Task<bool> RequestAccessCoreAsync(CancellationToken cancellationToken)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            _requestCancellation = request;
            try
            {
                bool granted = await _service.RequestAccessAsync(request.Token).ConfigureAwait(false);
                if (_disposed) return false;
                if (granted)
                {
                    NotificationFeedSnapshot next = await _service.RefreshFeedAsync(request.Token).ConfigureAwait(false);
                    Dispatch(() =>
                    {
                        if (_disposed) return;
                        _status = "";
                        ApplyFeed(next);
                    });
                    return true;
                }

                NotificationFeedSnapshot denied = _service.CurrentFeed;
                Dispatch(() =>
                {
                    if (_disposed) return;
                    _status = "Notification access was not granted. Enable it in Windows Settings > System > Notifications.";
                    ApplyFeed(denied);
                });
                return false;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                Dispatch(() => { if (!_disposed) _status = ""; });
                return false;
            }
            catch (Exception failure) when (failure is InvalidOperationException or Win32Exception
                or UnauthorizedAccessException or COMException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification access request failed: {failure.GetType().Name}.");
                Dispatch(() =>
                {
                    if (_disposed) return;
                    _status = "Windows could not request notification access. Open Notification settings to adjust permissions.";
                });
                return false;
            }
            finally
            {
                Dispatch(() =>
                {
                    IsBusy = false;
                    _requestCancellation = null;
                    if (!_disposed) Notify();
                });
            }
        }

        private async Task<bool> DismissNotificationCoreAsync(uint notificationId, CancellationToken cancellationToken)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            try
            {
                bool removed = await _service.DismissNotificationAsync(notificationId, request.Token).ConfigureAwait(false);
                if (_disposed) return false;
                Dispatch(() =>
                {
                    if (_disposed) return;
                    if (removed)
                    {
                        UserNotificationItem? existing = Items.FirstOrDefault(item => item.Id == notificationId);
                        if (existing is not null) Items.Remove(existing);
                        _feed = _feed with
                        {
                            Items = _feed.Items.IsDefaultOrEmpty
                                ? ImmutableArray<UserNotificationItem>.Empty
                                : _feed.Items.Where(item => item.Id != notificationId).ToImmutableArray()
                        };
                        _status = "";
                    }
                    else
                    {
                        _status = "Could not dismiss that notification. Try refreshing or open Windows+N.";
                    }
                    NotifyFeed();
                    Notify();
                });
                return removed;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception failure) when (failure is InvalidOperationException or Win32Exception
                or UnauthorizedAccessException or COMException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification dismiss failed: {failure.GetType().Name}.");
                Dispatch(() =>
                {
                    if (_disposed) return;
                    _status = "Could not dismiss that notification. Try refreshing or open Windows+N.";
                    Notify();
                });
                return false;
            }
        }

        private async Task<bool> ClearAllCoreAsync(CancellationToken cancellationToken)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            _requestCancellation = request;
            try
            {
                bool cleared = await _service.ClearAllNotificationsAsync(request.Token).ConfigureAwait(false);
                if (_disposed) return false;
                Dispatch(() =>
                {
                    if (_disposed) return;
                    if (cleared)
                    {
                        Items.Clear();
                        _feed = _feed with { Items = ImmutableArray<UserNotificationItem>.Empty };
                        _status = "";
                    }
                    else
                    {
                        _status = "Could not clear all notifications. Open Windows+N to manage them.";
                    }
                    NotifyFeed();
                });
                return cleared;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                Dispatch(() => { if (!_disposed) _status = ""; });
                return false;
            }
            catch (Exception failure) when (failure is InvalidOperationException or Win32Exception
                or UnauthorizedAccessException or COMException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification clear-all failed: {failure.GetType().Name}.");
                Dispatch(() =>
                {
                    if (_disposed) return;
                    _status = "Could not clear all notifications. Open Windows+N to manage them.";
                });
                return false;
            }
            finally
            {
                Dispatch(() =>
                {
                    IsBusy = false;
                    _requestCancellation = null;
                    if (!_disposed) Notify();
                });
            }
        }

        private async Task<bool> OpenCalendarCoreAsync()
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _requestCancellation = request;
            try
            {
                var result = await _service.OpenCalendarAndNotificationsAsync(request.Token);
                _status = result.Status switch
                {
                    ShellExperienceStatus.Accepted => "",
                    ShellExperienceStatus.Busy => "Release held keys and mouse buttons, then select the clock again.",
                    ShellExperienceStatus.OutcomeUnknown => "Windows may have received part of the shortcut. Check Calendar & Notifications before retrying, or press Windows+N.",
                    _ => "Windows could not open Calendar & Notifications. Select the island and retry, or press Windows+N."
                };
                return !_disposed && result.Status == ShellExperienceStatus.Accepted;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                _status = "";
                return false;
            }
            catch (Exception failure) when (failure is InvalidOperationException or Win32Exception
                or UnauthorizedAccessException or COMException)
            {
                Debug.WriteLine($"Calendar & Notifications activation failed: {failure.GetType().Name}");
                _status = "Windows could not open Calendar & Notifications. Retry, or press Windows+N.";
                return false;
            }
            finally
            {
                IsBusy = false;
                _requestCancellation = null;
                _lastCompletion = _clock.GetTimestamp();
                if (!_disposed) Notify();
            }
        }

        private async Task<bool> OpenSettingsCoreAsync()
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _requestCancellation = request;
            try
            {
                bool opened = await _service.OpenNotificationSettingsAsync(request.Token);
                _status = opened
                    ? ""
                    : "Windows could not open Notification settings. Retry, or open Settings > System > Notifications.";
                return !_disposed && opened;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                _status = "";
                return false;
            }
            catch (Exception failure) when (failure is InvalidOperationException or Win32Exception
                or UnauthorizedAccessException or COMException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification settings open failed: {failure.GetType().Name}");
                _status = "Windows could not open Notification settings. Retry, or open Settings > System > Notifications.";
                return false;
            }
            finally
            {
                IsBusy = false;
                _requestCancellation = null;
                if (!_disposed) Notify();
            }
        }

        public void CancelPending() => _requestCancellation?.Cancel();

        private void Dispatch(Action action)
        {
            if (_disposed) return;
            _dispatcher(action);
        }

        private void ApplyFeed(NotificationFeedSnapshot next)
        {
            _feed = next;
            SyncItemsFromFeed(next);
            NotifyFeed();
            Notify();
        }

        private void SyncItemsFromFeed(NotificationFeedSnapshot feed)
        {
            Items.Clear();
            if (!feed.IsLiveAccessSupported || feed.Items.IsDefaultOrEmpty) return;
            foreach (UserNotificationItem item in feed.Items)
            {
                Items.Add(item);
            }
        }

        private void NotifyFeed()
        {
            foreach (string property in new[]
            {
                nameof(Capability), nameof(IsLiveAccessSupported), nameof(AccessStatus), nameof(LimitationReason),
                nameof(HasItems), nameof(NotificationCount), nameof(HasCountBadge), nameof(CountBadgeText),
                nameof(ShowPermissionAction), nameof(ShowFallbackInfo), nameof(ShowEmptyState),
                nameof(CanClearAll), nameof(CanRequestAccess)
            })
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
            }
        }

        private void Notify()
        {
            foreach (string property in new[]
            {
                nameof(IsBusy), nameof(CanOpen), nameof(CanOpenSettings), nameof(CanClearAll),
                nameof(CanRequestAccess), nameof(StatusText), nameof(HasStatus)
            })
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
            }
        }

        public ValueTask DisposeAsync()
        {
            if (_disposal is not null) return new(_disposal);
            _disposed = true;
            _service.FeedChanged -= OnServiceFeedChanged;
            _lifetime.Cancel();
            return new(_disposal = DrainAsync());
        }

        private async Task DrainAsync()
        {
            try
            {
                if (_active is not null) await _active;
                if (_activeFeed is not null) await _activeFeed;
            }
            catch (OperationCanceledException) { }
            finally
            {
                _service.Dispose();
                _lifetime.Dispose();
            }
        }
    }
}
