using System;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services;

/// <summary>Transactional US-002/003 ownership. A failed rollback retains recovery protection for retry.</summary>
internal sealed class TaskbarLifecycleService : IAsyncDisposable
{
    private readonly ITaskbarVisibilityController _visibility;
    private readonly ITaskbarRecoveryAgent _recovery;
    private readonly bool _reassertVisibility;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TaskbarVisibilityState? _snapshot;
    private ITaskbarRecoveryLease? _lease;
    private bool _disposed;

    public TaskbarOwnershipState State { get; private set; }
    public string LastError { get; private set; } = string.Empty;
    public bool OwnsVisibility => State == TaskbarOwnershipState.Owned && _lease?.IsAlive == true;
    public event EventHandler? OwnershipLost;
    // Composition supplies an awaited suspend/resume callback; this service has no UI dependency.
    public Func<bool, Task>? OwnershipAvailabilityChangedAsync { get; set; }

    public TaskbarLifecycleService(ITaskbarVisibilityController visibility, ITaskbarRecoveryAgent recovery,
        bool reassertVisibility = false)
    {
        _visibility = visibility;
        _recovery = recovery;
        _reassertVisibility = reassertVisibility;
    }

    public Task<TaskbarLifecycleResult> AcquireAsync(CancellationToken cancellationToken = default)
        => AcquireAsync(waitForWindows: false, cancellationToken);

    public async Task<TaskbarLifecycleResult> AcquireAsync(bool waitForWindows, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await AcquireCoreAsync(cancellationToken, waitForWindows).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<TaskbarLifecycleResult> AcquireCoreAsync(CancellationToken cancellationToken, bool waitForWindows = false)
    {
            if (_disposed) return TaskbarLifecycleResult.Failure("The taskbar lifecycle has been disposed.");
            if (_snapshot is not null) return TaskbarLifecycleResult.Failure("A taskbar transaction already requires ownership or recovery.");
            State = TaskbarOwnershipState.Acquiring;
            LastError = string.Empty;
            try
            {
                _snapshot = await CaptureAsync(waitForWindows, cancellationToken).ConfigureAwait(false);
                if (_snapshot.Windows.Length == 0) throw new InvalidOperationException("No taskbar windows were found; takeover was refused.");
                await Task.Run(() => _visibility.Protect(_snapshot), cancellationToken).ConfigureAwait(false);
                _lease = await _recovery.ArmAsync(_snapshot, cancellationToken).ConfigureAwait(false);
                foreach (var window in _snapshot.Windows)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!_lease.IsAlive) throw new InvalidOperationException("Recovery protection was lost before hiding completed.");
                    await Task.Run(() => _visibility.SetVisible(_snapshot, window, false), cancellationToken).ConfigureAwait(false);
                }
                if (!_lease.IsAlive || !await Task.Run(() => _visibility.AreHidden(_snapshot), cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("Taskbar hiding could not be verified with live recovery protection.");
                State = TaskbarOwnershipState.Owned;
                _ = ObserveRecoveryExitAsync(_lease);
                return TaskbarLifecycleResult.Success("Native taskbar visibility is owned with verified recovery protection.");
            }
            catch (Exception failure)
            {
                string acquisitionFailure = failure.Message;
                var rollback = await RestoreCoreAsync().ConfigureAwait(false);
                LastError = "Taskbar takeover failed: " + acquisitionFailure +
                    (rollback.Succeeded ? " Original state was restored." : " Recovery is still required: " + rollback.Message);
                return TaskbarLifecycleResult.Failure(LastError);
            }
    }

    private async Task<TaskbarVisibilityState> CaptureAsync(bool waitForWindows, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            try { return await Task.Run(_visibility.Capture, deadline.Token).ConfigureAwait(false); }
            catch (TaskbarWindowsUnavailableException) when (waitForWindows)
            {
                // Explorer recreates its taskbar asynchronously. Never invent a snapshot while it is absent.
                await Task.Delay(100, deadline.Token).ConfigureAwait(false);
            }
        }
    }

