using System;

namespace IslandTaskbar.Adapters.Interfaces
{
    internal interface IDisplayChangeSource : IDisposable
    {
        event EventHandler? Changed;
    }
}
