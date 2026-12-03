using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

internal static class RestartChecks
{
    internal static async Task RunAsync()
    {
        foreach (bool replacementVisible in new[] { true, false })
        {
            var windows = new Visibility();
            var recovery = new Recovery();
            windows.IsProtected = () => recovery.Leases.LastOrDefault()?.IsAlive == true;
            await using var owner = new TaskbarLifecycleService(windows, recovery);
            var availability = new List<bool>();
            owner.OwnershipAvailabilityChangedAsync = available =>
            {
                availability.Add(available);
                Require(available ? owner.OwnsVisibility && !windows.Visible : !owner.OwnsVisibility && recovery.Leases[0].IsAlive,
                    "suspension is awaited before retirement and resume follows protected acquisition");
                return Task.CompletedTask;
            };
            Require((await owner.AcquireAsync()).Succeeded, "replacement setup acquires original windows");
            windows.Replace(replacementVisible);
            Require((await owner.ValidateOwnershipAsync()).Succeeded && owner.OwnsVisibility && !windows.Visible,
                "Explorer replacement reacquires fresh windows with verified recovery protection");
            Require(recovery.Leases.Count == 2 && recovery.Leases[0].Completed && recovery.Leases[1].IsAlive,
                "old recovery transaction completes before a new helper owns replacement windows");
            Require(availability.SequenceEqual(new[] { false, true }), "replacement sends exactly one suspend and one resume");
            Require((await owner.RestoreAsync()).Succeeded && windows.Visible == replacementVisible,
                "replacement shutdown restores the replacement's own original visibility");
        }

        {
            var windows = new Visibility();
            var recovery = new Recovery();
            windows.IsProtected = () => recovery.Leases.LastOrDefault()?.IsAlive == true;
            await using var owner = new TaskbarLifecycleService(windows, recovery);
            Require((await owner.AcquireAsync()).Succeeded, "absent-shell setup acquires visibility");
            windows.Remove();
            var transition = owner.ValidateOwnershipAsync();
            await windows.MissingCapture.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(!owner.OwnsVisibility && recovery.Leases[0].Completed,
                "missing Explorer windows retire old protection without inventing ownership");
            windows.Replace(true);
            Require((await transition).Succeeded && owner.OwnsVisibility && !windows.Visible,
                "asynchronously recreated taskbar windows receive a fresh protected transaction");
        }
        {
            var windows = new Visibility();
            var recovery = new Recovery();
            windows.IsProtected = () => recovery.Leases.LastOrDefault()?.IsAlive == true;
            await using var owner = new TaskbarLifecycleService(windows, recovery);
            Require((await owner.AcquireAsync()).Succeeded, "cancelled-replacement setup acquires visibility");
            windows.Remove();
            using var cancellation = new CancellationTokenSource();
            var transition = owner.ValidateOwnershipAsync(cancellation.Token);
            await windows.MissingCapture.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            Require(!(await transition).Succeeded && !owner.OwnsVisibility && recovery.Leases.Count == 1,
                "shutdown cancels missing-shell discovery without starting another helper or hiding");
        }
        foreach (bool failRestore in new[] { true, false })
        {
            var windows = new Visibility();
            var recovery = new Recovery();
            windows.IsProtected = () => recovery.Leases.LastOrDefault()?.IsAlive == true;
            await using var owner = new TaskbarLifecycleService(windows, recovery);
            Require((await owner.AcquireAsync()).Succeeded, "replacement-failure setup acquires visibility");
            windows.Replace(true);
            windows.FailRestore = failRestore;
            recovery.RefuseStartup = !failRestore;
            Require(!(await owner.ValidateOwnershipAsync()).Succeeded && !owner.OwnsVisibility && windows.Visible,
                "failed retirement or new readiness never hides replacement windows");
            Require(failRestore ? recovery.Leases[0].IsAlive && owner.State == TaskbarOwnershipState.RecoveryRequired
                    : recovery.Leases[0].Completed && owner.State == TaskbarOwnershipState.Inactive,
                "retirement failure retains old recovery protection; readiness refusal releases unused markers");
            windows.FailRestore = false;
        }
        {
            var windows = new Visibility();
            var recovery = new Recovery();
            windows.IsProtected = () => recovery.Leases.LastOrDefault()?.IsAlive == true;
            await using var owner = new TaskbarLifecycleService(windows, recovery);
            Require((await owner.AcquireAsync()).Succeeded, "resume-failure setup acquires visibility");
            windows.Replace(true);
            owner.OwnershipAvailabilityChangedAsync = available => available
                ? Task.FromException(new IOException("Injected resume failure.")) : Task.CompletedTask;
            Require(!(await owner.ValidateOwnershipAsync()).Succeeded && !owner.OwnsVisibility && windows.Visible &&
                recovery.Leases.All(lease => !lease.IsAlive),
                "failed island resume restores replacement state and releases both helpers");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS: " + message);
    }

    private sealed class Visibility : ITaskbarVisibilityController
    {
        private long _handle = 1;
        private bool _missing;
        public bool FailRestore { get; set; }
        public TaskCompletionSource MissingCapture { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Visible { get; private set; } = true;
        public Func<bool> IsProtected { get; set; } = () => false;
        public void Remove() { _handle++; _missing = true; }
        public void Replace(bool visible) { _handle++; Visible = visible; _missing = false; }
        public TaskbarVisibilityState Capture()
        {
            if (_missing) { MissingCapture.TrySetResult(); throw new TaskbarWindowsUnavailableException(); }
            return new(1, Guid.NewGuid(), true, 0, [new(_handle, 1, 1, 1, "surrogate", Visible)]);
        }
        public void Protect(TaskbarVisibilityState state) { }
        public TaskbarLifecycleResult ReleaseProtection(TaskbarVisibilityState state) => TaskbarLifecycleResult.Success();
        public bool HasWindowSetChanged(TaskbarVisibilityState state) => state.Windows[0].Handle != _handle;
        public bool AreHidden(TaskbarVisibilityState state) => !HasWindowSetChanged(state) && !Visible;
        public void SetVisible(TaskbarVisibilityState state, TaskbarWindowState window, bool visible)
        {
            if (!IsProtected()) throw new Exception("Visibility changed before helper readiness.");
            if (HasWindowSetChanged(state)) throw new Exception("Visibility write used a stale window.");
            Visible = visible;
        }
        public TaskbarLifecycleResult Restore(TaskbarVisibilityState state, bool releaseOwnership)
        {
            if (FailRestore) return TaskbarLifecycleResult.Failure("Injected retirement failure.");
            if (!HasWindowSetChanged(state)) Visible = state.Windows[0].WasVisible;
            return TaskbarLifecycleResult.Success();
        }
    }

    private sealed class Recovery : ITaskbarRecoveryAgent
    {
        public List<Lease> Leases { get; } = [];
        public bool RefuseStartup { get; set; }
        public Task<ITaskbarRecoveryLease> ArmAsync(TaskbarVisibilityState state, CancellationToken cancellationToken)
        {
            if (RefuseStartup) throw new IOException("Injected replacement readiness refusal.");
            var lease = new Lease();
            Leases.Add(lease);
            return Task.FromResult<ITaskbarRecoveryLease>(lease);
        }
    }

    private sealed class Lease : ITaskbarRecoveryLease
    {
        private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsAlive { get; private set; } = true;
        public bool Completed { get; private set; }
        public Task Completion => _exit.Task;
        public Task CompleteAsync(CancellationToken cancellationToken)
        {
            Completed = true;
            IsAlive = false;
            _exit.TrySetResult();
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() { IsAlive = false; _exit.TrySetResult(); return ValueTask.CompletedTask; }
    }
}
