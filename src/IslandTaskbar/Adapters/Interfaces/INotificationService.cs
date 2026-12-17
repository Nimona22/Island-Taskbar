using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>Boundary for Windows Calendar &amp; Notification Center handoff, notification settings, and live-access capability (US-018).</summary>
    internal interface INotificationService
    {
        NotificationSnapshot Capability { get; }
        Task<ShellExperienceResult> OpenCalendarAndNotificationsAsync(CancellationToken cancellationToken);
        Task<bool> OpenNotificationSettingsAsync(CancellationToken cancellationToken);
    }
}
