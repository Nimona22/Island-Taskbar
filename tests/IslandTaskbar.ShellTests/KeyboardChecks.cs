using System.Globalization;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;
using Microsoft.UI.Dispatching;

internal static class KeyboardChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var apps = new FakeApplicationLauncherService();
        var reference = new LaunchReference(LaunchReferenceKind.Shortcut, "Test.lnk");
        apps.Apps.Add(new("Test", reference.Value, reference, null));
        var pins = new FakeLauncherPinManager();
        using var vm = new LauncherViewModel(apps, new FakePowerActionService(), new DispatcherQueue(), pins: pins);
        await vm.LoadAsync();
        vm.SearchQuery = "Test";
        var result = vm.SearchResults.Single();
        var tile = vm.FilteredApps.Single();
        int changes = 0;
        vm.SearchResults.CollectionChanged += (_, _) => changes++;
        apps.Apps[0] = apps.Apps[0] with { };
        await vm.RefreshAsync();
        check(ReferenceEquals(result, vm.SearchResults.Single()) && ReferenceEquals(tile, vm.FilteredApps.Single()) && changes == 0,
            "IT-009 equivalent snapshots preserve result, tile and realized container identity");

        var pin = new PinnedApp(new PinId(Guid.NewGuid()), "Test", reference, null, 0);
        pins.Current = pins.Current with { Pins = [pin] };
        pins.Publish();
        check(vm.PinnedQuickApps.Count == 1 && changes == 0, "IT-009 pin updates leave matching app results intact");
        pins.Current = pins.Current with { Pins = [] };
        pins.Publish();
        check(vm.PinnedQuickApps.Count == 0 && changes == 0, "IT-009 unpin preserves focused result");
        var pending = new TaskCompletionSource<ApplicationLaunchResult>();
        apps.PendingLaunch = pending.Task;
        async Task Enter(bool composing = false, bool modified = false, bool repeat = false)
        {
            if (vm.SearchAction(true, composing, modified, repeat) == SearchKeyAction.Activate)
                await vm.ActivateOrLaunchAsync(vm.SearchResults[0]);
        }
        await Enter(composing: true);
        await Enter(modified: true);
        check(apps.Launched.Count == 0 && vm.SearchAction(false, true, false, false) == SearchKeyAction.None,
            "IT-008 composition confirmation, candidate Down and modified Enter remain native");
        var launch = Enter();
        await Enter();
        check(apps.Launched.Count == 1, "IT-008 concurrent Enter cannot launch twice");
        pending.SetResult(new(ApplicationLaunchStatus.Unavailable));
        await launch;
        await Enter(repeat: true);
        check(apps.Launched.Count == 1, "IT-008 held Enter stays suppressed after completion");
        await Enter();
        check(apps.Launched.Count == 2, "IT-008 separate press after composition or retry is eligible");
        check(vm.SearchAction(false, false, false, false) == SearchKeyAction.Results, "IT-008 Down targets search results");
        vm.SearchQuery = "empty";
        await Enter();
        check(apps.Launched.Count == 2 && vm.SearchAction(false, false, false, false) == SearchKeyAction.None,
            "IT-008 empty search accepts neither command");
        vm.SearchQuery = "";
        check(vm.SearchAction(false, false, false, false) == SearchKeyAction.Apps, "IT-008 Start Down targets tiles");

        for (int columns = 1; columns <= 5; columns++)
        {
            int count = columns * 2 + 1;
            int Move(int from, GridKey key) => GridNavigation.Target(from, count, columns, key, false);
            check(Move(0, GridKey.Down) == columns && Move(columns, GridKey.Up) == 0,
                $"IT-003 rendered stride {columns} in both directions");
            check(Move(columns - 1, GridKey.Right) == columns - 1 && Move(columns, GridKey.Left) == columns,
                $"IT-003 no horizontal wrap at {columns} columns");
            check(Move(columns - 1, GridKey.Up) == columns - 1 && Move(count - 1, GridKey.Down) == count - 1,
                $"IT-003 first and last row boundaries at {columns} columns");
            check(Move(count - 2, GridKey.Down) == count - 1, $"IT-003 nearest column on short final row at {columns}");
        }
        check(GridNavigation.Target(0, 0, 4, GridKey.Down, false) == -1 &&
            GridNavigation.Target(0, 1, 4, GridKey.Right, false) == 0, "IT-003 empty and singleton grids");
        check(GridNavigation.Target(2, 12, 4, GridKey.Left, true) == 3, "IT-003 RTL physical left");
        check(GridNavigation.Target(0, 12, 5, GridKey.Down, false) == 5 &&
            GridNavigation.Target(0, 12, 4, GridKey.Down, false) == 4, "IT-003 Wide reflows from five to four");
        check(GridNavigation.Target(0, 10, 3, GridKey.Down, false, i => i != 3) == 6,
            "IT-003 skip unavailable rows on the same axis");
    }
}
