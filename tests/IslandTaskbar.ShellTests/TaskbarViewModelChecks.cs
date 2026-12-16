using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

namespace Microsoft.UI.Dispatching
{
    internal sealed class DispatcherQueue
    {
        private readonly Queue<Action> _pending = new();
        internal int EnqueuedCount { get; private set; }

        public bool TryEnqueue(Action callback)
        {
            EnqueuedCount++;
            _pending.Enqueue(callback);
            return true;
        }

        internal void Drain()
        {
            while (_pending.TryDequeue(out var callback)) callback();
        }
    }
}

namespace Microsoft.UI.Xaml
{
    internal enum Visibility { Visible, Collapsed }
}

namespace IslandTaskbar.ViewModels
{
    public sealed class RunningWindowItemViewModel
    {
        private RunningWindow _window;
        internal RunningWindowItemViewModel(RunningWindow window) => _window = window;
        internal RunningWindow Window => _window;
        internal RunningWindowId Id => _window.Id;
        internal void Update(RunningWindow window) => _window = window;
    }

    public sealed class PinnedAppItemViewModel
    {
        private PinnedApp _pin;
        private PinnedAppRuntimeState? _runtime;
        internal PinnedAppItemViewModel(PinnedApp pin, PinnedAppRuntimeState? runtime)
        {
            _pin = pin;
            _runtime = runtime;
        }
        internal PinId Id => _pin.Id;
        internal void Update(PinnedApp pin, PinnedAppRuntimeState? runtime)
        {
            _pin = pin;
            _runtime = runtime;
        }
    }
}

internal static class TaskbarViewModelChecks
{
    private static readonly TimeSpan BoundedWait = TimeSpan.FromSeconds(10);

    internal static async Task RunAsync(Action<bool, string> check)
    {
        await CheckFailedPinsInitStillCleansUpAllServicesAsync(check);
        await CheckFailedWindowsInitStillCleansUpAllServicesAsync(check);
        await CheckFailedInitAndCleanupFailuresPreserveAllExceptionsAndOrderAsync(check);
        await CheckCleanupFailureIsolationDuringNormalDisposalAsync(check);
        await CheckRepeatedDisposalIsExactlyOnceAsync(check);
        await CheckCancellationDuringInitCleansUpWithoutThrowingAsync(check);
        await CheckSyncPinsInitFailureCancelsWindowsInitAndCleansUpAsync(check);
        await CheckSuccessfulInitAndNormalDisposalRemainUnchangedAsync(check);
    }

