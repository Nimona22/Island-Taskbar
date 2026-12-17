namespace IslandTaskbar.Models
{
    /// <summary>Honest capability state for Windows live notification feed access (US-018, OD-014).</summary>
    internal enum NotificationAccessStatus
    {
        Unknown,
        Available,
        RequiresPackageIdentity,
        Unavailable
    }

    /// <summary>Immutable US-018 notification capability snapshot; never fabricates unread badge counts.</summary>
    internal sealed record NotificationSnapshot(
        bool IsLiveAccessSupported,
        NotificationAccessStatus AccessStatus,
        string? LimitationReason)
    {
        public static NotificationSnapshot RequiresPackageIdentity { get; } = new(
            false,
            NotificationAccessStatus.RequiresPackageIdentity,
            "Live notification counts require Windows package identity (OD-014). Use the clock to open Calendar & Notifications (Windows+N) or right-click for Notification settings.");

        public static NotificationSnapshot Unavailable { get; } = new(
            false,
            NotificationAccessStatus.Unavailable,
            "Windows notification capability could not be determined. Use Windows+N to open Calendar & Notifications.");
    }
}
