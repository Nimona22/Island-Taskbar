using System;
using System.Collections.Generic;

namespace IslandTaskbar.Models
{
    internal enum ContrastColorRole { Background, Foreground, Disabled, Highlight, HighlightText }

    internal enum ContrastSystemColor { Window, WindowText, GrayText, Highlight, HighlightText }

    internal static class ContrastRoleMapping
    {
        internal static ContrastSystemColor SystemColor(ContrastColorRole role) => role switch
        {
            ContrastColorRole.Background => ContrastSystemColor.Window,
            ContrastColorRole.Foreground => ContrastSystemColor.WindowText,
            ContrastColorRole.Disabled => ContrastSystemColor.GrayText,
            ContrastColorRole.Highlight => ContrastSystemColor.Highlight,
            ContrastColorRole.HighlightText => ContrastSystemColor.HighlightText,
            _ => throw new ArgumentOutOfRangeException(nameof(role)),
        };
    }

    /// <summary>Preserves exact normal values while recoloring shared resource instances.</summary>
    internal sealed class ContrastPalette<T>
    {
        private readonly List<(T Normal, ContrastColorRole Role, Action<T> Set)> _entries = new();
        internal void Add(T normal, ContrastColorRole role, Action<T> set) => _entries.Add((normal, role, set));
        internal void Apply(Func<ContrastColorRole, T> color)
        {
            foreach (var entry in _entries) entry.Set(color(entry.Role));
        }
        internal void Restore()
        {
            foreach (var entry in _entries) entry.Set(entry.Normal);
        }

        internal static IReadOnlyDictionary<string, ContrastColorRole> Roles { get; } = new Dictionary<string, ContrastColorRole>
        {
            ["Surface.IslandFallback"] = ContrastColorRole.Background,
            ["Surface.ElevatedFallback"] = ContrastColorRole.Background,
            ["Surface.ControlHover"] = ContrastColorRole.Highlight,
            ["Music.Control.Hover"] = ContrastColorRole.Highlight,
            ["Music.Surface"] = ContrastColorRole.Background,
            ["Music.Play.Surface"] = ContrastColorRole.Highlight,
            ["Text.Primary"] = ContrastColorRole.Foreground,
            ["Text.Secondary"] = ContrastColorRole.Foreground,
            ["Text.Muted"] = ContrastColorRole.Disabled,
            ["Music.Text.Primary"] = ContrastColorRole.Foreground,
            ["Music.Text.Secondary"] = ContrastColorRole.Foreground,
            ["Music.Border"] = ContrastColorRole.Foreground,
            ["Border.Subtle"] = ContrastColorRole.Foreground,
            ["Divider.Subtle"] = ContrastColorRole.Foreground,
            ["Music.Waveform.Fill"] = ContrastColorRole.Highlight,
            ["Music.Ring.Fill"] = ContrastColorRole.Foreground,
            ["State.Success"] = ContrastColorRole.Foreground,
            ["State.Warning"] = ContrastColorRole.Foreground,
            ["State.Error"] = ContrastColorRole.Foreground,
            ["Accent.Platform"] = ContrastColorRole.Highlight,
            ["Accent.Active.Fill"] = ContrastColorRole.Highlight,
            ["Accent.Active.Subtle"] = ContrastColorRole.Highlight,
            ["Accent.Border.Tint"] = ContrastColorRole.Foreground,
            ["Accent.OnFill"] = ContrastColorRole.HighlightText,
            ["Neutral.OnFill"] = ContrastColorRole.Background,
            ["ControlCenter.Active.Border"] = ContrastColorRole.Highlight,
            ["ControlCenter.Active.Background"] = ContrastColorRole.Background,
        };
    }
}
