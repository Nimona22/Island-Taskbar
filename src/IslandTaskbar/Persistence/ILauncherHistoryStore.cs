using IslandTaskbar.Models;

namespace IslandTaskbar.Persistence
{
    /// <summary>Local storage contract for launcher history (launch counts, recents, and recent searches).</summary>
    internal interface ILauncherHistoryStore
    {
        LauncherHistorySnapshot Load();
        void Save(LauncherHistorySnapshot snapshot);
    }
}
