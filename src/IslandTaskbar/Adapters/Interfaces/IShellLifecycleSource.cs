using System;

namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>
    /// Observes Explorer restart, session unlock, and end-session lifecycle events on the owned window (US-021).
    /// </summary>
    internal interface IShellLifecycleSource : IDisposable
    {
        event EventHandler? ExplorerRestarted;
        event EventHandler? SessionUnlocked;
        event EventHandler? SessionEnding;
    }
}
