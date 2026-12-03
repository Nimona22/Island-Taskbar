using System;

namespace IslandTaskbar.Models;

/// <summary>Original state for one acquired window, including protection against recycled HWNDs.</summary>
internal sealed record TaskbarWindowState(long Handle, int ProcessId, long ProcessStartedUtcTicks,
    uint ThreadId, string ClassName, bool WasVisible);

/// <summary>US-002/003 transaction data. Auto-hide flags are observed, never changed.</summary>
internal sealed record TaskbarVisibilityState(int SchemaVersion, Guid TransactionId, bool Surrogate,
    uint AppBarState, TaskbarWindowState[] Windows)
{
    public string OwnershipProperty => "IslandTaskbar.Visibility." + TransactionId.ToString("N");
    public string OwnershipReservation => "Local\\IslandTaskbar.RecoveryOwnership." +
        (Surrogate ? "Surrogate." + Windows[0].ProcessId : "Native");
}

internal enum TaskbarOwnershipState { Inactive, Acquiring, Owned, Reacquiring, Restoring, RecoveryRequired }

internal sealed class TaskbarWindowsUnavailableException() : InvalidOperationException("No taskbar windows were discovered.");

internal sealed record TaskbarLifecycleResult(bool Succeeded, string Message)
{
    public static TaskbarLifecycleResult Success(string message = "Original taskbar state restored.") => new(true, message);
    public static TaskbarLifecycleResult Failure(string message) => new(false, message);
}
