using System;
using System.Collections.Generic;

namespace IslandTaskbar.Models
{
    /// <summary>Local per-user launcher history used for Most used ordering and Search suggestions.</summary>
    internal sealed record LauncherHistorySnapshot(
        IReadOnlyDictionary<string, int> LaunchCounts,
        IReadOnlyList<string> RecentLaunchKeys,
        IReadOnlyList<string> RecentSearches)
    {
        internal static LauncherHistorySnapshot Empty { get; } = new(
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
            Array.Empty<string>(),
            Array.Empty<string>());
    }
}
