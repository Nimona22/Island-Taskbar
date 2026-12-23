using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

internal static class LifecycleChecks
{
    internal static async Task RunAsync()
    {
        int checks = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new Exception("FAIL: " + name);
            checks++;
            Console.WriteLine("PASS: " + name);
        }

        foreach (bool originalVisible in new[] { false, true })
        foreach (uint autoHide in new uint[] { 0, 1 })
        {
            var native = new Visibility(originalVisible, autoHide);
            var helper = new Recovery();
            native.IsProtected = () => helper.Lease.IsAlive;
            await using var owner = new TaskbarLifecycleService(native, helper);
            var acquired = await owner.AcquireAsync();
            Check(acquired.Succeeded && owner.OwnsVisibility && !native.Visible,
                $"acquires original visible={originalVisible}, autoHide={autoHide} only after helper readiness");
            Check(native.AutoHide == autoHide, "acquisition preserves auto-hide flags");
            var restored = await owner.RestoreAsync();
            Check(restored.Succeeded && !owner.OwnsVisibility && native.Visible == originalVisible && native.AutoHide == autoHide,
                "normal restoration is exact for captured visibility and auto-hide");
            Check(!helper.Lease.IsAlive && helper.Lease.CompleteCalls == 1, "helper is stopped after successful normal restoration");
            Check((await owner.RestoreAsync()).Succeeded && native.Visible == originalVisible, "repeated restoration is idempotent");
        }

