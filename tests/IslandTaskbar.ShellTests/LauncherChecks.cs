using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Persistence;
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
        CheckAppCategorizer(check);
        CheckHistoryPersistence(check);
        CheckCategoriesRecentsAndMostUsed(check);
        CheckInFlightSearchHistoryCapture(check);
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

        var offlinePinResult = vm.SearchResults.Single(r => r.Kind == LauncherSearchResultKind.PinnedApp && r.DisplayName == "Tools");
        vm.ActivateOrLaunchAsync(offlinePinResult).GetAwaiter().GetResult();
        check(launcher.OpenedPins.SequenceEqual(new[] { pinOfflineId }) && accepted == 3 && !vm.HasStatus,
            "clicking an offline Pinned result opens the pin through OpenAsync and raises collapse signal");
    }

    private static void CheckAppCategorizer(Action<bool, string> check)
    {
        check(LauncherAppCategorizer.Categorize(Candidate("Google Chrome")) == LauncherCategory.Browsers,
            "categorizer classifies Chrome as Browsers");
        check(LauncherAppCategorizer.Categorize(Candidate("Mozilla Firefox", @"C:\Start Menu\Programs\Firefox.lnk")) == LauncherCategory.Browsers,
            "categorizer classifies Firefox as Browsers");
        check(LauncherAppCategorizer.Categorize(Candidate("Comet")) == LauncherCategory.Browsers,
            "categorizer classifies Comet as Browsers");
        check(LauncherAppCategorizer.Categorize(Candidate("PowerToys", @"C:\Start Menu\Programs\PowerToys\PowerToys.lnk")) == LauncherCategory.Tools,
            "categorizer classifies PowerToys as Tools");
        check(LauncherAppCategorizer.Categorize(Candidate("7-Zip File Manager", @"C:\Start Menu\Programs\7-Zip\7zFM.lnk")) == LauncherCategory.Tools,
            "categorizer classifies 7-Zip as Tools");
        check(LauncherAppCategorizer.Categorize(Candidate("Spotify")) == LauncherCategory.Entertainment,
            "categorizer classifies Spotify as Entertainment");
        check(LauncherAppCategorizer.Categorize(Candidate("Arcade Launcher", @"C:\Start Menu\Programs\Games\Arcade.lnk")) == LauncherCategory.Entertainment,
            "categorizer uses Games subfolder to classify Entertainment apps");
        check(LauncherAppCategorizer.Categorize(Candidate("Microsoft Word")) == LauncherCategory.Productivity,
            "categorizer classifies Word as Productivity");
        check(LauncherAppCategorizer.Categorize(Candidate("Visual Studio Code")) == LauncherCategory.Productivity,
            "categorizer classifies Visual Studio Code as Productivity");
        check(LauncherAppCategorizer.Categorize(Candidate("Task Manager", @"C:\Start Menu\Programs\System Tools\Task Manager.lnk")) == LauncherCategory.System,
            "categorizer classifies Task Manager as System");
        check(LauncherAppCategorizer.Categorize(Candidate("Windows Terminal")) == LauncherCategory.System,
            "categorizer classifies Windows Terminal as System");
        check(LauncherAppCategorizer.Categorize(Candidate("Search Helper")) == LauncherCategory.Tools,
            "categorizer avoids substring false positives like 'arc' in 'Search' and falls back to Tools");
        check(LauncherAppCategorizer.Categorize(Candidate("Mystery App", @"C:\Start Menu\Programs\Misc\Mystery.lnk")) == LauncherCategory.Tools,
            "categorizer falls back cleanly to Tools for unknown apps");
    }

    private static void CheckHistoryPersistence(Action<bool, string> check)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "IslandTaskbar.LauncherHistoryTests." + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LauncherHistoryFileService(tempDir);
            LauncherHistorySnapshot missing = store.Load();
            check(missing.LaunchCounts.Count == 0 && missing.RecentLaunchKeys.Count == 0 && missing.RecentSearches.Count == 0,
                "missing launcher-history.json loads an empty snapshot without throwing");

            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i <= 210; i++)
                counts[$"lnk:App{i}.lnk"] = i;
            var recentLaunches = Enumerable.Range(1, 10).Select(i => $"lnk:Recent{i}.lnk").ToList();
            var recentSearches = Enumerable.Range(1, 10).Select(i => $"  query {i}  ").ToList();

            store.Save(new LauncherHistorySnapshot(counts, recentLaunches, recentSearches));
            LauncherHistorySnapshot loaded = store.Load();

            check(loaded.RecentSearches.Count == LauncherHistoryFileService.MaxRecentSearches
                  && loaded.RecentSearches[0] == "query 1"
                  && loaded.RecentSearches[^1] == "query 6",
                "launcher history caps and trims recent searches to 6 entries");
            check(loaded.RecentLaunchKeys.Count == LauncherHistoryFileService.MaxRecentLaunches
                  && loaded.RecentLaunchKeys[0] == "lnk:Recent1.lnk"
                  && loaded.RecentLaunchKeys[^1] == "lnk:Recent6.lnk",
                "launcher history caps recent opened apps to 6 entries");
            check(loaded.LaunchCounts.Count == LauncherHistoryFileService.MaxLaunchCounts
                  && loaded.LaunchCounts.ContainsKey("lnk:App210.lnk")
                  && !loaded.LaunchCounts.ContainsKey("lnk:App1.lnk"),
                "launcher history caps launch counts to 200 highest entries");

            string historyFile = Path.Combine(tempDir, "launcher-history.json");
            File.WriteAllText(historyFile, "{ not valid json");
            LauncherHistorySnapshot corrupt = store.Load();
            check(corrupt.LaunchCounts.Count == 0 && corrupt.RecentLaunchKeys.Count == 0 && corrupt.RecentSearches.Count == 0,
                "corrupt launcher-history.json falls back cleanly to an empty snapshot");

            File.WriteAllText(historyFile, "{\"schemaVersion\":99,\"launchCounts\":{\"lnk:a.lnk\":3}}");
            LauncherHistorySnapshot unsupported = store.Load();
            check(unsupported.LaunchCounts.Count == 0,
                "unsupported launcher-history schema version falls back cleanly to an empty snapshot");

            string fileAsDir = Path.Combine(tempDir, "not-a-directory");
            File.WriteAllText(fileAsDir, "blocker");
            var readOnlyStore = new LauncherHistoryFileService(fileAsDir);
            readOnlyStore.Save(new LauncherHistorySnapshot(counts, recentLaunches, recentSearches));
            check(readOnlyStore.Load().LaunchCounts.Count == 0,
                "unwritable launcher-history location fails gracefully without throwing");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void CheckCategoriesRecentsAndMostUsed(Action<bool, string> check)
    {
        var chrome = Candidate("Google Chrome", @"C:\Start Menu\Programs\Google Chrome.lnk");
        var spotify = Candidate("Spotify", @"C:\Start Menu\Programs\Spotify.lnk");
        var word = Candidate("Microsoft Word", @"C:\Start Menu\Programs\Microsoft Office\Microsoft Word.lnk");
        var terminal = Candidate("Windows Terminal", @"C:\Start Menu\Programs\System Tools\Windows Terminal.lnk");
        var sevenZip = Candidate("7-Zip", @"C:\Start Menu\Programs\7-Zip\7-Zip.lnk");
        var launcher = new FakeApplicationLauncherService();
        launcher.Apps.AddRange(new[] { chrome, spotify, word, terminal, sevenZip });

        var windowOther = new RunningWindow(new RunningWindowId(21, 300, 30, 1), "Scratch", "Notepad", @"C:\Windows\notepad.exe", false, false, null);
        var windowSystem = new FakeLauncherWindowSystem { Windows = new[] { windowOther } };
        using var windowManager = new WindowManagerService(windowSystem);
        windowManager.InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();

        var pinChromeId = new PinId(Guid.NewGuid());
        var pinExtraId = new PinId(Guid.NewGuid());
        var pinChrome = new PinnedApp(pinChromeId, "Google Chrome", chrome.LaunchReference, null, 0);
        var pinExtra = new PinnedApp(pinExtraId, "Extra Pin", new LaunchReference(LaunchReferenceKind.Executable, @"C:\Apps\Extra.exe"), null, 1);
        var pins = new FakeLauncherPinManager
        {
            Current = new PinManagerSnapshot(true, ImmutableArray.Create(pinChrome, pinExtra),
                ImmutableDictionary<PinId, PinnedAppRuntimeState>.Empty, PinsWriteAccess.Writable, "rev-2")
        };

        var store = new InMemoryLauncherHistoryStore();
        using var vm = new LauncherViewModel(launcher, new FakePowerActionService(), new DispatcherQueue(), windowManager, pins, store);
        vm.LoadAsync().GetAwaiter().GetResult();

        check(vm.AvailableCategories.Contains(LauncherCategory.All)
              && !vm.AvailableCategories.Contains(LauncherCategory.MostUsed)
              && vm.AvailableCategories.Contains(LauncherCategory.Browsers)
              && vm.AvailableCategories.Contains(LauncherCategory.Tools)
              && vm.AvailableCategories.Contains(LauncherCategory.Entertainment)
              && vm.AvailableCategories.Contains(LauncherCategory.Productivity)
              && vm.AvailableCategories.Contains(LauncherCategory.System),
            "AvailableCategories shows All plus non-empty categories and hides MostUsed before any launch");

        vm.SelectCategory(LauncherCategory.Browsers);
        check(vm.SelectedCategory == LauncherCategory.Browsers
              && vm.SelectedCategoryHeader == "Browsers"
              && vm.FilteredApps.Count == 1
              && vm.FilteredApps[0].DisplayName == "Google Chrome",
            "SelectCategory filters FilteredApps to matching category and updates section header");

        vm.SelectCategory(LauncherCategory.All);
        // Launch Chrome 3 times so it leads MostUsed, then launch 3 more distinct apps so Chrome ages out of top-3 RecentOpened.
        vm.LaunchAppAsync(chrome).GetAwaiter().GetResult();
        vm.LaunchAppAsync(chrome).GetAwaiter().GetResult();
        vm.LaunchAppAsync(chrome).GetAwaiter().GetResult();
        vm.SearchQuery = "  spot  ";
        vm.LaunchAppAsync(spotify).GetAwaiter().GetResult();
        vm.SearchQuery = "word";
        vm.LaunchAppAsync(word).GetAwaiter().GetResult();
        vm.SearchQuery = "term";
        vm.LaunchAppAsync(terminal).GetAwaiter().GetResult();
        vm.SearchQuery = "";

        check(vm.AvailableCategories.Contains(LauncherCategory.MostUsed),
            "AvailableCategories adds MostUsed after apps are launched");
        vm.SelectCategory(LauncherCategory.MostUsed);
        check(vm.FilteredApps.Select(a => a.DisplayName).SequenceEqual(
                new[] { "Google Chrome", "Windows Terminal", "Microsoft Word", "Spotify" }),
            "MostUsed category sorts by launch count descending then recency ascending");

        check(vm.HasRecentSearches
              && vm.RecentSearchChips.SequenceEqual(new[] { "term", "word", "spot" }),
            "launching from non-empty searches records trimmed recent searches most-recent-first");

        vm.SetMode(searchFirst: true);
        check(vm.ShowRecentSearches,
            "ShowRecentSearches is true in Search mode when query is empty and history exists");

        var searchRows = vm.SearchResults.ToList();
        check(searchRows[0].Kind == LauncherSearchResultKind.OpenWindow && searchRows[0].BadgeText == "Open window",
            "empty SearchResults keeps Open windows first");
        check(searchRows.Where(r => r.Kind == LauncherSearchResultKind.RecentOpened).Select(r => r.DisplayName)
                .SequenceEqual(new[] { "Windows Terminal", "Microsoft Word", "Spotify" })
              && searchRows.Where(r => r.Kind == LauncherSearchResultKind.RecentOpened).All(r => r.BadgeText == "Recent"),
            "empty SearchResults includes Recent opened apps with Recent badge");
        check(searchRows.Any(r => r.Kind == LauncherSearchResultKind.MostUsed
                                  && r.DisplayName == "Google Chrome"
                                  && r.BadgeText == "Most used"),
            "empty SearchResults includes Most used apps with Most used badge");
        check(searchRows.Count(r => r.DisplayName == "Google Chrome") == 1
              && searchRows.Any(r => r.Kind == LauncherSearchResultKind.PinnedApp
                                     && r.DisplayName == "Extra Pin"
                                     && r.BadgeText == "Pinned"),
            "empty SearchResults skips duplicate pinned apps already shown in Most used");

        vm.ApplyRecentSearch("  spot ");
        check(vm.SearchQuery == "spot" && !vm.ShowRecentSearches,
            "ApplyRecentSearch sets trimmed SearchQuery and hides recent-search chip row");

        for (int i = 1; i <= 7; i++)
        {
            vm.SearchQuery = $"search-{i}";
            vm.ActivateOrLaunchAsync(new LauncherSearchResultItemViewModel(windowOther)).GetAwaiter().GetResult();
        }
        check(vm.RecentSearchChips.Count == LauncherHistoryFileService.MaxRecentSearches
              && vm.RecentSearchChips[0] == "search-7"
              && !vm.RecentSearchChips.Contains("search-1"),
            "activating search results caps RecentSearchChips at 6 newest entries");
        check(store.LastSaved is { } saved
              && saved.LaunchCounts["lnk:" + chrome.LaunchReference.Value] == 3
              && saved.RecentSearches.Count == LauncherHistoryFileService.MaxRecentSearches,
            "LauncherViewModel persists updated launch counts and recent searches to ILauncherHistoryStore");
    }

    private static void CheckInFlightSearchHistoryCapture(Action<bool, string> check)
    {
        var launcher = new FakeApplicationLauncherService();
        var windowOther = new RunningWindow(new RunningWindowId(31, 400, 40, 1), "Scratch", "Notepad", @"C:\Windows\notepad.exe", false, false, null);
        var windowSystem = new FakeLauncherWindowSystem { Windows = new[] { windowOther } };
        var tcs = new TaskCompletionSource<WindowActivationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        windowSystem.ActivateOverride = _ => tcs.Task;
        using var windowManager = new WindowManagerService(windowSystem);
        windowManager.InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();

        var store = new InMemoryLauncherHistoryStore();
        using var vm = new LauncherViewModel(launcher, new FakePowerActionService(), new DispatcherQueue(), windowManager, historyStore: store);
        vm.SetMode(searchFirst: true);
        vm.SearchQuery = "  scratch  ";

        Task activating = vm.ActivateOrLaunchAsync(new LauncherSearchResultItemViewModel(windowOther));
        // Simulate window deactivation clearing SearchQuery while ActivateAsync is still awaiting.
        vm.SearchQuery = "";
        tcs.SetResult(WindowActivationResult.Success);
        activating.GetAwaiter().GetResult();

        check(vm.RecentSearchChips.SequenceEqual(new[] { "scratch" })
              && store.LastSaved is { } saved
              && saved.RecentSearches.SequenceEqual(new[] { "scratch" }),
            "clearing SearchQuery while ActivateAsync is in-flight still records the captured search query in RecentSearches");
    }

    private static InstalledAppCandidate Candidate(string name) =>
        Candidate(name, name + ".lnk");

    private static InstalledAppCandidate Candidate(string name, string shortcutPath) =>
        new(name, shortcutPath, new LaunchReference(LaunchReferenceKind.Shortcut, shortcutPath), null);
}

