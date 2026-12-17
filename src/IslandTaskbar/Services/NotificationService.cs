using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    /// <summary>Coordinates US-018 Calendar &amp; Notification handoff and honest capability normalization behind INotificationService.</summary>
    internal sealed class NotificationService
    {
        private readonly INotificationService _adapter;

        public NotificationService(INotificationService adapter)
        {
            ArgumentNullException.ThrowIfNull(adapter);
            _adapter = adapter;
        }

        public NotificationSnapshot Capability => Normalize(_adapter.Capability);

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
                return reason is null
                    ? NotificationSnapshot.Unavailable
                    : snapshot with { LimitationReason = reason };
            }
            return snapshot with { LimitationReason = reason };
        }
    }
}
