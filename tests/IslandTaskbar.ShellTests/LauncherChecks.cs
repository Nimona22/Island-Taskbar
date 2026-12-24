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

// Minimal WinUI-free shims so the shared AppPickerItemViewModel can compile in this console suite.
// The launcher checks never read Icon; they only need the type to exist.
namespace Microsoft.UI.Xaml.Media.Imaging
{
    public sealed class TestPixelBuffer { }

    public sealed class WriteableBitmap
    {
        public WriteableBitmap(int pixelWidth, int pixelHeight)
        {
            PixelWidth = pixelWidth;
            PixelHeight = pixelHeight;
        }

        public int PixelWidth { get; }
        public int PixelHeight { get; }
        public TestPixelBuffer PixelBuffer { get; } = new();
        public void Invalidate() { }
    }
}

namespace System.Runtime.InteropServices.WindowsRuntime
{
    using Microsoft.UI.Xaml.Media.Imaging;

    internal static class TestBufferStreamExtensions
    {
        public static System.IO.Stream AsStream(this TestPixelBuffer buffer) => System.IO.Stream.Null;
    }
}

internal static class LauncherChecks
{
    internal static void Run(Action<bool, string> check)
    {
        CheckIslandMode(check);
        CheckLazyLoadAndFiltering(check);
        CheckLaunchAndPower(check);
        CheckStartAndSpotlightSearchModes(check);
    }

    private static void CheckIslandMode(Action<bool, string> check)
    {
        var island = new IslandViewModel();
        island.OpenTaskbar();
        island.OpenLauncher();
        check(island.Mode == IslandMode.Launcher, "OpenLauncher switches IslandViewModel to Launcher Mode");

        island.UpdateMedia("session-1", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Launcher, "media updates never override an open Launcher");

        island.Collapse();
        check(island.Mode == IslandMode.Idle, "Collapse closes the Launcher back to Idle");

        island.UpdateMedia("session-1", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Idle,
            "the session seen while Launcher was open does not pop Music Mode after closing");

        island.OpenLauncher();
        island.UpdateMedia("session-2", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Launcher, "a new media session also cannot replace the Launcher");
    }

    private static void CheckLazyLoadAndFiltering(Action<bool, string> check)
    {
        var launcher = new FakeApplicationLauncherService();
        launcher.Apps.AddRange(new[]
        {
            Candidate("Alpha"), Candidate("Beta"), Candidate("Gamma")
        });
        using var vm = new LauncherViewModel(launcher, new FakePowerActionService(), new DispatcherQueue());

        check(launcher.GetInstalledCalls == 0 && vm.FilteredApps.Count == 0,
            "LauncherViewModel costs nothing until LoadAsync is called");

        vm.LoadAsync().GetAwaiter().GetResult();
        check(launcher.GetInstalledCalls == 1 && vm.FilteredApps.Count == 3 && vm.HasApps,
            "LoadAsync populates the filtered application collection");

        vm.LoadAsync().GetAwaiter().GetResult();
        check(launcher.GetInstalledCalls == 1, "a second LoadAsync reuses the session catalogue");

        vm.SearchQuery = "BET";
        check(vm.FilteredApps.Count == 1 && vm.FilteredApps[0].DisplayName == "Beta",
            "SearchQuery filters live and case-insensitively");

        vm.SearchQuery = "zzz";
        check(vm.FilteredApps.Count == 0 && !vm.HasApps && vm.HasStatus && vm.StatusText == "No matching apps.",
            "an empty search result is reported honestly");

        vm.SearchQuery = "";
        check(vm.FilteredApps.Count == 3 && !vm.HasStatus, "clearing the query restores every app and clears status");

        vm.RefreshAsync().GetAwaiter().GetResult();
        check(launcher.GetInstalledCalls == 2, "RefreshAsync re-reads the catalogue on demand");
    }