internal sealed class InMemoryLauncherHistoryStore : ILauncherHistoryStore
{
    internal LauncherHistorySnapshot Current { get; set; } = LauncherHistorySnapshot.Empty;
    internal LauncherHistorySnapshot? LastSaved { get; private set; }
    public LauncherHistorySnapshot Load() => Current;
    public void Save(LauncherHistorySnapshot snapshot)
    {
        Current = snapshot;
        LastSaved = snapshot;
    }
}

internal sealed class FakeLauncherWindowSystem : IWindowSystem
{
    public event EventHandler? WindowsChanged { add { } remove { } }
    internal IReadOnlyList<RunningWindow> Windows { get; set; } = Array.Empty<RunningWindow>();
    internal List<RunningWindowId> Activated { get; } = new();
    internal Func<RunningWindow, Task<WindowActivationResult>>? ActivateOverride { get; set; }
    public void Initialize() { }
    public Task<IReadOnlyList<RunningWindow>> EnumerateAsync(CancellationToken cancellationToken) => Task.FromResult(Windows);
    public Task<WindowActivationResult> ActivateAsync(RunningWindow window, CancellationToken cancellationToken)
    {
        Activated.Add(window.Id);
        return ActivateOverride is not null
            ? ActivateOverride(window)
            : Task.FromResult(WindowActivationResult.Success);
    }
    public Task<bool> MinimizeWindowAsync(RunningWindowId id, CancellationToken cancellationToken) => Task.FromResult(false);
    public Task<bool> CloseWindowAsync(RunningWindowId id, CancellationToken cancellationToken) => Task.FromResult(false);
    public Task<bool> EndTaskAsync(RunningWindowId id, CancellationToken cancellationToken) => Task.FromResult(false);
    public void Dispose() { }
}

internal sealed class FakeLauncherPinManager : IPinManagerService
{
    public event EventHandler? Changed;
    internal void Publish() => Changed?.Invoke(this, EventArgs.Empty);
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
    internal Task<ApplicationLaunchResult>? PendingLaunch { get; set; }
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
        return PendingLaunch ?? Task.FromResult(LaunchResult);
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
