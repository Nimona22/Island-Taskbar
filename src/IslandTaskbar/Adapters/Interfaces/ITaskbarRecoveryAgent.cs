using System;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces;

internal interface ITaskbarRecoveryAgent
{
    /// <summary>Returns only after the helper has the snapshot and an opened, verified main-process handle.</summary>
    Task<ITaskbarRecoveryLease> ArmAsync(TaskbarVisibilityState state, CancellationToken cancellationToken);
}

internal interface ITaskbarRecoveryLease : IAsyncDisposable
{
    bool IsAlive { get; }
    Task Completion { get; }
    Task CompleteAsync(CancellationToken cancellationToken);
}
