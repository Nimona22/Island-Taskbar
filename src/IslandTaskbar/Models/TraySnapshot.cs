using System;
using System.Collections.Generic;

namespace IslandTaskbar.Models
{
    /// <summary>Normalized metadata read from HKCU\Control Panel\NotifyIconSettings for read-only icon correlation (US-019, D-018).</summary>
    internal sealed record NotifyIconEntry(
        string KeyName,
        string? ExecutablePath,
        string? ExecutableName,
        string? InitialTooltip,
        string? IconGuid,
        bool? IsPromoted,
        byte[]? IconPng,
        bool IsProcessRunning);

    /// <summary>Immutable snapshot of one live third-party Windows system tray item discovered via UIA (US-019, D-018).</summary>
    internal sealed record TrayItemSnapshot(
        string Id,
        string Tooltip,
        string DisplayName,
        bool IsOverflow,
        string? ExecutablePath,
        byte[]? IconPng,
        string? IconHash,
        string FallbackGlyph = "\uE7E7")
    {
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        public static bool IsValidPng(byte[]? bytes)
        {
            if (bytes is null || bytes.Length < 24) return false;
            for (int i = 0; i < PngSignature.Length; i++)
                if (bytes[i] != PngSignature[i]) return false;
            return true;
        }
    }

    /// <summary>Immutable snapshot of discovered system tray items and availability state (US-019, D-018).</summary>
    internal sealed record TraySnapshot(
        bool IsAvailable,
        IReadOnlyList<TrayItemSnapshot> Items,
        string? UnavailableReason)
    {
        public static TraySnapshot Empty { get; } = new(true, Array.Empty<TrayItemSnapshot>(), null);

        public static TraySnapshot Unavailable(string reason) =>
            new(false, Array.Empty<TrayItemSnapshot>(), reason);
    }
}