    private static void CheckLaunchAndPower(Action<bool, string> check)
    {
        var launcher = new FakeApplicationLauncherService();
        launcher.Apps.AddRange(new[] { Candidate("Alpha"), Candidate("Beta") });
        var power = new FakePowerActionService();
        using var vm = new LauncherViewModel(launcher, power, new DispatcherQueue());
        vm.LoadAsync().GetAwaiter().GetResult();

        int accepted = 0;
        vm.LaunchAccepted += (_, _) => accepted++;

        vm.LaunchAppAsync(launcher.Apps[0]).GetAwaiter().GetResult();
        check(launcher.Launched.Count == 1 && launcher.Launched[0] == launcher.Apps[0].LaunchReference,
            "LaunchAppAsync dispatches the app's launch reference through the launcher service");
        check(accepted == 1 && !vm.HasStatus,
            "an accepted launch raises the collapse signal without an error status");

        launcher.LaunchResult = new ApplicationLaunchResult(ApplicationLaunchStatus.Unavailable, "This target is gone.");
        vm.LaunchAppAsync(launcher.Apps[1]).GetAwaiter().GetResult();
        check(accepted == 1 && vm.StatusText == "This target is gone.",
            "a rejected launch keeps the Launcher open with an actionable status");

        power.Result = true;
        vm.ExecutePowerActionAsync(SystemPowerAction.Lock).GetAwaiter().GetResult();
        check(power.Actions.SequenceEqual(new[] { SystemPowerAction.Lock }) && vm.StatusText == "Lock requested.",
            "ExecutePowerActionAsync forwards the action and reports the request");

        power.Result = false;
        vm.ExecutePowerActionAsync(SystemPowerAction.Sleep).GetAwaiter().GetResult();
        check(power.Actions.Last() == SystemPowerAction.Sleep && vm.StatusText.Contains("did not allow"),
            "a rejected power action is reported without claiming success");

        vm.Dispose();
        int launches = launcher.Launched.Count;
        int actions = power.Actions.Count;
        vm.LaunchAppAsync(launcher.Apps[0]).GetAwaiter().GetResult();
        vm.ExecutePowerActionAsync(SystemPowerAction.Restart).GetAwaiter().GetResult();
        check(launcher.Launched.Count == launches && power.Actions.Count == actions,
            "a disposed LauncherViewModel stops dispatching launches and power actions");
    }

