using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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

        int factoryCalls = 0;
        bool loaded = false;
        object? cached = null;
        var sampleIcon = new ApplicationIcon(1, 1, ImmutableArray.Create<byte>(1, 2, 3, 255));
        object? firstBitmap = AppIconCache.GetOrCreate(sampleIcon, _ => { factoryCalls++; return new object(); }, ref loaded, ref cached);
        object? secondBitmap = AppIconCache.GetOrCreate(sampleIcon, _ => { factoryCalls++; return new object(); }, ref loaded, ref cached);
        check(firstBitmap is not null && ReferenceEquals(firstBitmap, secondBitmap) && factoryCalls == 1,
            "AppPicker icon cache returns the same instance on repeated reads without reallocating");

        bool nullLoaded = false;
        object? nullCached = null;
        int nullCalls = 0;
        check(AppIconCache.GetOrCreate(null, _ => { nullCalls++; return new object(); }, ref nullLoaded, ref nullCached) is null
            && AppIconCache.GetOrCreate(null, _ => { nullCalls++; return new object(); }, ref nullLoaded, ref nullCached) is null
            && nullCalls == 0,
            "AppPicker icon cache handles null icons without invoking factory");

        string tracePath = Path.Combine(Path.GetTempPath(), "IslandTaskbar.TraceTests", Guid.NewGuid().ToString("N"), "lifecycle.log");
        try
        {
            for (int index = 0; index < 800; index++)
                LifecycleTrace.Write("OwnershipLost", $"AreHiddenFalse:{index:D4}", tracePath);
            var traceInfo = new FileInfo(tracePath);
            string traceText = await File.ReadAllTextAsync(tracePath);
            check(traceInfo.Exists && traceInfo.Length <= LifecycleTrace.MaxBytes && traceText.Contains("OwnershipLost | AreHiddenFalse:0799", StringComparison.Ordinal),
                "LifecycleTrace caps file size at 32 KB while retaining the newest entries");
        }
        finally
        {
            string? traceDir = Path.GetDirectoryName(tracePath);
            if (!string.IsNullOrEmpty(traceDir) && Directory.Exists(traceDir))
                try { Directory.Delete(traceDir, recursive: true); } catch (IOException) { }
        }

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
