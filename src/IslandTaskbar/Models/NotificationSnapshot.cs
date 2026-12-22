using System;
using System.Collections.Immutable;

namespace IslandTaskbar.Models
{
    /// <summary>Honest capability state for Windows live notification feed access (US-018, OD-014).</summary>
    internal enum NotificationAccessStatus
    {
        Unknown,
        Available,
        AccessDenied,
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

        public static NotificationSnapshot AccessDenied { get; } = new(
            false,
            NotificationAccessStatus.AccessDenied,
            "Notification access is denied in Windows. Grant access to view live notifications here, or open Windows+N.");

        public static NotificationSnapshot Unavailable { get; } = new(
            false,
            NotificationAccessStatus.Unavailable,
            "Windows notification capability could not be determined. Use Windows+N to open Calendar & Notifications.");
    }

    /// <summary>Immutable single toast notification entry surfaced by the live listener feed.</summary>
    internal sealed record UserNotificationItem(
        uint Id,
        string AppName,
        string Title,
        string Body,
        DateTimeOffset Timestamp,
        string TimeText);

    /// <summary>Immutable snapshot of the live notification feed and its access capability state.</summary>
    internal sealed record NotificationFeedSnapshot(
        bool IsLiveAccessSupported,
        NotificationAccessStatus AccessStatus,
        string? LimitationReason,
        ImmutableArray<UserNotificationItem> Items)
    {
        public static NotificationFeedSnapshot FromCapability(NotificationSnapshot capability) => new(
            capability.IsLiveAccessSupported,
            capability.AccessStatus,
            capability.LimitationReason,
            ImmutableArray<UserNotificationItem>.Empty);
    }
}