        {
            var native = new Visibility(true, 1);
            var helper = new Recovery { RefuseStartup = true };
            await using var owner = new TaskbarLifecycleService(native, helper);
            Check(!(await owner.AcquireAsync()).Succeeded && !owner.OwnsVisibility && native.HideCalls == 0 && native.Visible,
                "helper startup failure prevents any hiding");
        }
        {
            var native = new Visibility(true, 0) { FailHide = true };
            var helper = new Recovery();
            native.IsProtected = () => helper.Lease.IsAlive;
            await using var owner = new TaskbarLifecycleService(native, helper);
            Check(!(await owner.AcquireAsync()).Succeeded && native.Visible && !owner.OwnsVisibility,
                "failure after partial hide rolls original visibility back");
            Check(!helper.Lease.IsAlive, "successful acquisition rollback releases helper");
        }
        {
            var native = new Visibility(true, 0) { FailCapture = true };
            await using var owner = new TaskbarLifecycleService(native, new Recovery());
            Check(!(await owner.AcquireAsync()).Succeeded && !owner.OwnsVisibility && native.Visible && native.HideCalls == 0,
                "capture failure refuses ownership without changing any visibility");
        }
        {
            var native = new Visibility(true, 0);
            var helper = new Recovery();
            native.IsProtected = () => helper.Lease.IsAlive;
            native.AfterHide = helper.Lease.Crash;
            await using var owner = new TaskbarLifecycleService(native, helper);
            Check(!(await owner.AcquireAsync()).Succeeded && !owner.OwnsVisibility && native.Visible,
                "helper death during acquisition prevents ownership and rolls changed visibility back");
        }
        {
            var native = new Visibility(true, 0);
            var helper = new Recovery { RefuseStartup = true };
            await using var owner = new TaskbarLifecycleService(native, helper);
            Check(!(await owner.AcquireAsync()).Succeeded && owner.State == TaskbarOwnershipState.Inactive,
                "startup refusal releases the transaction for a later retry");
            helper.RefuseStartup = false;
            native.IsProtected = () => helper.Lease.IsAlive;
            Check((await owner.AcquireAsync()).Succeeded, "acquisition can be retried after helper startup recovers");
        }
        {
            var native = new Visibility(true, 0);
            var helper = new Recovery();
            native.IsProtected = () => helper.Lease.IsAlive;
            await using var owner = new TaskbarLifecycleService(native, helper);
            Check((await owner.AcquireAsync()).Succeeded, "restoration-failure setup acquires visibility");
            native.FailRestore = true;
            Check(!(await owner.RestoreAsync()).Succeeded && !owner.OwnsVisibility &&
                owner.State == TaskbarOwnershipState.RecoveryRequired && helper.Lease.IsAlive,
                "failed restoration reports recovery required and retains the armed helper");
            native.FailRestore = false;
            Check((await owner.RestoreAsync()).Succeeded && native.Visible && !helper.Lease.IsAlive,
                "restoration can be retried after a transient failure");
        }
        {
            var native = new Visibility(true, 0);
            var helper = new Recovery();
            native.IsProtected = () => helper.Lease.IsAlive;
            await using var owner = new TaskbarLifecycleService(native, helper);
            Check((await owner.AcquireAsync()).Succeeded, "window-reappearance setup acquires visibility");
            native.Reveal();
            Check(!(await owner.ValidateOwnershipAsync()).Succeeded && !owner.OwnsVisibility && native.Visible,
                "native-window reappearance ends ownership and restores the captured state");
        }
        {
            var native = new Visibility(true, 0);
            var helper = new Recovery();
            native.IsProtected = () => helper.Lease.IsAlive;
            await using var owner = new TaskbarLifecycleService(native, helper);
            var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            owner.OwnershipLost += (_, _) => lost.TrySetResult();
            Check((await owner.AcquireAsync()).Succeeded, "helper-loss setup acquires visibility");
            helper.Lease.Crash();
            await lost.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(!owner.OwnsVisibility && native.Visible, "unexpected helper death restores in the live main process and reports ownership loss");
        }
        {
            var native = new Visibility(true, 0);
            var helper = new Recovery();
            native.IsProtected = () => helper.Lease.IsAlive;
            await using var owner = new TaskbarLifecycleService(native, helper, reassertVisibility: true);
            bool lostFired = false;
            owner.OwnershipLost += (_, _) => lostFired = true;
            Check((await owner.AcquireAsync()).Succeeded, "reassert setup acquires visibility");
            int hidesBefore = native.HideCalls;
            native.Reveal();
            Check((await owner.ValidateOwnershipAsync()).Succeeded && owner.OwnsVisibility && !native.Visible &&
                native.HideCalls == hidesBefore + 1 && !lostFired,
                "transient visibility show with intact markers and lease reasserts hide without losing ownership");
            native.MissingMarker = true;
            native.Reveal();
            Check(!(await owner.ValidateOwnershipAsync()).Succeeded && !owner.OwnsVisibility && lostFired,
                "reassert mode still ends ownership cleanly when the ownership marker is missing");
        }
        {
            var native = new Visibility(true, 0);
            var helper = new Recovery();
            native.IsProtected = () => helper.Lease.IsAlive;
            await using var owner = new TaskbarLifecycleService(native, helper, reassertVisibility: true);
            var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            owner.OwnershipLost += (_, _) => lost.TrySetResult();
            Check((await owner.AcquireAsync()).Succeeded, "reassert helper-loss setup acquires visibility");
            helper.Lease.Crash();
            await lost.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(!owner.OwnsVisibility && native.Visible,
                "reassert mode still ends ownership and restores when the recovery lease dies");
        }
        Console.WriteLine($"{checks} lifecycle component checks passed.");
    }

    private sealed class Visibility(bool initial, uint autoHide) : ITaskbarVisibilityController
    {
        private readonly bool _originalVisible = initial;
        public bool Visible { get; private set; } = initial;
        public uint AutoHide { get; } = autoHide;
        public bool FailHide { get; init; }
        public bool FailCapture { get; init; }
        public bool MissingMarker { get; set; }
        public Action? AfterHide { get; set; }
        public void Reveal() => Visible = true;
        public bool FailRestore { get; set; }
        public int HideCalls { get; private set; }
        public Func<bool> IsProtected { get; set; } = () => false;
        public TaskbarVisibilityState Capture() => FailCapture ? throw new IOException("Injected capture failure.")
            : new(1, Guid.NewGuid(), true, AutoHide, [new(1, 1, 1, 1, "surrogate", _originalVisible)]);
        public void Protect(TaskbarVisibilityState snapshot) { }
        public TaskbarLifecycleResult ReleaseProtection(TaskbarVisibilityState snapshot) => TaskbarLifecycleResult.Success();
        public void SetVisible(TaskbarVisibilityState snapshot, TaskbarWindowState window, bool visible)
        {
            if (MissingMarker) throw new InvalidOperationException("Ownership marker is missing.");
            if (!IsProtected()) throw new Exception("Hide attempted without recovery readiness.");
            HideCalls++;
            Visible = visible;
            AfterHide?.Invoke();
            if (FailHide) throw new Exception("Injected failure after mutation.");
        }
        public bool AreHidden(TaskbarVisibilityState snapshot) => !Visible;
        public bool HasWindowSetChanged(TaskbarVisibilityState snapshot) => false;
        public TaskbarLifecycleResult Restore(TaskbarVisibilityState snapshot, bool releaseOwnership)
        {
            if (FailRestore) return TaskbarLifecycleResult.Failure("Injected restore failure.");
            Visible = snapshot.Windows[0].WasVisible;
            return TaskbarLifecycleResult.Success();
        }
    }

    private sealed class Recovery : ITaskbarRecoveryAgent
    {
        public Lease Lease { get; } = new();
        public bool RefuseStartup { get; set; }
        public Task<ITaskbarRecoveryLease> ArmAsync(TaskbarVisibilityState snapshot, CancellationToken token)
        {
            if (RefuseStartup) throw new IOException("Injected helper startup refusal.");
            Lease.Start();
            return Task.FromResult<ITaskbarRecoveryLease>(Lease);
        }
    }

    private sealed class Lease : ITaskbarRecoveryLease
    {
        private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsAlive { get; private set; }
        public Task Completion => _exit.Task;
        public int CompleteCalls { get; private set; }
        public void Start() => IsAlive = true;
        public void Crash() { IsAlive = false; _exit.TrySetResult(); }
        public Task CompleteAsync(CancellationToken token) { CompleteCalls++; Crash(); return Task.CompletedTask; }
        public ValueTask DisposeAsync() { Crash(); return ValueTask.CompletedTask; }
    }
}
