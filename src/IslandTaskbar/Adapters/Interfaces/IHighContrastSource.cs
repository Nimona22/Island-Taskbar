using System;

namespace IslandTaskbar.Adapters.Interfaces
{
    internal interface IHighContrastSource : IDisposable
    {
        bool IsHighContrast { get; }
        event EventHandler? Changed;
    }
}
