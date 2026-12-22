using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    /// <summary>Coordinates US-018 Calendar &amp; Notification handoff, live feed normalization, and honest capability state behind INotificationService.</summary>
    internal sealed class NotificationService : IDisposable
    {
        private readonly INotificationService _adapter;
        private bool _disposed;

        public NotificationService(INotificationService adapter)
        {
            ArgumentNullException.ThrowIfNull(adapter);
            _adapter = adapter;
            _adapter.FeedChanged += OnAdapterFeedChanged;
        }

        public event EventHandler? FeedChanged;

        public NotificationSnapshot Capability => Normalize(_adapter.Capability);

        public NotificationFeedSnapshot CurrentFeed => NormalizeFeed(_adapter.CurrentFeed, Capability);

        public Task<ShellExperienceResult> OpenCalendarAndNotificationsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _adapter.OpenCalendarAndNotificationsAsync(cancellationToken);
        }

        public async Task<bool> OpenNotificationSettingsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await _adapter.OpenNotificationSettingsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification settings request failed: {failure.GetType().Name}.");
                return false;
            }
        }

        public async Task<NotificationFeedSnapshot> RefreshFeedAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                NotificationFeedSnapshot feed = await _adapter.RefreshFeedAsync(cancellationToken).ConfigureAwait(false);
                return NormalizeFeed(feed, Capability);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return CurrentFeed;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification feed refresh failed: {failure.GetType().Name}.");
                return NotificationFeedSnapshot.FromCapability(NotificationSnapshot.Unavailable);
            }
        }

        public async Task<bool> RequestAccessAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await _adapter.RequestAccessAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification access request failed: {failure.GetType().Name}.");
                return false;
            }
        }

        public async Task<bool> DismissNotificationAsync(uint notificationId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await _adapter.DismissNotificationAsync(notificationId, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification dismiss failed: {failure.GetType().Name}.");
                return false;
            }
        }

        public async Task<bool> ClearAllNotificationsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await _adapter.ClearAllNotificationsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification clear-all failed: {failure.GetType().Name}.");
                return false;
            }
        }

        private void OnAdapterFeedChanged(object? sender, EventArgs e)
        {
            if (!_disposed) FeedChanged?.Invoke(this, EventArgs.Empty);
        }

        private static NotificationSnapshot Normalize(NotificationSnapshot? snapshot)
        {
            if (snapshot is null) return NotificationSnapshot.Unavailable;
            string? reason = string.IsNullOrWhiteSpace(snapshot.LimitationReason) ? null : snapshot.LimitationReason.Trim();
            if (!snapshot.IsLiveAccessSupported)
            {
                if (snapshot.AccessStatus == NotificationAccessStatus.RequiresPackageIdentity)
                    return reason is null
                        ? NotificationSnapshot.RequiresPackageIdentity
                        : snapshot with { LimitationReason = reason };
                if (snapshot.AccessStatus == NotificationAccessStatus.AccessDenied)
                    return reason is null
                        ? NotificationSnapshot.AccessDenied
                        : snapshot with { LimitationReason = reason };
                return reason is null
                    ? NotificationSnapshot.Unavailable
                    : snapshot with { LimitationReason = reason };
            }
            return snapshot with { LimitationReason = reason };
        }

        private static NotificationFeedSnapshot NormalizeFeed(NotificationFeedSnapshot? feed, NotificationSnapshot fallbackCapability)
        {
            if (feed is null) return NotificationFeedSnapshot.FromCapability(fallbackCapability);
            NotificationSnapshot normalized = Normalize(new NotificationSnapshot(
                feed.IsLiveAccessSupported,
                feed.AccessStatus,
                feed.LimitationReason));
            ImmutableArray<UserNotificationItem> items = feed.Items.IsDefault
                ? ImmutableArray<UserNotificationItem>.Empty
                : feed.Items;
            return new NotificationFeedSnapshot(
                normalized.IsLiveAccessSupported,
                normalized.AccessStatus,
                normalized.LimitationReason,
                normalized.IsLiveAccessSupported ? items : ImmutableArray<UserNotificationItem>.Empty);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _adapter.FeedChanged -= OnAdapterFeedChanged;
            _adapter.Dispose();
        }
    }
}