    private static void CheckStartAndSpotlightSearchModes(Action<bool, string> check)
    {
        var launcher = new FakeApplicationLauncherService();
        launcher.Apps.AddRange(new[] { Candidate("Alpha"), Candidate("Beta"), Candidate("Notes") });
        var windowAlpha = new RunningWindow(new RunningWindowId(11, 100, 10, 1), "Alpha - Draft", "Alpha", @"C:\Apps\Alpha.exe", false, true, null);
        var windowOther = new RunningWindow(new RunningWindowId(12, 200, 20, 2), "Browser Tab", "Chrome", @"C:\Apps\Chrome.exe", false, false, null);
        var windowSystem = new FakeLauncherWindowSystem { Windows = new[] { windowAlpha, windowOther } };
        using var windowManager = new WindowManagerService(windowSystem);
        windowManager.InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();

        var pinAlphaId = new PinId(Guid.NewGuid());
        var pinOfflineId = new PinId(Guid.NewGuid());
        var pinAlpha = new PinnedApp(pinAlphaId, "Alpha", new LaunchReference(LaunchReferenceKind.Executable, @"C:\Apps\Alpha.exe"), null, 0);
        var pinOffline = new PinnedApp(pinOfflineId, "Tools", new LaunchReference(LaunchReferenceKind.Executable, @"C:\Apps\Tools.exe"), null, 1);
        var runtimes = ImmutableDictionary<PinId, PinnedAppRuntimeState>.Empty
            .Add(pinAlphaId, new PinnedAppRuntimeState(new ApplicationResolutionResult(ApplicationResolutionStatus.Available,
                new ApplicationDetails(pinAlpha.LaunchReference, "Alpha", new ApplicationIdentity(ApplicationIdentityKind.ExecutablePath, @"C:\Apps\Alpha.exe"), null)),
                ApplicationPresence.Unknown))
            .Add(pinOfflineId, new PinnedAppRuntimeState(new ApplicationResolutionResult(ApplicationResolutionStatus.Available,
                new ApplicationDetails(pinOffline.LaunchReference, "Tools", new ApplicationIdentity(ApplicationIdentityKind.ExecutablePath, @"C:\Apps\Tools.exe"), null)),
                ApplicationPresence.Unknown));
        var pins = new FakeLauncherPinManager
        {
            Current = new PinManagerSnapshot(true, ImmutableArray.Create(pinAlpha, pinOffline), runtimes, PinsWriteAccess.Writable, "rev-1")
        };

        using var vm = new LauncherViewModel(launcher, new FakePowerActionService(), new DispatcherQueue(), windowManager, pins);
        vm.LoadAsync().GetAwaiter().GetResult();

        int accepted = 0;
        vm.LaunchAccepted += (_, _) => accepted++;

        vm.SetMode(searchFirst: false);
        check(!vm.IsSearchFirst && vm.ShowStartGrid && !vm.ShowSearchList,
            "Start mode displays the compact Start grid and hides the Spotlight search list");
        check(vm.PinnedQuickApps.Count == 2 && vm.HasPinnedQuickApps,
            "Start mode populates PinnedQuickApps from pin manager snapshot");

        vm.SearchQuery = "alp";
        check(!vm.ShowStartGrid && vm.ShowSearchList,
            "typing a query in Start mode switches cleanly to the Spotlight search list");
        check(vm.SearchResults.Any(r => r.Kind == LauncherSearchResultKind.OpenWindow && r.BadgeText == "Open window" && r.DisplayName == "Alpha - Draft")
              && vm.SearchResults.Any(r => r.Kind == LauncherSearchResultKind.InstalledApp && r.BadgeText == "App" && r.DisplayName == "Alpha"),
            "Spotlight SearchResults includes matching Open window and Installed App entries with badges");

        vm.SearchQuery = "";
        check(vm.ShowStartGrid && !vm.ShowSearchList,
            "clearing the query in Start mode returns to the compact Start grid");

        vm.SetMode(searchFirst: true);
        check(vm.IsSearchFirst && !vm.ShowStartGrid && vm.ShowSearchList,
            "Search mode opens Spotlight search list even before typing");
        check(vm.SearchResults.Count == 3
              && vm.SearchResults[0].Kind == LauncherSearchResultKind.OpenWindow
              && vm.SearchResults[1].Kind == LauncherSearchResultKind.OpenWindow
              && vm.SearchResults[2].Kind == LauncherSearchResultKind.PinnedApp
              && vm.SearchResults[2].DisplayName == "Tools",
            "empty Spotlight query shows Open windows plus non-duplicate pinned apps immediately");

        var openWindowResult = vm.SearchResults[0];
        vm.ActivateOrLaunchAsync(openWindowResult).GetAwaiter().GetResult();
        check(windowSystem.Activated.SequenceEqual(new[] { windowAlpha.Id }) && accepted == 1 && !vm.HasStatus,
            "clicking an Open window result activates the window and raises collapse signal");

        var appResult = new LauncherSearchResultItemViewModel(launcher.Apps[1]);
        vm.ActivateOrLaunchAsync(appResult).GetAwaiter().GetResult();
        check(launcher.Launched.SequenceEqual(new[] { launcher.Apps[1].LaunchReference }) && accepted == 2 && !vm.HasStatus,
            "clicking an Installed App result dispatches LaunchReferenceAsync and raises collapse signal");

        var offlinePinResult = vm.SearchResults[2];
        vm.ActivateOrLaunchAsync(offlinePinResult).GetAwaiter().GetResult();
        check(launcher.OpenedPins.SequenceEqual(new[] { pinOfflineId }) && accepted == 3 && !vm.HasStatus,
            "clicking an offline Pinned result opens the pin through OpenAsync and raises collapse signal");
    }

