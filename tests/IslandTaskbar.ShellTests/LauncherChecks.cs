using System;
using System.Collections.Generic;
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

    private static InstalledAppCandidate Candidate(string name) =>
        new(name, name + ".lnk", new LaunchReference(LaunchReferenceKind.Shortcut, name + ".lnk"), null);
}

internal sealed class FakeApplicationLauncherService : IApplicationLauncherService
{
    internal List<InstalledAppCandidate> Apps { get; } = new();
    internal List<LaunchReference> Launched { get; } = new();
    internal int GetInstalledCalls { get; private set; }
    internal ApplicationLaunchResult LaunchResult { get; set; } = new(ApplicationLaunchStatus.Accepted);

    public Task<IReadOnlyList<InstalledAppCandidate>> GetInstalledAppsAsync(CancellationToken cancellationToken)
    {
        GetInstalledCalls++;
        return Task.FromResult<IReadOnlyList<InstalledAppCandidate>>(Apps.ToList());
    }

    public Task<ApplicationLaunchResult> OpenAsync(PinId pinId, CancellationToken cancellationToken) =>
        Task.FromResult(new ApplicationLaunchResult(ApplicationLaunchStatus.Accepted));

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
