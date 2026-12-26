using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Persistence;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    internal enum SearchKeyAction { None, Activate, Results, Apps }

    /// <summary>
    /// UI-context-owned Start &amp; Search launcher. Loads the installed-app catalogue lazily so a
    /// closed Launcher costs nothing, filters locally, and reuses the validated launch and power
    /// boundaries. No WinUI control types are referenced here.
    /// </summary>
    internal sealed class LauncherViewModel : INotifyPropertyChanged, IDisposable
    {
        private const int MaxEmptySearchRecentResults = 3;
        private const int MaxEmptySearchMostUsedResults = 3;
        private const int MaxEmptySearchPinnedResults = 8;
        private readonly IApplicationLauncherService _applications;
        private readonly IPowerActionService _power;
        private readonly WindowManagerService? _windows;
        private readonly IPinManagerService? _pins;
        private readonly ILauncherHistoryStore? _historyStore;
        private readonly DispatcherQueue _dispatcher;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly List<InstalledAppCandidate> _catalog = new();
        private readonly Dictionary<string, int> _launchCounts = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _recentLaunchKeys = new();
        private readonly List<string> _recentSearches = new();
        private Task? _loading;
        private bool _loaded;
        private bool _busy;
        private bool _disposed;
        private bool _isSearchFirst;
        private LauncherCategory _selectedCategory = LauncherCategory.All;
        private string _searchQuery = "";
        private string _statusText = "";

        internal LauncherViewModel(IApplicationLauncherService applications, IPowerActionService power,
            DispatcherQueue dispatcher, WindowManagerService? windows = null, IPinManagerService? pins = null,
            ILauncherHistoryStore? historyStore = null)
        {
            _applications = applications;
            _power = power;
            _dispatcher = dispatcher;
            _windows = windows;
            _pins = pins;
            _historyStore = historyStore;
            LoadInitialHistory();
            if (_windows is not null) _windows.Changed += OnExternalStateChanged;
            if (_pins is not null) _pins.Changed += OnExternalStateChanged;
            RebuildAvailableCategories();
            RebuildRecentSearchChips();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Raised after the native launch or window activation boundary accepted a request; the host collapses the island.</summary>
        internal event EventHandler? LaunchAccepted;
        internal event EventHandler? ResultsChanging;
        internal event EventHandler? ResultsChanged;

        public ObservableCollection<AppPickerItemViewModel> FilteredApps { get; } = new();
        public ObservableCollection<LauncherSearchResultItemViewModel> PinnedQuickApps { get; } = new();
        public ObservableCollection<LauncherSearchResultItemViewModel> SearchResults { get; } = new();
        internal ObservableCollection<LauncherCategory> AvailableCategories { get; } = new();
        public ObservableCollection<string> RecentSearchChips { get; } = new();
        internal LauncherCategory SelectedCategory => _selectedCategory;
        public string SelectedCategoryHeader => LauncherAppCategorizer.GetSectionHeader(_selectedCategory);
        public bool HasApps => FilteredApps.Count > 0;
        public bool ShowEmptyAppsMessage => !IsLoading && !HasApps;
        public bool HasPinnedQuickApps => PinnedQuickApps.Count > 0;
        public bool HasSearchResults => SearchResults.Count > 0;
        public bool HasRecentSearches => RecentSearchChips.Count > 0;
        public bool ShowRecentSearches => ShowSearchList && HasRecentSearches && string.IsNullOrWhiteSpace(_searchQuery);
        public bool IsSearchFirst => _isSearchFirst;
        public bool ShowStartGrid => !_isSearchFirst && string.IsNullOrWhiteSpace(_searchQuery);
        public bool ShowSearchList => _isSearchFirst || !string.IsNullOrWhiteSpace(_searchQuery);
        public bool IsLoading { get; private set; }
        public string StatusText => _statusText;
        public bool HasStatus => !string.IsNullOrEmpty(_statusText);

        internal SearchKeyAction SearchAction(bool enter, bool composing, bool modified, bool repeated)
        {
            if (_disposed || composing || modified || repeated) return SearchKeyAction.None;
            if (enter) return !_busy && ShowSearchList && HasSearchResults ? SearchKeyAction.Activate : SearchKeyAction.None;
            if (ShowSearchList && HasSearchResults) return SearchKeyAction.Results;
            return ShowStartGrid && HasApps ? SearchKeyAction.Apps : SearchKeyAction.None;
        }

        internal void SelectCategory(LauncherCategory category)
        {
            if (_disposed) return;
            LauncherCategory next = AvailableCategories.Contains(category) ? category : LauncherCategory.All;
            if (_selectedCategory == next) return;
            _selectedCategory = next;
            Notify(nameof(SelectedCategory));
            Notify(nameof(SelectedCategoryHeader));
            ApplyFilter();
        }

        public void ApplyRecentSearch(string query)
        {
            if (_disposed) return;
            SearchQuery = (query ?? "").Trim();
        }

        public void SetMode(bool searchFirst)
        {
            if (_disposed) return;
            _isSearchFirst = searchFirst;
            _searchQuery = "";
            Notify(nameof(IsSearchFirst));
            Notify(nameof(ShowStartGrid));
            Notify(nameof(ShowSearchList));
            Notify(nameof(ShowRecentSearches));
            Notify(nameof(SearchQuery));
            ApplyFilter();
        }

        public string SearchQuery
        {
            get => _searchQuery;
            set
            {
                string next = value ?? "";
                if (_searchQuery == next) return;
                _searchQuery = next;
                Notify(nameof(SearchQuery));
                Notify(nameof(ShowStartGrid));
                Notify(nameof(ShowSearchList));
                Notify(nameof(ShowRecentSearches));
                ApplyFilter();
            }
        }

        /// <summary>Loads the catalogue once per session; concurrent callers share the same task.</summary>
        public Task LoadAsync()
        {
            if (_disposed || _loaded) return Task.CompletedTask;
            return _loading ??= LoadCoreAsync();
        }

        /// <summary>Forces the next <see cref="LoadAsync"/> to re-read the catalogue.</summary>
        public async Task RefreshAsync()
        {
            if (_disposed) return;
            if (_loading is { } pending)
            {
                try { await pending.ConfigureAwait(true); }
                catch (Exception) { /* Surfaces through the next load. */ }
            }
            _loading = null;
            _loaded = false;
            _catalog.Clear();
            await LoadAsync().ConfigureAwait(true);
        }

        private async Task LoadCoreAsync()
        {
            IsLoading = true;
            Notify(nameof(IsLoading));
            Notify(nameof(ShowEmptyAppsMessage));
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                var apps = await _applications.GetInstalledAppsAsync(linked.Token).ConfigureAwait(true);
                if (_disposed) return;
                _catalog.Clear();
                _catalog.AddRange(apps);
                _loaded = true;
                ApplyFilter();
            }
            catch (OperationCanceledException) when (_disposed || _lifetime.IsCancellationRequested) { }
            catch (Exception failure) when (failure is InvalidOperationException or ObjectDisposedException)
            {
                SetStatus("The application list could not be loaded. Retry Refresh.");
            }
            finally
            {
                IsLoading = false;
                Notify(nameof(IsLoading));
                Notify(nameof(ShowEmptyAppsMessage));
            }
        }

        public async Task LaunchAppAsync(InstalledAppCandidate app)
        {
            if (_disposed || _busy || app is null) return;
            _busy = true;
            string? activeQuery = string.IsNullOrWhiteSpace(_searchQuery) ? null : _searchQuery.Trim();
            SetStatus("Opening " + app.DisplayName + "…");
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                var result = await _applications.LaunchReferenceAsync(app.LaunchReference, linked.Token).ConfigureAwait(true);
                if (_disposed) return;
                if (result.Status == ApplicationLaunchStatus.Accepted)
                    await RecordHistoryAsync(LaunchKeyOf(app.LaunchReference), activeQuery, linked.Token).ConfigureAwait(true);
                HandleLaunchResult(result);
            }
            catch (OperationCanceledException) when (_disposed || _lifetime.IsCancellationRequested) { }
            catch (Exception failure) when (failure is InvalidOperationException or ObjectDisposedException)
            {
                SetStatus("The launch request could not be completed. Retry the application.");
            }
            finally { _busy = false; }
        }

        public async Task ActivateOrLaunchAsync(LauncherSearchResultItemViewModel item)
        {
            if (_disposed || _busy || item is null) return;
            string? activeQuery = string.IsNullOrWhiteSpace(_searchQuery) ? null : _searchQuery.Trim();
            if (item.Window is { } window && _windows is not null)
            {
                _busy = true;
                try
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    var result = await _windows.ActivateAsync(window, linked.Token).ConfigureAwait(true);
                    if (_disposed) return;
                    if (result == WindowActivationResult.Success)
                    {
                        if (activeQuery is not null)
                            await RecordHistoryAsync(null, activeQuery, linked.Token).ConfigureAwait(true);
                        SetStatus("");
                        LaunchAccepted?.Invoke(this, EventArgs.Empty);
                    }
                    else
                    {
                        SetStatus(result == WindowActivationResult.Unavailable
                            ? "That window is no longer available."
                            : "Windows did not switch to that window.");
                    }
                }
                catch (OperationCanceledException) when (_disposed || _lifetime.IsCancellationRequested) { }
                catch (Exception failure) when (failure is InvalidOperationException or ObjectDisposedException)
                {
                    SetStatus("The window could not be activated.");
                }
                finally { _busy = false; }
                return;
            }
            if (item.PinId is { } pinId)
            {
                _busy = true;
                SetStatus("Opening " + item.DisplayName + "…");
                try
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    string? pinLaunchKey = FindPinLaunchKey(pinId);
                    var result = await _applications.OpenAsync(pinId, linked.Token).ConfigureAwait(true);
                    if (_disposed) return;
                    if (result.Status == ApplicationLaunchStatus.Accepted)
                        await RecordHistoryAsync(pinLaunchKey, activeQuery, linked.Token).ConfigureAwait(true);
                    HandleLaunchResult(result);
                }
                catch (OperationCanceledException) when (_disposed || _lifetime.IsCancellationRequested) { }
                catch (Exception failure) when (failure is InvalidOperationException or ObjectDisposedException)
                {
                    SetStatus("The launch request could not be completed. Retry the application.");
                }
                finally { _busy = false; }
                return;
            }
            if (item.Candidate is { } candidate)
                await LaunchAppAsync(candidate).ConfigureAwait(true);
        }

        private void HandleLaunchResult(ApplicationLaunchResult result)
        {
            if (result.Status == ApplicationLaunchStatus.Accepted)
            {
                SetStatus("");
                LaunchAccepted?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                SetStatus(result.Message ?? result.Status switch
                {
                    ApplicationLaunchStatus.Busy => "A launch request is already in progress.",
                    ApplicationLaunchStatus.OutcomeUnknown => "The launch outcome is unknown. Check the application before trying again.",
                    ApplicationLaunchStatus.Unavailable or ApplicationLaunchStatus.StaleTarget =>
                        "This application is unavailable. Check its target, then retry.",
                    _ => "Windows could not start this application."
                });
            }
        }

        public async Task ExecutePowerActionAsync(SystemPowerAction action)
        {
            if (_disposed || _busy) return;
            _busy = true;
            SetStatus(action switch
            {
                SystemPowerAction.Lock => "Locking…",
                SystemPowerAction.Sleep => "Suspending…",
                SystemPowerAction.Restart => "Restarting…",
                _ => "Shutting down…"
            });
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                bool accepted = await _power.ExecuteAsync(action, linked.Token).ConfigureAwait(true);
                if (_disposed) return;
                SetStatus(accepted
                    ? action switch
                    {
                        SystemPowerAction.Lock => "Lock requested.",
                        SystemPowerAction.Sleep => "Sleep requested.",
                        SystemPowerAction.Restart => "Restart requested.",
                        _ => "Shut down requested."
                    }
                    : "Windows did not allow " + Label(action) + ".");
            }
            catch (OperationCanceledException) when (_disposed || _lifetime.IsCancellationRequested) { }
            catch (Exception failure) when (failure is InvalidOperationException or ObjectDisposedException)
            {
                SetStatus("The power request could not be completed.");
            }
            finally { _busy = false; }
        }

        private static string Label(SystemPowerAction action) => action switch
        {
            SystemPowerAction.Lock => "lock",
            SystemPowerAction.Sleep => "sleep",
            SystemPowerAction.Restart => "restart",
            _ => "shut down"
        };

        private void OnExternalStateChanged(object? sender, EventArgs e)
        {
            if (_disposed) return;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (_disposed) return;
            Post(() =>
            {
                if (_disposed) return;
                RebuildAvailableCategories();
                string query = _searchQuery.Trim();
                var queryMatches = TaskbarViewModel.FilterApps(_catalog, _searchQuery).ToList();
                var categoryMatches = FilterByCategory(queryMatches, _selectedCategory);
                var liveWindows = _windows?.Current ?? Array.Empty<RunningWindow>();
                var pinSnapshot = _pins?.Current;
                var pinnedItems = new List<LauncherSearchResultItemViewModel>();
                var pinnedByKey = new Dictionary<string, LauncherSearchResultItemViewModel>(StringComparer.OrdinalIgnoreCase);
                if (pinSnapshot is not null)
                {
                    foreach (var pin in pinSnapshot.Pins.OrderBy(p => p.Order))
                    {
                        pinSnapshot.RuntimeStates.TryGetValue(pin.Id, out var runtime);
                        var icon = runtime?.Resolution?.Application?.Icon;
                        var runningWindow = MatchRunningWindow(runtime, liveWindows, pinSnapshot.WindowIdentities);
                        var pinItem = new LauncherSearchResultItemViewModel(pin, icon, runningWindow);
                        pinnedItems.Add(pinItem);
                        pinnedByKey.TryAdd(LaunchKeyOf(pin.LaunchReference), pinItem);
                    }
                }
                var results = new List<LauncherSearchResultItemViewModel>();
                if (query.Length == 0)
                {
                    foreach (var window in liveWindows)
                        results.Add(new LauncherSearchResultItemViewModel(window));

                    var catalogByKey = new Dictionary<string, InstalledAppCandidate>(StringComparer.OrdinalIgnoreCase);
                    foreach (var app in _catalog)
                        catalogByKey.TryAdd(LaunchKeyOf(app.LaunchReference), app);

                    var addedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int addedRecent = 0;
                    foreach (string key in _recentLaunchKeys)
                    {
                        if (addedRecent >= MaxEmptySearchRecentResults) break;
                        if (!addedKeys.Add(key)) continue;
                        var recentItem = ResolveHistoryItem(key, catalogByKey, pinnedByKey, LauncherSearchResultKind.RecentOpened);
                        if (recentItem is null)
                        {
                            addedKeys.Remove(key);
                            continue;
                        }
                        results.Add(recentItem);
                        addedRecent++;
                    }

                    var recencyOrder = BuildRecencyIndex();
                    int addedMostUsed = 0;
                    foreach (var entry in _launchCounts
                        .Where(pair => pair.Value > 0)
                        .OrderByDescending(pair => pair.Value)
                        .ThenBy(pair => recencyOrder.TryGetValue(pair.Key, out int idx) ? idx : int.MaxValue)
                        .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        if (addedMostUsed >= MaxEmptySearchMostUsedResults) break;
                        if (!addedKeys.Add(entry.Key)) continue;
                        var mostUsedItem = ResolveHistoryItem(entry.Key, catalogByKey, pinnedByKey, LauncherSearchResultKind.MostUsed);
                        if (mostUsedItem is null)
                        {
                            addedKeys.Remove(entry.Key);
                            continue;
                        }
                        results.Add(mostUsedItem);
                        addedMostUsed++;
                    }

                    int addedPins = 0;
                    if (pinSnapshot is not null)
                    {
                        foreach (var pin in pinSnapshot.Pins.OrderBy(p => p.Order))
                        {
                            string key = LaunchKeyOf(pin.LaunchReference);
                            if (addedKeys.Contains(key)) continue;
                            if (!pinnedByKey.TryGetValue(key, out var pinItem)) continue;
                            if (pinItem.Window is { } matched && liveWindows.Any(w => w.Id == matched.Id)) continue;
                            addedKeys.Add(key);
                            results.Add(pinItem);
                            if (++addedPins >= MaxEmptySearchPinnedResults) break;
                        }
                    }
                }
                else
                {
                    foreach (var window in liveWindows)
                    {
                        if (window.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || window.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase))
                        {
                            results.Add(new LauncherSearchResultItemViewModel(window));
                        }
                    }
                    foreach (var candidate in queryMatches)
                        results.Add(new LauncherSearchResultItemViewModel(candidate));
                }
                ResultsChanging?.Invoke(this, EventArgs.Empty);
                Reconcile(FilteredApps, categoryMatches.Select(app => new AppPickerItemViewModel(app)).ToList(),
                    item => LaunchKeyOf(item.Candidate.LaunchReference), (a, b) => a.Candidate == b.Candidate);
                Reconcile(PinnedQuickApps, pinnedItems, item => item.Key, (a, b) => a.Matches(b));
                Reconcile(SearchResults, results, item => item.Key, (a, b) => a.Matches(b));
                Notify(nameof(HasApps));
                Notify(nameof(ShowEmptyAppsMessage));
                Notify(nameof(HasPinnedQuickApps));
                Notify(nameof(HasSearchResults));
                ResultsChanged?.Invoke(this, EventArgs.Empty);

                if (_loaded)
                    SetStatus(query.Length > 0 && queryMatches.Count == 0 && SearchResults.Count == 0 ? "No matching apps." : "");
            });
        }

        // Keep existing containers and their lazy bitmaps for unchanged rows. Multiple shortcuts
        // can share a target, so match occurrences in order instead of requiring unique keys.
        private static void Reconcile<T>(ObservableCollection<T> current, List<T> desired,
            Func<T, string> key, Func<T, T, bool> matches) where T : class
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            var remaining = current.Select(key).ToHashSet(comparer);
            var wanted = desired.Select(key).ToHashSet(comparer);
            for (int i = current.Count - 1; i >= 0; i--)
                if (!wanted.Contains(key(current[i]))) current.RemoveAt(i);

            for (int i = 0; i < desired.Count; i++)
            {
                T item = desired[i];
                string id = key(item);
                int previous = i;
                if (!remaining.Contains(id)) previous = current.Count;
                else while (previous < current.Count && !comparer.Equals(id, key(current[previous]))) previous++;
                if (previous == current.Count) current.Insert(i, item);
                else
                {
                    if (previous != i) current.Move(previous, i);
                    if (!matches(current[i], item)) current[i] = item;
                }
            }
            while (current.Count > desired.Count) current.RemoveAt(current.Count - 1);
        }

        private void LoadInitialHistory()
        {
            if (_historyStore is null) return;
            LauncherHistorySnapshot snapshot = LauncherHistoryFileService.Normalize(_historyStore.Load());
            _launchCounts.Clear();
            foreach (var entry in snapshot.LaunchCounts)
                _launchCounts[entry.Key] = entry.Value;
            _recentLaunchKeys.Clear();
            _recentLaunchKeys.AddRange(snapshot.RecentLaunchKeys);
            _recentSearches.Clear();
            _recentSearches.AddRange(snapshot.RecentSearches);
        }

        private async Task RecordHistoryAsync(string? launchKey, string? searchQuery, CancellationToken cancellationToken)
        {
            bool changed = false;
            if (!string.IsNullOrWhiteSpace(launchKey))
            {
                string key = launchKey.Trim();
                _launchCounts.TryGetValue(key, out int count);
                _launchCounts[key] = count < int.MaxValue ? count + 1 : int.MaxValue;
                _recentLaunchKeys.RemoveAll(existing => string.Equals(existing, key, StringComparison.OrdinalIgnoreCase));
                _recentLaunchKeys.Insert(0, key);
                if (_recentLaunchKeys.Count > LauncherHistoryFileService.MaxRecentLaunches)
                    _recentLaunchKeys.RemoveRange(LauncherHistoryFileService.MaxRecentLaunches,
                        _recentLaunchKeys.Count - LauncherHistoryFileService.MaxRecentLaunches);
                changed = true;
            }

            string trimmedSearch = (searchQuery ?? "").Trim();
            if (trimmedSearch.Length > 0)
            {
                _recentSearches.RemoveAll(existing => string.Equals(existing, trimmedSearch, StringComparison.OrdinalIgnoreCase));
                _recentSearches.Insert(0, trimmedSearch);
                if (_recentSearches.Count > LauncherHistoryFileService.MaxRecentSearches)
                    _recentSearches.RemoveRange(LauncherHistoryFileService.MaxRecentSearches,
                        _recentSearches.Count - LauncherHistoryFileService.MaxRecentSearches);
                changed = true;
            }

            if (!changed) return;

            LauncherHistorySnapshot normalized = LauncherHistoryFileService.Normalize(new LauncherHistorySnapshot(
                new Dictionary<string, int>(_launchCounts, StringComparer.OrdinalIgnoreCase),
                _recentLaunchKeys.ToArray(),
                _recentSearches.ToArray()));

            _launchCounts.Clear();
            foreach (var entry in normalized.LaunchCounts)
                _launchCounts[entry.Key] = entry.Value;
            _recentLaunchKeys.Clear();
            _recentLaunchKeys.AddRange(normalized.RecentLaunchKeys);
            _recentSearches.Clear();
            _recentSearches.AddRange(normalized.RecentSearches);

            RebuildRecentSearchChips();
            ApplyFilter();

            if (_historyStore is not null)
            {
                ILauncherHistoryStore store = _historyStore;
                await Task.Run(() => store.Save(normalized), cancellationToken).ConfigureAwait(true);
            }
        }

        private void RebuildAvailableCategories()
        {
            var desired = new List<LauncherCategory> { LauncherCategory.All };
            bool hasMostUsed = _catalog.Any(app =>
                _launchCounts.TryGetValue(LaunchKeyOf(app.LaunchReference), out int count) && count > 0);
            if (hasMostUsed)
                desired.Add(LauncherCategory.MostUsed);

            var presentCategories = new HashSet<LauncherCategory>();
            foreach (var app in _catalog)
                presentCategories.Add(LauncherAppCategorizer.Categorize(app));

            foreach (var category in LauncherAppCategorizer.SpecificCategories)
            {
                if (presentCategories.Contains(category))
                    desired.Add(category);
            }

            if (!AvailableCategories.SequenceEqual(desired))
            {
                AvailableCategories.Clear();
                foreach (var category in desired)
                    AvailableCategories.Add(category);
            }

            if (!AvailableCategories.Contains(_selectedCategory))
            {
                _selectedCategory = LauncherCategory.All;
                Notify(nameof(SelectedCategory));
                Notify(nameof(SelectedCategoryHeader));
            }
        }

        private void RebuildRecentSearchChips()
        {
            Post(() =>
            {
                if (_disposed) return;
                if (!RecentSearchChips.SequenceEqual(_recentSearches, StringComparer.Ordinal))
                {
                    RecentSearchChips.Clear();
                    foreach (string term in _recentSearches)
                        RecentSearchChips.Add(term);
                }
                Notify(nameof(HasRecentSearches));
                Notify(nameof(ShowRecentSearches));
            });
        }

        private List<InstalledAppCandidate> FilterByCategory(List<InstalledAppCandidate> source, LauncherCategory category)
        {
            if (category == LauncherCategory.All) return source;
            if (category == LauncherCategory.MostUsed)
            {
                var recencyOrder = BuildRecencyIndex();
                return source
                    .Select(app => (App: app, Key: LaunchKeyOf(app.LaunchReference)))
                    .Where(item => _launchCounts.TryGetValue(item.Key, out int count) && count > 0)
                    .OrderByDescending(item => _launchCounts[item.Key])
                    .ThenBy(item => recencyOrder.TryGetValue(item.Key, out int idx) ? idx : int.MaxValue)
                    .ThenBy(item => item.App.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .Select(item => item.App)
                    .ToList();
            }
            return source
                .Where(app => LauncherAppCategorizer.Categorize(app) == category)
                .ToList();
        }

        private Dictionary<string, int> BuildRecencyIndex()
        {
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _recentLaunchKeys.Count; i++)
                index[_recentLaunchKeys[i]] = i;
            return index;
        }

        private string? FindPinLaunchKey(PinId pinId)
        {
            if (_pins?.Current is not { } snapshot) return null;
            foreach (var pin in snapshot.Pins)
            {
                if (pin.Id == pinId)
                    return LaunchKeyOf(pin.LaunchReference);
            }
            return null;
        }

        private LauncherSearchResultItemViewModel? ResolveHistoryItem(
            string launchKey,
            Dictionary<string, InstalledAppCandidate> catalogByKey,
            Dictionary<string, LauncherSearchResultItemViewModel> pinnedByKey,
            LauncherSearchResultKind kind)
        {
            if (catalogByKey.TryGetValue(launchKey, out var app))
                return new LauncherSearchResultItemViewModel(app, kind);
            if (pinnedByKey.TryGetValue(launchKey, out var pinItem) && _pins?.Current is { } snapshot)
            {
                foreach (var pin in snapshot.Pins)
                {
                    if (pin.Id == pinItem.PinId)
                    {
                        snapshot.RuntimeStates.TryGetValue(pin.Id, out var runtime);
                        return new LauncherSearchResultItemViewModel(pin, runtime?.Resolution?.Application?.Icon, pinItem.Window, kind);
                    }
                }
            }
            return null;
        }

        internal static string LaunchKeyOf(LaunchReference reference) => reference.Kind switch
        {
            LaunchReferenceKind.Executable => "exe:" + reference.Value,
            LaunchReferenceKind.Shortcut => "lnk:" + reference.Value,
            _ => "packaged:" + reference.Value
        };

        private static RunningWindow? MatchRunningWindow(
            PinnedAppRuntimeState? runtime,
            IReadOnlyList<RunningWindow> liveWindows,
            System.Collections.Immutable.ImmutableDictionary<RunningWindowId, ApplicationIdentity>? windowIdentities)
        {
            if (runtime?.Resolution?.Application?.Identity is not { } identity) return null;
            RunningWindow? primary = null;
            foreach (var window in liveWindows)
            {
                bool matches = false;
                if (windowIdentities is not null && windowIdentities.TryGetValue(window.Id, out var windowIdentity))
                    matches = windowIdentity == identity;
                else if (identity.Kind == ApplicationIdentityKind.ExecutablePath && !string.IsNullOrWhiteSpace(window.ExecutablePath))
                    matches = string.Equals(window.ExecutablePath, identity.Value, StringComparison.OrdinalIgnoreCase);
                if (!matches) continue;
                if (primary is null
                    || (window.IsActive && !primary.IsActive)
                    || (!primary.IsActive && primary.IsMinimized && !window.IsMinimized))
                    primary = window;
            }
            return primary;
        }

        private void SetStatus(string text)
        {
            if (_statusText == text) return;
            _statusText = text;
            Notify(nameof(StatusText));
            Notify(nameof(HasStatus));
        }

        private void Post(Action action)
        {
            if (_dispatcher.HasThreadAccess) action();
            else _dispatcher.TryEnqueue(() => action());
        }

        private void Notify(string property)
        {
            if (_dispatcher.HasThreadAccess)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
            else
                _dispatcher.TryEnqueue(() =>
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property)));        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_windows is not null) _windows.Changed -= OnExternalStateChanged;
            if (_pins is not null) _pins.Changed -= OnExternalStateChanged;
            try { _lifetime.Cancel(); }
            finally { _lifetime.Dispose(); }
        }
    }
}
