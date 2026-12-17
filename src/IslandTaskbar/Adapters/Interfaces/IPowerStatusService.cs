using System;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>Boundary for read-only Windows battery/power state and the power settings entry point (US-017).</summary>
    internal interface IPowerStatusService : IDisposable
    {
        PowerStatusSnapshot Current { get; }
        event EventHandler? Changed;
        Task<bool> OpenPowerSettingsAsync(CancellationToken cancellationToken);
    }
}
