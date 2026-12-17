using System;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>Boundary for zero-injection external Windows 11 system tray enumeration and activation (US-019, D-018).</summary>
    internal interface ITrayService : IDisposable
    {
        Task<TraySnapshot> RefreshAsync(CancellationToken cancellationToken);
        Task<bool> InvokeItemAsync(string itemId, CancellationToken cancellationToken);
        Task<bool> OpenWindowsOverflowAsync(CancellationToken cancellationToken);
    }
}