    public async Task<TaskbarLifecycleResult> RestoreAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { return await RestoreCoreAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task<TaskbarLifecycleResult> ValidateOwnershipAsync(CancellationToken cancellationToken = default)
    {
        bool notify = false;
        TaskbarLifecycleResult result;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (State != TaskbarOwnershipState.Owned)
                return State == TaskbarOwnershipState.RecoveryRequired
                    ? TaskbarLifecycleResult.Failure(LastError) : TaskbarLifecycleResult.Success("No active visibility ownership.");
            string? failure = null;
            string? traceReason = null;
            try
            {
                if (_snapshot is not null && _lease?.IsAlive == true &&
                    await Task.Run(() => _visibility.HasWindowSetChanged(_snapshot), cancellationToken).ConfigureAwait(false))
                {
                    State = TaskbarOwnershipState.Reacquiring;
                    if (OwnershipAvailabilityChangedAsync is not null)
                        await OwnershipAvailabilityChangedAsync(false).ConfigureAwait(false);
                    // ARCHITECTURE §5.1: never reuse an old Explorer HWND or its restoration snapshot.
                    var retired = await RestoreCoreAsync().ConfigureAwait(false);
                    if (!retired.Succeeded) throw new InvalidOperationException(retired.Message);
                    var acquired = await AcquireCoreAsync(cancellationToken, waitForWindows: true).ConfigureAwait(false);
                    if (!acquired.Succeeded) throw new InvalidOperationException(acquired.Message);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (OwnershipAvailabilityChangedAsync is not null)
                        await OwnershipAvailabilityChangedAsync(true).ConfigureAwait(false);
                    return TaskbarLifecycleResult.Success("Replacement taskbar windows acquired with fresh recovery protection.");
                }
                if (_snapshot is null)
                {
                    traceReason = "SnapshotNull";
                    failure = "The captured taskbar windows or recovery protection changed.";
                }
                else if (_lease?.IsAlive != true)
                {
                    traceReason = "LeaseDead";
                    failure = "The captured taskbar windows or recovery protection changed.";
                }
                else if (!await Task.Run(() => _visibility.AreHidden(_snapshot)).ConfigureAwait(false))
                {
                    bool allHidden = false;
                    if (_reassertVisibility)
                    {
                        var snapshot = _snapshot;
                        var lease = _lease;
                        allHidden = await Task.Run(() =>
                        {
                            if (lease?.IsAlive != true) return false;
                            foreach (var window in snapshot.Windows)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                if (lease.IsAlive != true) return false;
                                _visibility.SetVisible(snapshot, window, false);
                            }
                            return lease.IsAlive && _visibility.AreHidden(snapshot);
                        }, cancellationToken).ConfigureAwait(false);
                        LifecycleTrace.Write("OwnershipReasserted", allHidden ? "RestoredHide" : "Failed");
                    }
                    if (!allHidden)
                    {
                        traceReason = "AreHiddenFalse";
                        failure = "The captured taskbar windows or recovery protection changed.";
                    }
                }
            }
            catch (Exception error)
            {
                traceReason = $"ValidateException:{error.GetType().Name}:0x{error.HResult:X8}";
                failure = "Taskbar ownership could not be revalidated: " + error.Message;
            }
            if (failure is null) return TaskbarLifecycleResult.Success("Visibility ownership is still verified.");
            LifecycleTrace.Write("OwnershipLost", traceReason ?? "Unknown");
            var restored = await RestoreCoreAsync().ConfigureAwait(false);
            LastError = failure + " " + restored.Message;
            result = TaskbarLifecycleResult.Failure(LastError);
            notify = true;
        }
        finally { _gate.Release(); }
        if (notify) OwnershipLost?.Invoke(this, EventArgs.Empty);
        return result;
    }

    private async Task<TaskbarLifecycleResult> RestoreCoreAsync()
    {
        if (_snapshot is null)
        {
            State = TaskbarOwnershipState.Inactive;
            return TaskbarLifecycleResult.Success();
        }
        State = TaskbarOwnershipState.Restoring;
        try
        {
            if (_lease is null)
            {
                // Before helper readiness no hide was attempted. Do not undo another owner's visibility.
                var released = await Task.Run(() => _visibility.ReleaseProtection(_snapshot)).ConfigureAwait(false);
                if (!released.Succeeded) throw new InvalidOperationException(released.Message);
                _snapshot = null;
                State = TaskbarOwnershipState.Inactive;
                return released;
            }
            var restored = await Task.Run(() => _visibility.Restore(_snapshot, false)).ConfigureAwait(false);
            if (!restored.Succeeded) throw new InvalidOperationException(restored.Message);
            if (_lease?.IsAlive == true)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await _lease.CompleteAsync(deadline.Token).ConfigureAwait(false);
            }
            // Also release markers when helper creation failed or the helper exited unexpectedly.
            restored = await Task.Run(() => _visibility.Restore(_snapshot, true)).ConfigureAwait(false);
            if (!restored.Succeeded) throw new InvalidOperationException(restored.Message);
            if (_lease is not null) await _lease.DisposeAsync().ConfigureAwait(false);
            _lease = null;
            _snapshot = null;
            State = TaskbarOwnershipState.Inactive;
            return restored;
        }
        catch (Exception failure)
        {
            State = TaskbarOwnershipState.RecoveryRequired;
            LastError = "Original taskbar restoration could not be verified. " + failure.Message;
            return TaskbarLifecycleResult.Failure(LastError);
        }
    }

    private async Task ObserveRecoveryExitAsync(ITaskbarRecoveryLease observed)
    {
        try { await observed.Completion.ConfigureAwait(false); }
        catch (Exception) { /* Any helper termination is handled as loss of protection below. */ }
        bool notify = false;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ReferenceEquals(_lease, observed) && State == TaskbarOwnershipState.Owned)
            {
                LifecycleTrace.Write("RecoveryHelperExited");
                await RestoreCoreAsync().ConfigureAwait(false);
                LastError = "The recovery helper exited unexpectedly. Taskbar ownership has ended. " + LastError;
                notify = true;
            }
        }
        finally { _gate.Release(); }
        if (notify) OwnershipLost?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        var result = await RestoreAsync().ConfigureAwait(false);
        // Pipe closure requests independent recovery if an in-process restoration failed.
        if (!result.Succeeded && _lease is not null) await _lease.DisposeAsync().ConfigureAwait(false);
    }
}
