using System;

namespace IslandTaskbar.Models
{
    /// <summary>Sources that can produce a temporary top-edge status surface (US-026).</summary>
    internal enum TemporaryStatusKind
    {
        Audio,
        Power,
        Network,
        Display
    }

    /// <summary>Immutable description of one temporary status surface notice (US-026).</summary>
    internal sealed record TemporaryStatusNotice(
        TemporaryStatusKind Kind,
        string Glyph,
        string Title,
        string Detail,
        string AccessibleText,
        TimeSpan Duration,
        double? LevelFraction = null,
        bool IsMutedOrAlert = false);
}