    private static async Task CheckFailedPinsInitStillCleansUpAllServicesAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowSystem = new FakeWindowSystem(order);
        var windows = new WindowManagerService(windowSystem);
        var expectedFailure = new InvalidOperationException("pins initialization boom");
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = _ => Task.FromException<PinsLoadResult>(expectedFailure)
        };
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(windows, pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        Exception? observedInitFailure = null;
        try { await initTask; }
        catch (Exception ex) { observedInitFailure = ex; }

        check(ReferenceEquals(observedInitFailure, expectedFailure) && windowSystem.InitializeCalls == 1,
            "failed pins initialization propagates original exception after window service is acquired");

        Exception? observedDisposeFailure = null;
        try { await vm.DisposeAsync(); }
        catch (Exception ex) { observedDisposeFailure = ex; }

        check(ReferenceEquals(observedDisposeFailure, expectedFailure),
            "disposal after failed initialization preserves original initialization exception");
        check(applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "disposal after failed initialization cleans up every acquired service in dependency order");
    }

    private static async Task CheckFailedWindowsInitStillCleansUpAllServicesAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var expectedFailure = new NotSupportedException("window hooks unsupported");
        var windowSystem = new FakeWindowSystem(order)
        {
            InitializeHandler = () => throw expectedFailure
        };
        var windows = new WindowManagerService(windowSystem);
        var pins = new FakePinManagerService(order);
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(windows, pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        Exception? observedDisposeFailure = null;
        try { await vm.DisposeAsync(); }
        catch (Exception ex) { observedDisposeFailure = ex; }

        check(initTask.IsFaulted && ReferenceEquals(initTask.Exception?.InnerException, expectedFailure) &&
            ReferenceEquals(observedDisposeFailure, expectedFailure),
            "disposal invoked directly after failed window initialization surfaces original initialization exception");
        check(pins.InitializeCalls == 1 && applications.DisposeCalls == 1 && pins.DisposeCalls == 1 &&
            windowSystem.DisposeCalls == 1 && order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "disposal cleans up acquired pins, applications, and windows services when window initialization fails");
    }

    private static async Task CheckFailedInitAndCleanupFailuresPreserveAllExceptionsAndOrderAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var initFailure = new InvalidOperationException("init failed after acquiring windows");
        var appDisposeFailure = new IOException("applications cleanup failed");
        var pinDisposeFailure = new UnauthorizedAccessException("pins cleanup failed");

        var windowSystem = new FakeWindowSystem(order);
        var windows = new WindowManagerService(windowSystem);
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = _ => Task.FromException<PinsLoadResult>(initFailure),
            DisposeFailure = pinDisposeFailure
        };
        var applications = new FakeApplicationLauncherService(order)
        {
            DisposeFailure = appDisposeFailure
        };
        var vm = new TaskbarViewModel(windows, pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        try { await initTask; }
        catch (InvalidOperationException) { }

        AggregateException? observed = null;
        try { await vm.DisposeAsync(); }
        catch (AggregateException ex) { observed = ex; }

        check(applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "cleanup failures after failed initialization do not prevent remaining services from being cleaned up");
        check(observed is not null && observed.InnerExceptions.Count == 3 &&
            ReferenceEquals(observed.InnerExceptions[0], initFailure) &&
            ReferenceEquals(observed.InnerExceptions[1], appDisposeFailure) &&
            ReferenceEquals(observed.InnerExceptions[2], pinDisposeFailure),
            "combined initialization and cleanup failures keep original initialization exception and all cleanup exceptions observable");
    }

    private static async Task CheckCleanupFailureIsolationDuringNormalDisposalAsync(Action<bool, string> check)
    {
        // Applications dispose throws -> pins and windows still dispose; single exception propagates directly.
        var order1 = new List<string>();
        var appFailure = new InvalidOperationException("applications dispose failed");
        var windowSystem1 = new FakeWindowSystem(order1);
        var pins1 = new FakePinManagerService(order1);
        var apps1 = new FakeApplicationLauncherService(order1) { DisposeFailure = appFailure };
        var vm1 = new TaskbarViewModel(new WindowManagerService(windowSystem1), pins1, apps1, new DispatcherQueue());
        await vm1.InitializeAsync(CancellationToken.None);
        Exception? observed1 = null;
        try { await vm1.DisposeAsync(); }
        catch (Exception ex) { observed1 = ex; }
        check(ReferenceEquals(observed1, appFailure) &&
            apps1.DisposeCalls == 1 && pins1.DisposeCalls == 1 && windowSystem1.DisposeCalls == 1 &&
            order1.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "applications cleanup failure still disposes pins and windows and propagates exact exception");

        // Pins dispose throws -> windows still disposes; single exception propagates directly.
        var order2 = new List<string>();
        var pinFailure = new InvalidOperationException("pins dispose failed");
        var windowSystem2 = new FakeWindowSystem(order2);
        var pins2 = new FakePinManagerService(order2) { DisposeFailure = pinFailure };
        var apps2 = new FakeApplicationLauncherService(order2);
        var vm2 = new TaskbarViewModel(new WindowManagerService(windowSystem2), pins2, apps2, new DispatcherQueue());
        await vm2.InitializeAsync(CancellationToken.None);
        Exception? observed2 = null;
        try { await vm2.DisposeAsync(); }
        catch (Exception ex) { observed2 = ex; }
        check(ReferenceEquals(observed2, pinFailure) &&
            apps2.DisposeCalls == 1 && pins2.DisposeCalls == 1 && windowSystem2.DisposeCalls == 1 &&
            order2.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "pins cleanup failure still disposes windows and propagates exact exception");

        // Applications and windows both throw -> pins still disposes in order and AggregateException preserves both.
        var order3 = new List<string>();
        var appFailure3 = new InvalidOperationException("app failure 3");
        var winFailure3 = new InvalidOperationException("windows failure 3");
        var windowSystem3 = new FakeWindowSystem(order3) { DisposeFailure = winFailure3 };
        var pins3 = new FakePinManagerService(order3);
        var apps3 = new FakeApplicationLauncherService(order3) { DisposeFailure = appFailure3 };
        var vm3 = new TaskbarViewModel(new WindowManagerService(windowSystem3), pins3, apps3, new DispatcherQueue());
        await vm3.InitializeAsync(CancellationToken.None);
        AggregateException? observed3 = null;
        try { await vm3.DisposeAsync(); }
        catch (AggregateException ex) { observed3 = ex; }
        check(observed3 is not null && observed3.InnerExceptions.Count == 2 &&
            ReferenceEquals(observed3.InnerExceptions[0], appFailure3) &&
            ReferenceEquals(observed3.InnerExceptions[1], winFailure3) &&
            apps3.DisposeCalls == 1 && pins3.DisposeCalls == 1 && windowSystem3.DisposeCalls == 1 &&
            order3.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "multiple cleanup failures still dispose every service in order and report all failures");
    }

    private static async Task CheckRepeatedDisposalIsExactlyOnceAsync(Action<bool, string> check)
    {
        // Repeated disposal after failed initialization
        var failedOrder = new List<string>();
        var initFailure = new InvalidOperationException("init failed before repeated disposal");
        var failedWindows = new FakeWindowSystem(failedOrder);
        var failedPins = new FakePinManagerService(failedOrder)
        {
            InitializeHandler = _ => Task.FromException<PinsLoadResult>(initFailure)
        };
        var failedApps = new FakeApplicationLauncherService(failedOrder);
        var failedVm = new TaskbarViewModel(new WindowManagerService(failedWindows), failedPins, failedApps, new DispatcherQueue());

        try { await failedVm.InitializeAsync(CancellationToken.None); }
        catch (InvalidOperationException) { }

        Exception? firstDisposeEx = null;
        try { await failedVm.DisposeAsync(); }
        catch (Exception ex) { firstDisposeEx = ex; }

        Exception? secondDisposeEx = null;
        try { await failedVm.DisposeAsync(); }
        catch (Exception ex) { secondDisposeEx = ex; }

        failedVm.Dispose();
        check(ReferenceEquals(firstDisposeEx, initFailure) && ReferenceEquals(secondDisposeEx, initFailure) &&
            failedApps.DisposeCalls == 1 && failedPins.DisposeCalls == 1 && failedWindows.DisposeCalls == 1,
            "repeated disposal after failed initialization never double-disposes services and preserves cached failure");

        // Repeated disposal after successful initialization
        var okOrder = new List<string>();
        var okWindows = new FakeWindowSystem(okOrder);
        var okPins = new FakePinManagerService(okOrder);
        var okApps = new FakeApplicationLauncherService(okOrder);
        var okVm = new TaskbarViewModel(new WindowManagerService(okWindows), okPins, okApps, new DispatcherQueue());
        await okVm.InitializeAsync(CancellationToken.None);
        await okVm.DisposeAsync();
        await okVm.DisposeAsync();
        okVm.Dispose();
        check(okApps.DisposeCalls == 1 && okPins.DisposeCalls == 1 && okWindows.DisposeCalls == 1 &&
            okOrder.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "repeated disposal after successful initialization disposes every service exactly once");
    }

    private static async Task CheckCancellationDuringInitCleansUpWithoutThrowingAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pinsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var windowSystem = new FakeWindowSystem(order)
        {
            EnumerateHandler = async token =>
            {
                windowsEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Array.Empty<RunningWindow>();
            }
        };
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = async token =>
            {
                pinsEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return FakePinManagerService.EmptyLoadResult;
            }
        };
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        await Task.WhenAll(windowsEntered.Task, pinsEntered.Task).WaitAsync(BoundedWait);

        await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait);
        check(initTask.IsCanceled && applications.DisposeCalls == 1 && pins.DisposeCalls == 1 &&
            windowSystem.DisposeCalls == 1 && order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "cancellation during in-flight initialization completes disposal cleanly without throwing or deadlocking");
    }

    private static async Task CheckSyncPinsInitFailureCancelsWindowsInitAndCleansUpAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var syncFailure = new InvalidOperationException("synchronous pins initialization throw");

        var windowSystem = new FakeWindowSystem(order)
        {
            EnumerateHandler = async token =>
            {
                windowsEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Array.Empty<RunningWindow>();
            }
        };
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = _ => throw syncFailure
        };
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        Exception? initObserved = null;
        try { await initTask.WaitAsync(BoundedWait); }
        catch (Exception ex) { initObserved = ex; }

        Exception? disposeObserved = null;
        try { await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait); }
        catch (Exception ex) { disposeObserved = ex; }

        check(ReferenceEquals(initObserved, syncFailure) && ReferenceEquals(disposeObserved, syncFailure) &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "synchronous pins initialization failure cancels in-flight window init without deadlock and cleans up all services");
    }

    private static async Task CheckSuccessfulInitAndNormalDisposalRemainUnchangedAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var dispatcher = new DispatcherQueue();
        var runningWindow = new RunningWindow(new RunningWindowId(0x1234, 42, 7, 1), "Notepad", "notepad", @"C:\Windows\notepad.exe", false, true, null);
        var pinId = new PinId(Guid.NewGuid());
        var pinnedApp = new PinnedApp(pinId, "Notepad", new LaunchReference(LaunchReferenceKind.Executable, @"C:\Windows\notepad.exe"), null, 0);

        var windowSystem = new FakeWindowSystem(order)
        {
            EnumerateHandler = _ => Task.FromResult<IReadOnlyList<RunningWindow>>(new[] { runningWindow })
        };
        var pins = new FakePinManagerService(order)
        {
            Snapshot = new PinManagerSnapshot(true, ImmutableArray.Create(pinnedApp),
                ImmutableDictionary<PinId, PinnedAppRuntimeState>.Empty, PinsWriteAccess.Writable, "rev-1")
        };
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, dispatcher);

        await vm.InitializeAsync(CancellationToken.None);
        check(vm.Windows.Count == 1 && vm.Windows[0].Id == runningWindow.Id &&
            vm.Pins.Count == 1 && vm.Pins[0].Id == pinId,
            "successful initialization populates windows and pins unchanged");

        await vm.DisposeAsync();
        int enqueuedAtDispose = dispatcher.EnqueuedCount;
        pins.RaiseChanged();
        windowSystem.RaiseChanged();
        dispatcher.Drain();
        check(applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }) &&
            dispatcher.EnqueuedCount == enqueuedAtDispose,
            "normal disposal completes cleanly in dependency order and detaches service events");
    }

    private sealed class FakeWindowSystem : IWindowSystem
    {
        private readonly List<string> _disposeOrder;
        internal FakeWindowSystem(List<string> disposeOrder) => _disposeOrder = disposeOrder;
        internal int InitializeCalls { get; private set; }
        internal int DisposeCalls { get; private set; }
        internal Action? InitializeHandler { get; set; }
        internal Func<CancellationToken, Task<IReadOnlyList<RunningWindow>>>? EnumerateHandler { get; set; }
        internal Exception? DisposeFailure { get; set; }
        public event EventHandler? WindowsChanged;

        public void Initialize()
        {
            InitializeCalls++;
            InitializeHandler?.Invoke();
        }

        public Task<IReadOnlyList<RunningWindow>> EnumerateAsync(CancellationToken cancellationToken) =>
            EnumerateHandler is not null
                ? EnumerateHandler(cancellationToken)
                : Task.FromResult<IReadOnlyList<RunningWindow>>(Array.Empty<RunningWindow>());

        public Task<WindowActivationResult> ActivateAsync(RunningWindow window, CancellationToken cancellationToken) =>
            Task.FromResult(WindowActivationResult.Success);

        internal void RaiseChanged() => WindowsChanged?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
            DisposeCalls++;
            _disposeOrder.Add("windows");
            if (DisposeFailure is not null) throw DisposeFailure;
        }
    }

    private sealed class FakePinManagerService : IPinManagerService
    {
        internal static readonly PinsLoadResult EmptyLoadResult =
            new(PinsLoadStatus.Missing, new PinsData(1, ImmutableArray<PinnedApp>.Empty), null, PinsWriteAccess.Writable);

        private readonly List<string> _disposeOrder;
        internal FakePinManagerService(List<string> disposeOrder) => _disposeOrder = disposeOrder;
        internal int InitializeCalls { get; private set; }
        internal int DisposeCalls { get; private set; }
        internal Func<CancellationToken, Task<PinsLoadResult>>? InitializeHandler { get; set; }
        internal Exception? DisposeFailure { get; set; }
        internal PinManagerSnapshot Snapshot { get; set; } = new(false, ImmutableArray<PinnedApp>.Empty,
            ImmutableDictionary<PinId, PinnedAppRuntimeState>.Empty, PinsWriteAccess.Writable, null);

        public event EventHandler? Changed;
        public PinManagerSnapshot Current => Snapshot;

        public Task<PinsLoadResult> InitializeAsync(CancellationToken cancellationToken)
        {
            InitializeCalls++;
            return InitializeHandler is not null
                ? InitializeHandler(cancellationToken)
                : Task.FromResult(EmptyLoadResult);
        }

        public Task<PinMutationResult> PinAsync(LaunchReference source, CancellationToken cancellationToken) =>
            Task.FromResult(new PinMutationResult(PinMutationStatus.Unchanged));

        public Task<PinMutationResult> UnpinAsync(PinId pinId, CancellationToken cancellationToken) =>
            Task.FromResult(new PinMutationResult(PinMutationStatus.Unchanged));

        public Task<PinMutationResult> MoveAsync(PinId pinId, PinId? beforePinId, CancellationToken cancellationToken) =>
            Task.FromResult(new PinMutationResult(PinMutationStatus.Unchanged));

        public Task<ApplicationWindowIdentityResult> ResolveWindowAsync(RunningWindowId runningWindowId, CancellationToken cancellationToken) =>
            Task.FromResult(new ApplicationWindowIdentityResult(ApplicationResolutionStatus.Missing, null, null));

        public Task RefreshAvailabilityAsync(PinId pinId, CancellationToken cancellationToken) => Task.CompletedTask;

        internal void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            _disposeOrder.Add("pins");
            if (DisposeFailure is not null) return ValueTask.FromException(DisposeFailure);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeApplicationLauncherService : IApplicationLauncherService
    {
        private readonly List<string> _disposeOrder;
        internal FakeApplicationLauncherService(List<string> disposeOrder) => _disposeOrder = disposeOrder;
        internal int DisposeCalls { get; private set; }
        internal Exception? DisposeFailure { get; set; }

        public Task<ApplicationLaunchResult> OpenAsync(PinId pinId, CancellationToken cancellationToken) =>
            Task.FromResult(new ApplicationLaunchResult(ApplicationLaunchStatus.Accepted));

        public Task<ApplicationSourceSelectionResult> SelectSourceAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ApplicationSourceSelectionResult(ApplicationSourceSelectionStatus.Canceled, null));

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            _disposeOrder.Add("applications");
            if (DisposeFailure is not null) return ValueTask.FromException(DisposeFailure);
            return ValueTask.CompletedTask;
        }
    }
}
