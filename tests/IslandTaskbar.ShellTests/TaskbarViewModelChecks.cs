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

        public bool HasThreadAccess => true;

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
    public enum Visibility { Visible, Collapsed }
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
        private RunningWindow? _runningWindow;
        internal PinnedAppItemViewModel(PinnedApp pin, PinnedAppRuntimeState? runtime, RunningWindow? runningWindow = null)
        {
            _pin = pin;
            _runtime = runtime;
            _runningWindow = runningWindow;
        }
        internal PinId Id => _pin.Id;
        internal RunningWindowId? PrimaryRunningWindowId => _runningWindow?.Id;
        public bool IsRunning => _runningWindow is not null || _runtime?.Presence == ApplicationPresence.Running;
        public bool IsActiveWindow => _runningWindow?.IsActive == true;
        internal void Update(PinnedApp pin, PinnedAppRuntimeState? runtime, RunningWindow? runningWindow = null)
        {
            _pin = pin;
            _runtime = runtime;
            _runningWindow = runningWindow;
        }
    }
}

internal static partial class TaskbarViewModelChecks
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
        await CheckConcurrentDisposalIsExactlyOnceAsync(check);
        await CheckReentrantDisposalDuringCancellationSharesTaskAsync(check);
        await CheckDisposalObservesPublishedInitializationAsync(check);
        await CheckInitializeAfterDisposalDoesNotStartServicesAsync(check);
        await CheckCancellationCallbackFailureIsPreservedAsync(check);
        await CheckCancellationCallbackOperationCanceledIsPreservedAsync(check);
        await CheckMultipleCancellationCallbackFailuresArePreservedAsync(check);
        await CheckUnrelatedCanceledTokenAfterLinkedCancelIsFailureAsync(check);
        await CheckRequestedCallerCancellationRemainsExpectedAsync(check);
        await CheckMultipleInitFailuresRemainObservableAsync(check);
        await CheckUnexpectedCancellationIsNotSuppressedAsync(check);
        await CheckDerivedLinkedTokenCancellationIsExpectedAsync(check);
        await CheckFaultedOperationCanceledExceptionRemainsFailureAsync(check);
        await CheckRepeatedInitializationSharesTaskAsync(check);
        await CheckInitializationWinsPublicationDisposalRaceAsync(check);
        await CheckStatusClearAndAutoClearAsync(check);
        await CheckUnifiedPinnedRunningAndWindowActionsAsync(check);
    }

    private static async Task CheckUnifiedPinnedRunningAndWindowActionsAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var dispatcher = new DispatcherQueue();
        var pinnedExe = @"C:\Apps\Alpha.exe";
        var unpinnedExe = @"C:\Apps\Beta.exe";
        var packagedAumid = "Contoso.Notes_8wekyb3d8bbwe!App";

        var w1 = new RunningWindow(new RunningWindowId(1, 100, 10, 1), "Alpha - Main", "Alpha", pinnedExe, false, false, null);
        var w2 = new RunningWindow(new RunningWindowId(2, 100, 10, 2), "Alpha - Active", "Alpha", pinnedExe.ToLowerInvariant(), false, true, null);
        var w3 = new RunningWindow(new RunningWindowId(3, 200, 20, 3), "Notes", "ApplicationFrameHost", @"C:\Windows\System32\ApplicationFrameHost.exe", false, false, null);
        var w4 = new RunningWindow(new RunningWindowId(4, 300, 30, 4), "Beta", "Beta", unpinnedExe, false, false, null);

        var pinAlphaId = new PinId(Guid.NewGuid());
        var pinNotesId = new PinId(Guid.NewGuid());
        var pinArgShortcutId = new PinId(Guid.NewGuid());
        var pinOfflineId = new PinId(Guid.NewGuid());

        var pinAlpha = new PinnedApp(pinAlphaId, "Alpha", new LaunchReference(LaunchReferenceKind.Executable, pinnedExe), null, 0);
        var pinNotes = new PinnedApp(pinNotesId, "Notes", new LaunchReference(LaunchReferenceKind.PackagedApplication, packagedAumid), null, 1);
        var pinArgShortcut = new PinnedApp(pinArgShortcutId, "Alpha Arg", new LaunchReference(LaunchReferenceKind.Shortcut, @"C:\Apps\AlphaArg.lnk"), null, 2);
        var pinOffline = new PinnedApp(pinOfflineId, "Offline", new LaunchReference(LaunchReferenceKind.Executable, @"C:\Apps\Offline.exe"), null, 3);

        var runtimeStates = ImmutableDictionary<PinId, PinnedAppRuntimeState>.Empty
            .Add(pinAlphaId, new PinnedAppRuntimeState(new ApplicationResolutionResult(ApplicationResolutionStatus.Available,
                new ApplicationDetails(pinAlpha.LaunchReference, "Alpha", new ApplicationIdentity(ApplicationIdentityKind.ExecutablePath, pinnedExe), null)),
                ApplicationPresence.Unknown))
            .Add(pinNotesId, new PinnedAppRuntimeState(new ApplicationResolutionResult(ApplicationResolutionStatus.Available,
                new ApplicationDetails(pinNotes.LaunchReference, "Notes", new ApplicationIdentity(ApplicationIdentityKind.AppUserModelId, packagedAumid), null)),
                ApplicationPresence.Unknown))
            .Add(pinArgShortcutId, new PinnedAppRuntimeState(new ApplicationResolutionResult(ApplicationResolutionStatus.Available,
                new ApplicationDetails(pinArgShortcut.LaunchReference, "Alpha Arg", null, null)),
                ApplicationPresence.Unknown))
            .Add(pinOfflineId, new PinnedAppRuntimeState(new ApplicationResolutionResult(ApplicationResolutionStatus.Available,
                new ApplicationDetails(pinOffline.LaunchReference, "Offline", new ApplicationIdentity(ApplicationIdentityKind.ExecutablePath, @"C:\Apps\Offline.exe"), null)),
                ApplicationPresence.Unknown));

        var windowIdentities = ImmutableDictionary<RunningWindowId, ApplicationIdentity>.Empty
            .Add(w3.Id, new ApplicationIdentity(ApplicationIdentityKind.AppUserModelId, packagedAumid));

        var windowSystem = new FakeWindowSystem(order)
        {
            EnumerateHandler = _ => Task.FromResult<IReadOnlyList<RunningWindow>>(new[] { w1, w2, w3, w4 })
        };
        var pins = new FakePinManagerService(order)
        {
            Snapshot = new PinManagerSnapshot(
                true,
                ImmutableArray.Create(pinAlpha, pinNotes, pinArgShortcut, pinOffline),
                runtimeStates,
                PinsWriteAccess.Writable,
                "rev-1",
                null,
                windowIdentities)
        };
        var applications = new FakeApplicationLauncherService(order);
        await using var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, dispatcher);

        await vm.InitializeAsync(CancellationToken.None);
        dispatcher.Drain();

        var alphaVm = vm.Pins.Single(p => p.Id == pinAlphaId);
        var notesVm = vm.Pins.Single(p => p.Id == pinNotesId);
        var argVm = vm.Pins.Single(p => p.Id == pinArgShortcutId);
        var offlineVm = vm.Pins.Single(p => p.Id == pinOfflineId);

        check(alphaVm.IsRunning && alphaVm.IsActiveWindow && alphaVm.PrimaryRunningWindowId == w2.Id,
            "pinned EXE matches running windows case-insensitively and picks the active window as primary");
        check(notesVm.IsRunning && !notesVm.IsActiveWindow && notesVm.PrimaryRunningWindowId == w3.Id,
            "pinned packaged app matches its running window via PinManagerSnapshot.WindowIdentities");
        check(!argVm.IsRunning && argVm.PrimaryRunningWindowId is null,
            "argument shortcut with null Identity does not falsely match running windows");
        check(!offlineVm.IsRunning && offlineVm.PrimaryRunningWindowId is null,
            "offline pinned app remains not running");
        check(vm.Windows.Count == 1 && vm.Windows[0].Id == w4.Id,
            "Open windows deduplicates all windows belonging to running pinned apps (multi-window and packaged)");

        bool switchedRunning = await vm.LaunchAsync(alphaVm);
        check(switchedRunning && windowSystem.Activated.SequenceEqual(new[] { w2.Id }) && applications.Opened.Count == 0,
            "clicking a running pinned app activates its primary running window instead of launching a second instance");

        bool switchedOffline = await vm.LaunchAsync(offlineVm);
        check(!switchedOffline && applications.Opened.SequenceEqual(new[] { pinOfflineId }),
            "clicking an offline pinned app launches normally");

        check(await vm.MinimizeWindowAsync(w4.Id, CancellationToken.None) && windowSystem.Minimized.SequenceEqual(new[] { w4.Id }),
            "TaskbarViewModel.MinimizeWindowAsync delegates to IWindowSystem");
        check(await vm.CloseWindowAsync(w4.Id, CancellationToken.None) && windowSystem.Closed.SequenceEqual(new[] { w4.Id }),
            "TaskbarViewModel.CloseWindowAsync delegates to IWindowSystem");
        check(await vm.EndTaskAsync(w4.Id, CancellationToken.None) && windowSystem.Ended.SequenceEqual(new[] { w4.Id }),
            "TaskbarViewModel.EndTaskAsync delegates to IWindowSystem");

        windowSystem.ActionResult = false;
        check(!await vm.CloseWindowAsync(w4.Id, CancellationToken.None) && vm.StatusText == "That window could not be closed.",
            "failed window close surfaces honest command status");
    }

    private static async Task CheckStatusClearAndAutoClearAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var dispatcher = new DispatcherQueue();
        var pins = new FakePinManagerService(order) { PinHandler = _ => new(PinMutationStatus.AlreadyPinned) };
        await using var vm = new TaskbarViewModel(
            new WindowManagerService(new FakeWindowSystem(order)),
            pins,
            new FakeApplicationLauncherService(order),
            dispatcher,
            TimeSpan.FromMilliseconds(50));

        await vm.PinSourceAsync(new LaunchReference(LaunchReferenceKind.Shortcut, "sample.lnk"), CancellationToken.None);
        check(vm.StatusText == "That application is already pinned." && vm.StatusVisibility == Microsoft.UI.Xaml.Visibility.Visible,
            "TaskbarViewModel surfaces status text after a pin command");

        vm.ClearStatus();
        check(vm.StatusText == "No open windows" && vm.StatusVisibility == Microsoft.UI.Xaml.Visibility.Visible,
            "ClearStatus immediately clears transient command status text");

        await vm.PinSourceAsync(new LaunchReference(LaunchReferenceKind.Shortcut, "sample.lnk"), CancellationToken.None);
        check(vm.StatusText == "That application is already pinned.",
            "TaskbarViewModel re-surfaces status text on a subsequent command");

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < deadline && dispatcher.EnqueuedCount == 0)
            await Task.Delay(10);
        dispatcher.Drain();
        check(vm.StatusText == "No open windows",
            "TaskbarViewModel auto-clears transient command status text after the timer expires");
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
        var windowsCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var windowsCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var syncFailure = new InvalidOperationException("synchronous pins initialization throw");

        var windowSystem = new FakeWindowSystem(order)
        {
            EnumerateHandler = async token =>
            {
                token.Register(() => windowsCanceled.TrySetResult());
                windowsEntered.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    return Array.Empty<RunningWindow>();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    windowsCompleted.TrySetResult();
                    throw;
                }
            }
        };
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = token =>
            {
                // Pins throws only after windows has demonstrably entered its pending enumeration.
                if (!windowsEntered.Task.Wait(BoundedWait)) throw new TimeoutException("Window enumeration did not start.");
                token.ThrowIfCancellationRequested();
                throw syncFailure;
            }
        };
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        await windowsEntered.Task.WaitAsync(BoundedWait);
        await windowsCanceled.Task.WaitAsync(BoundedWait);
        await windowsCompleted.Task.WaitAsync(BoundedWait);

        Exception? initObserved = null;
        try { await initTask.WaitAsync(BoundedWait); }
        catch (Exception ex) { initObserved = ex; }

        check(initTask.IsFaulted && ReferenceEquals(initTask.Exception?.InnerException, syncFailure) &&
            ReferenceEquals(initObserved, syncFailure) && windowsCanceled.Task.IsCompleted && windowsCompleted.Task.IsCompleted &&
            windowSystem.DisposeCalls == 0 && pins.DisposeCalls == 0 && applications.DisposeCalls == 0,
            "synchronous pins initialization failure cancels and completes in-flight window initialization before disposal");

        Exception? disposeObserved = null;
        try { await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait); }
        catch (Exception ex) { disposeObserved = ex; }

        check(ReferenceEquals(disposeObserved, syncFailure) &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "synchronous pins initialization failure cleans up all services exactly once in dependency order");
    }

    private static async Task CheckSuccessfulInitAndNormalDisposalRemainUnchangedAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var dispatcher = new DispatcherQueue();
        var runningWindow = new RunningWindow(new RunningWindowId(0x1234, 42, 7, 1), "Notepad", "notepad", @"C:\Windows\notepad.exe", false, true, null);
        var pinId = new PinId(Guid.NewGuid());
        var pinnedApp = new PinnedApp(pinId, "Notepad", new LaunchReference(LaunchReferenceKind.Executable, @"C:\Windows\notepad.exe"), null, 0);
        IReadOnlyList<RunningWindow> currentWindows = new[] { runningWindow };

        var windowSystem = new FakeWindowSystem(order)
        {
            EnumerateHandler = _ => Task.FromResult(currentWindows)
        };
        var windows = new WindowManagerService(windowSystem);
        var pins = new FakePinManagerService(order)
        {
            Snapshot = new PinManagerSnapshot(true, ImmutableArray.Create(pinnedApp),
                ImmutableDictionary<PinId, PinnedAppRuntimeState>.Empty, PinsWriteAccess.Writable, "rev-1")
        };
        var disposeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDispose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var applications = new FakeApplicationLauncherService(order)
        {
            DisposeStarted = disposeStarted,
            ReleaseDispose = releaseDispose
        };
        var vm = new TaskbarViewModel(windows, pins, applications, dispatcher);

        await vm.InitializeAsync(CancellationToken.None);
        check(vm.Windows.Count == 1 && vm.Windows[0].Id == runningWindow.Id &&
            vm.Pins.Count == 1 && vm.Pins[0].Id == pinId,
            "successful initialization populates windows and pins unchanged");
        dispatcher.Drain();
        int enqueuedWhileActive = dispatcher.EnqueuedCount;

        var windowServiceChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        windows.Changed += (_, _) => windowServiceChanged.TrySetResult();
        Task disposeTask = vm.DisposeAsync().AsTask();
        await disposeStarted.Task.WaitAsync(BoundedWait);

        // The view model has unsubscribed both events, while WindowManagerService is still alive because
        // applications disposal is gated. Trigger a real underlying change and observe the real event.
        currentWindows = Array.Empty<RunningWindow>();
        windowSystem.RaiseChanged();
        await windowServiceChanged.Task.WaitAsync(BoundedWait);
        pins.RaiseChanged();
        dispatcher.Drain();
        int enqueuedWhileDetached = dispatcher.EnqueuedCount;

        releaseDispose.TrySetResult();
        await disposeTask.WaitAsync(BoundedWait);
        int enqueuedAfterDispose = dispatcher.EnqueuedCount;
        pins.RaiseChanged();
        windowSystem.RaiseChanged();
        dispatcher.Drain();

        check(enqueuedWhileDetached == enqueuedWhileActive &&
            windowServiceChanged.Task.IsCompleted &&
            dispatcher.EnqueuedCount == enqueuedAfterDispose,
            "view model detaches window and pin service events and enqueues no reconciliation callbacks");
        check(applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "normal disposal completes cleanly in dependency order");
    }

    private static async Task CheckConcurrentDisposalIsExactlyOnceAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var dispatcher = new DispatcherQueue();
        var windowSystem = new FakeWindowSystem(order);
        var pins = new FakePinManagerService(order);
        var disposeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDispose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var applications = new FakeApplicationLauncherService(order)
        {
            DisposeStarted = disposeStarted,
            ReleaseDispose = releaseDispose
        };
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, dispatcher);
        await vm.InitializeAsync(CancellationToken.None);

        Task first = vm.DisposeAsync().AsTask();
        await disposeStarted.Task.WaitAsync(BoundedWait);
        Task second = vm.DisposeAsync().AsTask();
        ValueTask thirdValue = vm.DisposeAsync();
        Task third = thirdValue.AsTask();
        Task fourth = vm.DisposeAsync().AsTask();
        vm.Dispose();

        check(ReferenceEquals(first, second) && ReferenceEquals(first, third) && ReferenceEquals(first, fourth) &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 0 && windowSystem.DisposeCalls == 0,
            "concurrent disposal callers share the same single in-flight disposal task");

        releaseDispose.TrySetResult();
        await Task.WhenAll(first, second, third, fourth).WaitAsync(BoundedWait);

        check(applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "concurrent disposal disposes every service exactly once in dependency order");

        Task afterComplete = vm.DisposeAsync().AsTask();
        check(afterComplete.IsCompletedSuccessfully && ReferenceEquals(afterComplete, first) &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1,
            "disposal after completion returns the same cached completed result without re-disposing");
    }

    private static async Task CheckReentrantDisposalDuringCancellationSharesTaskAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reentered = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackRegistering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskbarViewModel? vm = null;

        var windowSystem = new FakeWindowSystem(order)
        {
            EnumerateHandler = async token =>
            {
                token.Register(() =>
                {
                    // The outer DisposeAsync has published the disposal task and is executing _lifetime.Cancel().
                    // Re-enter DisposeAsync from the cancellation callback; the old check-then-assign code
                    // would start a second disposal here.
                    reentered.TrySetResult(vm!.DisposeAsync().AsTask());
                });
                windowsEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Array.Empty<RunningWindow>();
            }
        };
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = async token =>
            {
                if (!windowsEntered.Task.Wait(BoundedWait)) throw new TimeoutException("Window enumeration did not start.");
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return FakePinManagerService.EmptyLoadResult;
            }
        };
        var applications = new FakeApplicationLauncherService(order);
        vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        await windowsEntered.Task.WaitAsync(BoundedWait);
        ValueTask outerValue = vm.DisposeAsync();
        Task outer = outerValue.AsTask();
        Task inner = await reentered.Task.WaitAsync(BoundedWait);
        await outer.WaitAsync(BoundedWait);

        check(ReferenceEquals(outer, inner) &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "reentrant disposal from a cancellation callback shares the outer disposal task and disposes services exactly once");
    }

    private static async Task CheckDisposalObservesPublishedInitializationAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pinsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePins = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var windowSystem = new FakeWindowSystem(order)
        {
            EnumerateHandler = async token =>
            {
                token.Register(() => cancellationObserved.TrySetResult());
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
                // Deliberately not tied to the cancellation token: disposal must await this initialization
                // task rather than proceeding to service cleanup.
                await releasePins.Task;
                return FakePinManagerService.EmptyLoadResult;
            }
        };
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        await Task.WhenAll(windowsEntered.Task, pinsEntered.Task).WaitAsync(BoundedWait);
        Task disposeTask = vm.DisposeAsync().AsTask();
        await cancellationObserved.Task.WaitAsync(BoundedWait);
        bool waitedForInitialization = !disposeTask.IsCompleted &&
            applications.DisposeCalls == 0 && pins.DisposeCalls == 0 && windowSystem.DisposeCalls == 0;

        releasePins.TrySetResult();
        await disposeTask.WaitAsync(BoundedWait);

        check(waitedForInitialization && initTask.IsCompletedSuccessfully &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "disposal that begins after initialization publication observes and awaits the published initialization task");
    }

    private static async Task CheckInitializeAfterDisposalDoesNotStartServicesAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowSystem = new FakeWindowSystem(order);
        var pins = new FakePinManagerService(order);
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait);
        var initialDisposeCalls = (windowSystem.DisposeCalls, pins.DisposeCalls, applications.DisposeCalls);
        Task late = vm.InitializeAsync(CancellationToken.None);
        Exception? observed = null;
        try { await late.WaitAsync(BoundedWait); }
        catch (Exception ex) { observed = ex; }

        check(windowSystem.InitializeCalls == 0 && pins.InitializeCalls == 0 &&
            initialDisposeCalls == (1, 1, 1) &&
            (windowSystem.DisposeCalls, pins.DisposeCalls, applications.DisposeCalls) == initialDisposeCalls &&
            late.IsFaulted && observed is ObjectDisposedException,
            "initialization attempted after disposal is rejected without starting services or re-disposing them");
    }

    private static async Task CheckCancellationCallbackFailureIsPreservedAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackFailure = new ApplicationException("cancellation callback failed");
        var syncFailure = new InvalidOperationException("synchronous pins initialization throw");

        var windowSystem = new FakeWindowSystem(order)
        {
            EnumerateHandler = async token =>
            {
                token.Register(() => throw callbackFailure);
                windowsEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Array.Empty<RunningWindow>();
            }
        };
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = token =>
            {
                if (!windowsEntered.Task.Wait(BoundedWait)) throw new TimeoutException("Window enumeration did not start.");
                token.ThrowIfCancellationRequested();
                throw syncFailure;
            }
        };
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        await windowsEntered.Task.WaitAsync(BoundedWait);
        Exception? initObserved = null;
        try { await initTask.WaitAsync(BoundedWait); }
        catch (Exception ex) { initObserved = ex; }

        Exception? disposeObserved = null;
        try { await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait); }
        catch (Exception ex) { disposeObserved = ex; }

        bool BothPreserved(Exception? failure)
        {
            var aggregate = failure as AggregateException;
            return aggregate is not null && aggregate.InnerExceptions.Count == 2 &&
                ReferenceEquals(aggregate.InnerExceptions[0], syncFailure) &&
                ReferenceEquals(aggregate.InnerExceptions[1], callbackFailure);
        }

        check(BothPreserved(initObserved) && BothPreserved(disposeObserved),
            "synchronous pins failure and cancellation callback exception are both preserved in order");
        check(order.SequenceEqual(new[] { "applications", "pins", "windows" }) &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1,
            "cancellation callback failure does not prevent ordered exactly-once service cleanup");
    }

    private static async Task CheckCancellationCallbackOperationCanceledIsPreservedAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var foreignSource = new CancellationTokenSource();
        foreignSource.Cancel();
        var callbackFailure = new OperationCanceledException("cancellation callback threw OCE", foreignSource.Token);
        var syncFailure = new InvalidOperationException("synchronous pins initialization throw");

        var windowSystem = new FakeWindowSystem(order)
        {
            EnumerateHandler = async token =>
            {
                token.Register(() => throw callbackFailure);
                windowsEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Array.Empty<RunningWindow>();
            }
        };
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = token =>
            {
                if (!windowsEntered.Task.Wait(BoundedWait)) throw new TimeoutException("Window enumeration did not start.");
                token.ThrowIfCancellationRequested();
                throw syncFailure;
            }
        };
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        await windowsEntered.Task.WaitAsync(BoundedWait);
        Exception? initObserved = null;
        try { await initTask.WaitAsync(BoundedWait); }
        catch (Exception ex) { initObserved = ex; }

        Exception? disposeObserved = null;
        try { await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait); }
        catch (Exception ex) { disposeObserved = ex; }

        bool BothPreserved(Exception? failure)
        {
            var aggregate = failure as AggregateException;
            return aggregate is not null && aggregate.InnerExceptions.Count == 2 &&
                ReferenceEquals(aggregate.InnerExceptions[0], syncFailure) &&
                ReferenceEquals(aggregate.InnerExceptions[1], callbackFailure);
        }

        check(BothPreserved(initObserved) && BothPreserved(disposeObserved),
            "cancellation callback throwing OperationCanceledException is preserved alongside the original initialization failure");
        check(order.SequenceEqual(new[] { "applications", "pins", "windows" }) &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1,
            "cancellation callback OCE does not prevent ordered exactly-once service cleanup");
    }

    private static async Task CheckMultipleCancellationCallbackFailuresArePreservedAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackFailureOne = new ApplicationException("first cancellation callback failed");
        var callbackFailureTwo = new InvalidOperationException("second cancellation callback failed");
        var syncFailure = new InvalidOperationException("synchronous pins initialization throw");

        var windowSystem = new FakeWindowSystem(order)
        {
            EnumerateHandler = async token =>
            {
                token.Register(() => throw callbackFailureOne);
                token.Register(() => throw callbackFailureTwo);
                windowsEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Array.Empty<RunningWindow>();
            }
        };
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = token =>
            {
                if (!windowsEntered.Task.Wait(BoundedWait)) throw new TimeoutException("Window enumeration did not start.");
                token.ThrowIfCancellationRequested();
                throw syncFailure;
            }
        };
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        await windowsEntered.Task.WaitAsync(BoundedWait);
        Exception? initObserved = null;
        try { await initTask.WaitAsync(BoundedWait); }
        catch (Exception ex) { initObserved = ex; }

        Exception? disposeObserved = null;
        try { await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait); }
        catch (Exception ex) { disposeObserved = ex; }

        bool AllPreserved(Exception? failure)
        {
            IReadOnlyCollection<Exception> inner = failure is AggregateException aggregate
                ? aggregate.Flatten().InnerExceptions
                : failure is null ? Array.Empty<Exception>() : new[] { failure };
            return inner.Contains(syncFailure) && inner.Contains(callbackFailureOne) && inner.Contains(callbackFailureTwo);
        }

        check(AllPreserved(initObserved) && AllPreserved(disposeObserved),
            "multiple cancellation callback exceptions are all preserved alongside the original initialization failure");
        check(order.SequenceEqual(new[] { "applications", "pins", "windows" }) &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1,
            "multiple cancellation callback failures do not prevent ordered exactly-once service cleanup");
    }

    private static async Task CheckUnrelatedCanceledTokenAfterLinkedCancelIsFailureAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var pinsRegistered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var foreignSource = new CancellationTokenSource();
        foreignSource.Cancel();
        var unrelated = new OperationCanceledException("unrelated token canceled", foreignSource.Token);

        var windowSystem = new FakeWindowSystem(order);
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = token =>
            {
                var completion = new TaskCompletionSource<PinsLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                token.Register(() => completion.TrySetException(unrelated));
                pinsRegistered.TrySetResult();
                return completion.Task;
            }
        };
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        await pinsRegistered.Task.WaitAsync(BoundedWait);
        // Disposal cancels the linked token; the pins task then faults with an OCE for a different canceled token.
        Exception? disposeObserved = null;
        try { await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait); }
        catch (Exception ex) { disposeObserved = ex; }

        check(ReferenceEquals(disposeObserved, unrelated) &&
            !initTask.IsCanceled &&
            (ReferenceEquals(initTask.Exception?.InnerException, unrelated) ||
             initTask.Exception?.InnerExceptions.Contains(unrelated) == true),
            "unrelated canceled token fault after linked cancellation is preserved as a failure");
        check(applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "unrelated cancellation failure still allows ordered exactly-once service cleanup");
    }

    private static async Task CheckRequestedCallerCancellationRemainsExpectedAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pinsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var caller = new CancellationTokenSource();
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

        Task initTask = vm.InitializeAsync(caller.Token);
        await Task.WhenAll(windowsEntered.Task, pinsEntered.Task).WaitAsync(BoundedWait);
        caller.Cancel();
        Exception? initObserved = null;
        try { await initTask.WaitAsync(BoundedWait); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { initObserved = ex; }
        Exception? disposeObserved = null;
        try { await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait); }
        catch (Exception ex) { disposeObserved = ex; }

        check(initTask.IsCanceled && initObserved is null && disposeObserved is null &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "requested caller cancellation remains expected and disposal completes cleanly");
    }

    private static async Task CheckMultipleInitFailuresRemainObservableAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowFailure = new NotSupportedException("asynchronous windows initialization failure");
        var pinsFailure = new InvalidOperationException("asynchronous pins initialization failure");
        var windowSystem = new FakeWindowSystem(order);
        var pins = new FakePinManagerService(order);
        var applications = new FakeApplicationLauncherService(order);
        var windows = new WindowManagerService(windowSystem);
        var vm = new TaskbarViewModel(windows, pins, applications, new DispatcherQueue());

        // WindowManagerService.InitializeAsync only surfaces window failures for listed types and reports
        // others as a status failure. Both tasks still fail independently: windows via ReportFailure/status
        // and pins via its returned task.
        windowSystem.InitializeHandler = () => throw windowFailure;
        pins.InitializeHandler = _ => Task.FromException<PinsLoadResult>(pinsFailure);

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        Exception? initObserved = null;
        try { await initTask.WaitAsync(BoundedWait); }
        catch (Exception ex) { initObserved = ex; }

        Exception? disposeObserved = null;
        try { await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait); }
        catch (Exception ex) { disposeObserved = ex; }

        static bool ContainsReference(Exception? failure, Exception expected)
        {
            if (failure is AggregateException aggregate)
                return aggregate.Flatten().InnerExceptions.Contains(expected);
            return ReferenceEquals(failure, expected);
        }

        check(ContainsReference(initObserved, windowFailure) && ContainsReference(initObserved, pinsFailure) &&
            ContainsReference(disposeObserved, windowFailure) && ContainsReference(disposeObserved, pinsFailure),
            "both independent initialization failures remain observable after initialization and disposal");
        check(applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "multiple initialization failures still clean up every service exactly once in order");
    }

    private static async Task CheckUnexpectedCancellationIsNotSuppressedAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = _ => Task.FromCanceled<PinsLoadResult>(new CancellationToken(true))
        };
        var windowSystem = new FakeWindowSystem(order);
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        Exception? initObserved = null;
        try { await initTask.WaitAsync(BoundedWait); }
        catch (Exception ex) { initObserved = ex; }

        check(initTask.IsFaulted && initObserved is TaskCanceledException &&
            initTask.Exception?.InnerException is TaskCanceledException,
            "initialization cancellation without a requested cancellation is reported as an unexpected failure");
        Exception? disposeObserved = null;
        try { await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait); }
        catch (Exception ex) { disposeObserved = ex; }

        check(ReferenceEquals(disposeObserved, initObserved) &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "unexpected cancellation is not silently treated as successful cleanup");
    }

    private static async Task CheckDerivedLinkedTokenCancellationIsExpectedAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var pinsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = async token =>
            {
                // Production-representative: PinManagerService/PinsFileService wrap the passed token
                // in their own linked CancellationTokenSource before awaiting.
                using var derived = CancellationTokenSource.CreateLinkedTokenSource(token);
                pinsEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, derived.Token);
                return FakePinManagerService.EmptyLoadResult;
            }
        };
        var windowSystem = new FakeWindowSystem(order);
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        await pinsEntered.Task.WaitAsync(BoundedWait);

        Exception? disposeObserved = null;
        try { await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait); }
        catch (Exception ex) { disposeObserved = ex; }

        check(disposeObserved is null && initTask.IsCanceled &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "cancellation propagated through a service-owned linked token is treated as expected disposal cancellation");
    }

    private static async Task CheckFaultedOperationCanceledExceptionRemainsFailureAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var pinsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var faulted = new OperationCanceledException("pins surfaced a real cancellation fault");
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = token =>
            {
                var completion = new TaskCompletionSource<PinsLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                token.Register(() => completion.TrySetException(faulted));
                pinsEntered.TrySetResult();
                return completion.Task;
            }
        };
        var windowSystem = new FakeWindowSystem(order);
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        await pinsEntered.Task.WaitAsync(BoundedWait);
        Exception? disposeObserved = null;
        try { await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait); }
        catch (Exception ex) { disposeObserved = ex; }

        check(ReferenceEquals(disposeObserved, faulted) && initTask.IsFaulted && !initTask.IsCanceled &&
            ReferenceEquals(initTask.Exception?.InnerException, faulted) &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "faulted task carrying OperationCanceledException remains a failure even when cancellation is requested");
    }

    private static async Task CheckRepeatedInitializationSharesTaskAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pinsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var windowSystem = new FakeWindowSystem(order)
        {
            EnumerateHandler = async token =>
            {
                windowsEntered.TrySetResult();
                await release.Task.WaitAsync(token);
                return Array.Empty<RunningWindow>();
            }
        };
        var pins = new FakePinManagerService(order)
        {
            InitializeHandler = async token =>
            {
                pinsEntered.TrySetResult();
                await release.Task.WaitAsync(token);
                return FakePinManagerService.EmptyLoadResult;
            }
        };
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());

        Task first = vm.InitializeAsync(CancellationToken.None);
        Task second = vm.InitializeAsync(CancellationToken.None);
        await Task.WhenAll(windowsEntered.Task, pinsEntered.Task).WaitAsync(BoundedWait);

        check(ReferenceEquals(first, second) &&
            windowSystem.InitializeCalls == 1 && pins.InitializeCalls == 1 && applications.DisposeCalls == 0,
            "repeated initialization calls share one task and initialize each service exactly once");

        release.TrySetResult();
        await first.WaitAsync(BoundedWait);
        await vm.DisposeAsync().AsTask().WaitAsync(BoundedWait);

        check(first.IsCompletedSuccessfully &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }),
            "disposal observes the shared initialization operation and cleans up exactly once");
    }

    private static async Task CheckInitializationWinsPublicationDisposalRaceAsync(Action<bool, string> check)
    {
        var order = new List<string>();
        var windowSystem = new FakeWindowSystem(order);
        var pins = new FakePinManagerService(order);
        var applications = new FakeApplicationLauncherService(order);
        var vm = new TaskbarViewModel(new WindowManagerService(windowSystem), pins, applications, new DispatcherQueue());
        Task? disposalEntered = null;
        vm.BeforeInitializationStart = () =>
        {
            // Initialization has published its shared task. Disposal runs here, before initialization
            // reaches any service, closing the publication-to-start window.
            disposalEntered = vm.DisposeAsync().AsTask();
        };

        Task initTask = vm.InitializeAsync(CancellationToken.None);
        Task late = vm.InitializeAsync(CancellationToken.None);
        check(disposalEntered is not null && late.IsFaulted &&
            late.Exception?.InnerException is ObjectDisposedException &&
            windowSystem.InitializeCalls == 0 && pins.InitializeCalls == 0,
            "disposal winning immediately after initialization publication rejects later initialization without starting services");

        await disposalEntered!.WaitAsync(BoundedWait);
        check(windowSystem.InitializeCalls == 0 && pins.InitializeCalls == 0 &&
            applications.DisposeCalls == 1 && pins.DisposeCalls == 1 && windowSystem.DisposeCalls == 1 &&
            order.SequenceEqual(new[] { "applications", "pins", "windows" }) && initTask.IsCanceled,
            "pre-start disposal tears down services once and leaves the published initialization task canceled");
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

        internal List<RunningWindowId> Activated { get; } = new();
        internal List<RunningWindowId> Minimized { get; } = new();
        internal List<RunningWindowId> Closed { get; } = new();
        internal List<RunningWindowId> Ended { get; } = new();
        internal bool ActionResult { get; set; } = true;

        public Task<WindowActivationResult> ActivateAsync(RunningWindow window, CancellationToken cancellationToken)
        {
            Activated.Add(window.Id);
            return Task.FromResult(WindowActivationResult.Success);
        }

        public Task<bool> MinimizeWindowAsync(RunningWindowId id, CancellationToken cancellationToken)
        {
            Minimized.Add(id);
            return Task.FromResult(ActionResult);
        }

        public Task<bool> CloseWindowAsync(RunningWindowId id, CancellationToken cancellationToken)
        {
            Closed.Add(id);
            return Task.FromResult(ActionResult);
        }

        public Task<bool> EndTaskAsync(RunningWindowId id, CancellationToken cancellationToken)
        {
            Ended.Add(id);
            return Task.FromResult(ActionResult);
        }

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

        internal Func<LaunchReference, PinMutationResult>? PinHandler { get; set; }
        public Task<PinMutationResult> PinAsync(LaunchReference source, CancellationToken cancellationToken) =>
            Task.FromResult(PinHandler?.Invoke(source) ?? new PinMutationResult(PinMutationStatus.Unchanged));

        public Task<PinMutationResult> UnpinAsync(PinId pinId, CancellationToken cancellationToken) =>
            Task.FromResult(new PinMutationResult(PinMutationStatus.Unchanged));

        public Task<PinMutationResult> MoveAsync(PinId pinId, PinId? beforePinId, CancellationToken cancellationToken) =>
            Task.FromResult(new PinMutationResult(PinMutationStatus.Unchanged));

        public Task<ApplicationWindowIdentityResult> ResolveWindowAsync(RunningWindowId runningWindowId, CancellationToken cancellationToken) =>
            Task.FromResult(new ApplicationWindowIdentityResult(ApplicationResolutionStatus.Missing, null, null));

        public Task RefreshAvailabilityAsync(PinId pinId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<PinMutationResult> ImportMissingPinsAsync(IReadOnlyList<LaunchReference> candidates, CancellationToken cancellationToken) =>
            Task.FromResult(new PinMutationResult(PinMutationStatus.Unchanged));

        public Task<PinMutationResult> ImportNativePinsAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new PinMutationResult(PinMutationStatus.Unchanged));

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
        public Task<IReadOnlyList<InstalledAppCandidate>> GetInstalledAppsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InstalledAppCandidate>>([]);
        internal int DisposeCalls { get; private set; }
        internal Exception? DisposeFailure { get; set; }
        internal TaskCompletionSource? DisposeStarted { get; set; }
        internal TaskCompletionSource? ReleaseDispose { get; set; }

        internal List<PinId> Opened { get; } = new();

        public Task<ApplicationLaunchResult> OpenAsync(PinId pinId, CancellationToken cancellationToken)
        {
            Opened.Add(pinId);
            return Task.FromResult(new ApplicationLaunchResult(ApplicationLaunchStatus.Accepted));
        }

        public Task<ApplicationLaunchResult> LaunchReferenceAsync(LaunchReference source, CancellationToken cancellationToken) =>
            Task.FromResult(new ApplicationLaunchResult(ApplicationLaunchStatus.Accepted));

        public Task<ApplicationSourceSelectionResult> SelectSourceAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ApplicationSourceSelectionResult(ApplicationSourceSelectionStatus.Canceled, null));

        public async ValueTask DisposeAsync()
        {
            DisposeCalls++;
            _disposeOrder.Add("applications");
            DisposeStarted?.TrySetResult();
            if (ReleaseDispose is not null) await ReleaseDispose.Task;
            if (DisposeFailure is not null) throw DisposeFailure;
        }
    }
}
