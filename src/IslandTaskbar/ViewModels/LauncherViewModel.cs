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
        private readonly IApplicationLauncherService _applications;
        private readonly IPowerActionService _power;
        private readonly DispatcherQueue _dispatcher;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly List<InstalledAppCandidate> _catalog = new();
        private Task? _loading;
        private bool _loaded;
        private bool _busy;
        private bool _disposed;
        private string _searchQuery = "";
        private string _statusText = "";

        internal LauncherViewModel(IApplicationLauncherService applications, IPowerActionService power,
            DispatcherQueue dispatcher)
        {
            _applications = applications;
            _power = power;
            _dispatcher = dispatcher;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Raised after the native launch boundary accepted a request; the host collapses the island.</summary>
        internal event EventHandler? LaunchAccepted;

        public ObservableCollection<AppPickerItemViewModel> FilteredApps { get; } = new();
        public bool HasApps => FilteredApps.Count > 0;
        public bool IsLoading { get; private set; }
        public string StatusText => _statusText;
        public bool HasStatus => !string.IsNullOrEmpty(_statusText);

        public string SearchQuery
        {
            get => _searchQuery;
            set
            {
                string next = value ?? "";
                if (_searchQuery == next) return;
                _searchQuery = next;
                Notify(nameof(SearchQuery));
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
            catch (OperationCanceledException) when (_disposed || _lifetime.IsCancellationRequested) { }
            catch (Exception failure) when (failure is InvalidOperationException or ObjectDisposedException)
            {
                SetStatus("The launch request could not be completed. Retry the application.");
            }
            finally { _busy = false; }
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

        private void ApplyFilter()
        {
            if (_disposed) return;
            Post(() =>
            {
                var matches = TaskbarViewModel.FilterApps(_catalog, _searchQuery).ToList();
                FilteredApps.Clear();
                foreach (var candidate in matches) FilteredApps.Add(new AppPickerItemViewModel(candidate));
                Notify(nameof(HasApps));
                if (_loaded) SetStatus(_searchQuery.Length > 0 && matches.Count == 0 ? "No matching apps." : "");
            });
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
            try { _lifetime.Cancel(); }
            finally { _lifetime.Dispose(); }
        }
    }
}
