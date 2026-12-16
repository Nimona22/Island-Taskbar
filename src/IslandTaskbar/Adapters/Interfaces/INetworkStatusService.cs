using System;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>Boundary for read-only Windows network state and the network settings entry point.</summary>
    internal interface INetworkStatusService : IDisposable
    {
        NetworkSnapshot Current { get; }
        event EventHandler? Changed;
        Task<bool> OpenNetworkSettingsAsync(CancellationToken cancellationToken);
    }
}
