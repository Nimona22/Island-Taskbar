using System;

namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>Signals Windows clock, regional preference and resume notifications without exposing native messages.</summary>
    internal interface IClockChangeSource : IDisposable
    {
        event EventHandler? Changed;
    }
}
