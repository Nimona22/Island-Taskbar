using System;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>Boundary for Windows Calendar &amp; Notification Center handoff, notification settings, and live-access feed (US-018).</summary>
    internal interface INotificationService : IDisposable
    {
        NotificationSnapshot Capability { get; }
        NotificationFeedSnapshot CurrentFeed { get; }
        event EventHandler? FeedChanged;

        Task<ShellExperienceResult> OpenCalendarAndNotificationsAsync(CancellationToken cancellationToken);
        Task<bool> OpenNotificationSettingsAsync(CancellationToken cancellationToken);
        Task<NotificationFeedSnapshot> RefreshFeedAsync(CancellationToken cancellationToken);
        Task<bool> RequestAccessAsync(CancellationToken cancellationToken);
        Task<bool> DismissNotificationAsync(uint notificationId, CancellationToken cancellationToken);
        Task<bool> ClearAllNotificationsAsync(CancellationToken cancellationToken);
    }
}