    private static InstalledAppCandidate Candidate(string name) =>
        new(name, name + ".lnk", new LaunchReference(LaunchReferenceKind.Shortcut, name + ".lnk"), null);
}

internal sealed class FakeLauncherWindowSystem : IWindowSystem
{
    public event EventHandler? WindowsChanged { add { } remove { } }
    internal IReadOnlyList<RunningWindow> Windows { get; set; } = Array.Empty<RunningWindow>();
    internal List<RunningWindowId> Activated { get; } = new();
    public void Initialize() { }
    public Task<IReadOnlyList<RunningWindow>> EnumerateAsync(CancellationToken cancellationToken) => Task.FromResult(Windows);
    public Task<WindowActivationResult> ActivateAsync(RunningWindow window, CancellationToken cancellationToken)
    {
        Activated.Add(window.Id);
        return Task.FromResult(WindowActivationResult.Success);
    }
    public Task<bool> MinimizeWindowAsync(RunningWindowId id, CancellationToken cancellationToken) => Task.FromResult(false);
    public Task<bool> CloseWindowAsync(RunningWindowId id, CancellationToken cancellationToken) => Task.FromResult(false);
    public Task<bool> EndTaskAsync(RunningWindowId id, CancellationToken cancellationToken) => Task.FromResult(false);
    public void Dispose() { }
}

internal sealed class FakeLauncherPinManager : IPinManagerService
{
    public event EventHandler? Changed { add { } remove { } }
    public PinManagerSnapshot Current { get; set; } = new(false, ImmutableArray<PinnedApp>.Empty,
        ImmutableDictionary<PinId, PinnedAppRuntimeState>.Empty, PinsWriteAccess.ReadOnly, null);
    public Task<PinsLoadResult> InitializeAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<PinMutationResult> PinAsync(LaunchReference source, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<PinMutationResult> UnpinAsync(PinId pinId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<PinMutationResult> MoveAsync(PinId pinId, PinId? beforePinId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<ApplicationWindowIdentityResult> ResolveWindowAsync(RunningWindowId runningWindowId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task RefreshAvailabilityAsync(PinId pinId, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task<PinMutationResult> ImportMissingPinsAsync(IReadOnlyList<LaunchReference> candidates, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<PinMutationResult> ImportNativePinsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeApplicationLauncherService : IApplicationLauncherService
{
    internal List<InstalledAppCandidate> Apps { get; } = new();
    internal List<LaunchReference> Launched { get; } = new();
    internal List<PinId> OpenedPins { get; } = new();
    internal int GetInstalledCalls { get; private set; }
    internal ApplicationLaunchResult LaunchResult { get; set; } = new(ApplicationLaunchStatus.Accepted);

    public Task<IReadOnlyList<InstalledAppCandidate>> GetInstalledAppsAsync(CancellationToken cancellationToken)
    {
        GetInstalledCalls++;
        return Task.FromResult<IReadOnlyList<InstalledAppCandidate>>(Apps.ToList());
    }

    public Task<ApplicationLaunchResult> OpenAsync(PinId pinId, CancellationToken cancellationToken)
    {
        OpenedPins.Add(pinId);
        return Task.FromResult(LaunchResult);
    }

    public Task<ApplicationLaunchResult> LaunchReferenceAsync(LaunchReference source, CancellationToken cancellationToken)
    {
        Launched.Add(source);
        return Task.FromResult(LaunchResult);
    }

    public Task<ApplicationSourceSelectionResult> SelectSourceAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ApplicationSourceSelectionResult(ApplicationSourceSelectionStatus.Canceled, null));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakePowerActionService : IPowerActionService
{
    internal List<SystemPowerAction> Actions { get; } = new();
    internal bool Result { get; set; } = true;

    public Task<bool> ExecuteAsync(SystemPowerAction action, CancellationToken cancellationToken)
    {
        Actions.Add(action);
        return Task.FromResult(Result);
    }
}
