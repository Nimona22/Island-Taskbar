using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;
using Microsoft.UI.Dispatching;

internal static partial class TaskbarViewModelChecks
{
    internal static async Task RunAppPickerChecksAsync(Action<bool, string> check)
    {
        foreach (string name in new[] { "IslandTaskbar", "UNINSTALL Editor", "Remove Editor", "Setup", "Help", "Documentation", "Read Me" })
            check(!Win32InstalledAppsCatalog.IsAppName(name), $"Picker excludes {name}");
        check(Win32InstalledAppsCatalog.IsAppName("HelpDesk") && Win32InstalledAppsCatalog.IsAppName("Editor Setup Studio"),
            "Picker avoids filtering unrelated application names");

        var catalog = new Win32InstalledAppsCatalog((source, _) =>
        {
            string target = Path.GetFileNameWithoutExtension(source.Value) == "Alias" ? "ZULU" : Path.GetFileNameWithoutExtension(source.Value);
            return Task.FromResult<(LaunchReference, string, ApplicationIcon?)?>((new(LaunchReferenceKind.Executable, target), "", null));
        });
        var apps = await catalog.ResolvePathsAsync(["Zulu.lnk", "alpha.lnk", "ALPHA.lnk", "Alias.lnk", "Setup.lnk"], CancellationToken.None);
        check(apps.Select(app => app.DisplayName).SequenceEqual(["alpha", "Zulu"]), "Picker sorts and deduplicates names and targets");
        check(TaskbarViewModel.FilterApps(apps, " LPha ").Single() == apps[0] && !TaskbarViewModel.FilterApps(apps, "missing").Any(),
            "Picker search uses case-insensitive substrings and supports no matches");

        var order = new List<string>();
        LaunchReference? pinned = null;
        var pins = new FakePinManagerService(order) { PinHandler = source =>
        {
            pinned = source;
            return new(PinMutationStatus.Saved);
        } };
        await using var vm = new TaskbarViewModel(new WindowManagerService(new FakeWindowSystem(order)), pins,
            new FakeApplicationLauncherService(order), new DispatcherQueue());
        await vm.PinSourceAsync(apps[0].LaunchReference, CancellationToken.None);
        check(pinned == new LaunchReference(LaunchReferenceKind.Shortcut, "alpha.lnk") && vm.StatusText == "Application added to Pinned.",
            "Picker pins the original shortcut, not the resolved target");
        pins.PinHandler = _ => new(PinMutationStatus.SaveFailed);
        await vm.PinSourceAsync(apps[1].LaunchReference, CancellationToken.None);
        check(vm.StatusText.Contains("could not be saved", StringComparison.Ordinal), "Picker reports persistence errors");
    }
}
