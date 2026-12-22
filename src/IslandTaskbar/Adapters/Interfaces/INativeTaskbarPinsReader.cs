using System.Collections.Generic;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>Reads pinned application shortcut references from the native Windows taskbar folder.</summary>
    internal interface INativeTaskbarPinsReader
    {
        IReadOnlyList<LaunchReference> ReadPinnedShortcuts();
    }
}
