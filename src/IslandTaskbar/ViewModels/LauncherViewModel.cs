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
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    /// <summary>
    /// UI-context-owned Start &amp; Search launcher. Loads the installed-app catalogue lazily so a
    /// closed Launcher costs nothing, filters locally, and reuses the validated launch and power
    /// boundaries. No WinUI control types are referenced here.
    /// </summary>
    internal sealed class LauncherViewModel : INotifyPropertyChanged, IDisposable
    {
        private const int MaxEmptySearchPinnedResults = 8;
        private readonly IApplicationLauncherService _applications;
        private readonly IPowerActionService _power;
        private readonly WindowManagerService? _windows;
        private readonly IPinManagerService? _pins;
        private readonly DispatcherQueue _dispatcher;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly List<InstalledAppCandidate> _catalog = new();
        private Task? _loading;
        private bool _loaded;
        private bool _busy;
        private bool _disposed;
        private bool _isSearchFirst;
        private string _searchQuery = "";
        private string _statusText = "";

        internal LauncherViewModel(IApplicationLauncherService applications, IPowerActionService power,
            DispatcherQueue dispatcher, WindowManagerService? windows = null, IPinManagerService? pins = null)
        {
            _applications = applications;
            _power = power;
            _dispatcher = dispatcher;
            _windows = windows;
            _pins = pins;
            if (_windows is not null) _windows.Changed += OnExternalStateChanged;
            if (_pins is not null) _pins.Changed += OnExternalStateChanged;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Raised after the native launch or window activation boundary accepted a request; the host collapses the island.</summary>
        internal event EventHandler? LaunchAccepted;

        public ObservableCollection<AppPickerItemViewModel> FilteredApps { get; } = new();
        public ObservableCollection<LauncherSearchResultItemViewModel> PinnedQuickApps { get; } = new();
        public ObservableCollection<LauncherSearchResultItemViewModel> SearchResults { get; } = new();
        public bool HasApps => FilteredApps.Count > 0;
        public bool ShowEmptyAppsMessage => !IsLoading && !HasApps;
        public bool HasPinnedQuickApps => PinnedQuickApps.Count > 0;
        public bool HasSearchResults => SearchResults.Count > 0;
        public bool IsSearchFirst => _isSearchFirst;
        public bool ShowStartGrid => !_isSearchFirst && string.IsNullOrWhiteSpace(_searchQuery);
        public bool ShowSearchList => _isSearchFirst || !string.IsNullOrWhiteSpace(_searchQuery);
        public bool IsLoading { get; private set; }
        public string StatusText => _statusText;
        public bool HasStatus => !string.IsNullOrEmpty(_statusText);

        public void SetMode(bool searchFirst)
        {
            if (_disposed) return;
            _isSearchFirst = searchFirst;
            _searchQuery = "";
            Notify(nameof(IsSearchFirst));
            Notify(nameof(ShowStartGrid));
            Notify(nameof(ShowSearchList));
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
            SetStatus("Opening " + app.DisplayName + "…");
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                var result = await _applications.LaunchReferenceAsync(app.LaunchReference, linked.Token).ConfigureAwait(true);
                if (_disposed) return;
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
                    var result = await _applications.OpenAsync(pinId, linked.Token).ConfigureAwait(true);
                    if (_disposed) return;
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
                string query = _searchQuery.Trim();
                var matches = TaskbarViewModel.FilterApps(_catalog, _searchQuery).ToList();
                FilteredApps.Clear();
                foreach (var candidate in matches) FilteredApps.Add(new AppPickerItemViewModel(candidate));
                Notify(nameof(HasApps));
                Notify(nameof(ShowEmptyAppsMessage));

                var liveWindows = _windows?.Current ?? Array.Empty<RunningWindow>();
                var pinSnapshot = _pins?.Current;
                var pinnedItems = new List<LauncherSearchResultItemViewModel>();
                if (pinSnapshot is not null)
                {
                    foreach (var pin in pinSnapshot.Pins.OrderBy(p => p.Order))
                    {
                        pinSnapshot.RuntimeStates.TryGetValue(pin.Id, out var runtime);
                        var icon = runtime?.Resolution?.Application?.Icon;
                        var runningWindow = MatchRunningWindow(runtime, liveWindows, pinSnapshot.WindowIdentities);
                        pinnedItems.Add(new LauncherSearchResultItemViewModel(pin, icon, runningWindow));
                    }
                }
                PinnedQuickApps.Clear();
                foreach (var item in pinnedItems) PinnedQuickApps.Add(item);
                Notify(nameof(HasPinnedQuickApps));

                SearchResults.Clear();
                if (query.Length == 0)
                {
                    foreach (var window in liveWindows)
                        SearchResults.Add(new LauncherSearchResultItemViewModel(window));
                    int addedPins = 0;
                    foreach (var pinItem in pinnedItems)
                    {
                        if (pinItem.Window is { } matched && liveWindows.Any(w => w.Id == matched.Id)) continue;
                        SearchResults.Add(pinItem);
                        if (++addedPins >= MaxEmptySearchPinnedResults) break;
                    }
                }
                else
                {
                    foreach (var window in liveWindows)
                    {
                        if (window.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || window.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase))
                        {
                            SearchResults.Add(new LauncherSearchResultItemViewModel(window));
                        }
                    }
                    foreach (var candidate in matches)
                        SearchResults.Add(new LauncherSearchResultItemViewModel(candidate));
                }
                Notify(nameof(HasSearchResults));

                if (_loaded)
                    SetStatus(query.Length > 0 && matches.Count == 0 && SearchResults.Count == 0 ? "No matching apps." : "");
            });
        }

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
