using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    internal sealed class TaskbarViewModel : INotifyPropertyChanged, IDisposable, IAsyncDisposable
    {
        internal static readonly TimeSpan StatusAutoClearDelay = TimeSpan.FromMilliseconds(3500);
        private readonly WindowManagerService _windows;
        private readonly IPinManagerService _pins;
        private readonly IApplicationLauncherService _applications;
        private readonly DispatcherQueue _dispatcher;
        private readonly TimeSpan _statusClearDelay;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly object _disposalGate = new();
        private bool _busy;
        private bool _pickerActive;
        private bool _disposed;
        private string? _commandStatus;
        private CancellationTokenSource? _statusClearCts;
        private TaskCompletionSource? _commandDrained;
        private Task? _initialization;
        private Task? _disposal;
        private int _launches;
        private TaskCompletionSource? _launchesDrained;

        internal TaskbarViewModel(WindowManagerService windows, IPinManagerService pins,
            IApplicationLauncherService applications, DispatcherQueue dispatcher, TimeSpan? statusClearDelay = null)
        {
            _windows = windows;
            _pins = pins;
            _applications = applications;
            _dispatcher = dispatcher;
            _statusClearDelay = statusClearDelay ?? StatusAutoClearDelay;
            _windows.Changed += OnWindowsChanged;
            _pins.Changed += OnPinsChanged;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public ObservableCollection<RunningWindowItemViewModel> Windows { get; } = new();
        public ObservableCollection<PinnedAppItemViewModel> Pins { get; } = new();
        public string StatusText => _busy ? "Working…" : _launches > 0 ? "Opening application…" : _commandStatus ?? _pins.Current.Message ?? _windows.UnavailableReason ??
            (Windows.Count == 0 ? "No open windows" : "");
        public Visibility StatusVisibility => string.IsNullOrEmpty(StatusText) ? Visibility.Collapsed : Visibility.Visible;
        public bool PickerActive => _pickerActive;

        // Deterministic seam for lifecycle-race tests; invoked after initialization publication
        // and before the initialization services are entered.
        internal Action? BeforeInitializationStart { get; set; }

        public Task InitializeAsync(CancellationToken cancellationToken)
        {
            TaskCompletionSource completion;
            Task initialization;
            Action? hook;
            lock (_disposalGate)
            {
                if (_disposed) return Task.FromException(new ObjectDisposedException(nameof(TaskbarViewModel)));
                if (_initialization is not null) return _initialization;
                completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                initialization = completion.Task;
                _initialization = initialization;
                hook = BeforeInitializationStart;
            }
            try
            {
                hook?.Invoke();
            }
            catch (Exception failure)
            {
                completion.TrySetException(failure);
                return initialization;
            }
            _ = InitializeCoreAsync(cancellationToken, completion);
            return initialization;
        }

        private async Task InitializeCoreAsync(CancellationToken cancellationToken, TaskCompletionSource completion)
        {
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
                // Close the publication-to-start window: if disposal won after publication or the
                // caller already canceled, complete as canceled without invoking any service.
                lock (_disposalGate)
                {
                    if (_disposed || linked.Token.IsCancellationRequested)
                    {
                        completion.TrySetCanceled();
                        return;
                    }
                }
                var failures = new List<Exception>();
                bool expectedCancellation = false;
                void RecordFailure(Exception failure) => AddFailure(failures, failure);
                void RecordCallbackFailure(Exception failure) => RecordAllFailures(failures, failure);

                Task windowsInit = _windows.InitializeAsync(linked.Token);
                Task? pinsInit = null;
                try { pinsInit = _pins.InitializeAsync(linked.Token); }
                catch (Exception failure)
                {
                    RecordFailure(failure);
                    try { linked.Cancel(); }
                    catch (AggregateException cancellationFailures)
                    {
                        foreach (Exception inner in cancellationFailures.InnerExceptions) RecordCallbackFailure(inner);
                    }
                    catch (Exception cancellationFailure) { RecordCallbackFailure(cancellationFailure); }
                }

                Task combined = pinsInit is null ? windowsInit : Task.WhenAll(windowsInit, pinsInit);
                try { await combined.ConfigureAwait(true); }
                catch (Exception) { /* Observed individually below. */ }

                expectedCancellation |= CollectTaskFailures(windowsInit, failures, linked.Token);
                if (pinsInit is not null) expectedCancellation |= CollectTaskFailures(pinsInit, failures, linked.Token);

                if (failures.Count > 0)
                {
                    if (failures.Count == 1) completion.TrySetException(failures[0]);
                    else completion.TrySetException(new AggregateException(failures));
                    return;
                }
                if (expectedCancellation || windowsInit.IsCanceled || (pinsInit?.IsCanceled ?? false))
                {
                    completion.TrySetCanceled();
                    return;
                }
                bool disposed;
                lock (_disposalGate) disposed = _disposed;
                if (!disposed) { ReconcileAll(); }
                completion.TrySetResult();
            }
            catch (Exception failure)
            {
                completion.TrySetException(failure);
            }
        }

        private static void AddFailure(List<Exception> failures, Exception failure)
        {
            // Any exception surfaced through a faulted task or a synchronous throw is a real
            // failure, including OperationCanceledException. Expected cancellation is recognized
            // only through Task.IsCanceled plus the requested cancellation state.
            if (failure is AggregateException aggregate)
            {
                foreach (Exception inner in aggregate.Flatten().InnerExceptions)
                    AddFailure(failures, inner);
                return;
            }
            failures.Add(failure);
        }

        private static void RecordAllFailures(List<Exception> failures, Exception failure)
        {
            if (failure is AggregateException aggregate)
            {
                foreach (Exception inner in aggregate.Flatten().InnerExceptions) failures.Add(inner);
                return;
            }
            failures.Add(failure);
        }

        private static bool CollectTaskFailures(Task task, List<Exception> failures, CancellationToken requestedToken)
        {
            bool expectedCancellation = false;
            if (task.IsFaulted && task.Exception is not null)
            {
                foreach (Exception failure in task.Exception.InnerExceptions)
                    AddFailure(failures, failure);
            }
            else if (task.IsCanceled)
            {
                if (requestedToken.IsCancellationRequested)
                {
                    // The task reached Canceled state because the requested cancellation
                    // (possibly via a service-owned derived linked token) took effect.
                    expectedCancellation = true;
                }
                else
                {
                    OperationCanceledException? canceled = CaptureTaskCancellation(task);
                    failures.Add(canceled ?? new TaskCanceledException("Initialization was canceled without a requested cancellation."));
                }
            }
            return expectedCancellation;
        }

        private static OperationCanceledException? CaptureTaskCancellation(Task task)
        {
            try
            {
                task.GetAwaiter().GetResult();
                return null;
            }
            catch (OperationCanceledException canceled) { return canceled; }
        }

        private void OnWindowsChanged(object? sender, EventArgs e) => _dispatcher.TryEnqueue(() =>
        {
            if (!_disposed) ReconcileAll();
        });

        private void OnPinsChanged(object? sender, EventArgs e) => _dispatcher.TryEnqueue(() =>
        {
            if (!_disposed) ReconcileAll();
        });

        private void ReconcileAll()
        {
            var latestWindows = _windows.Current;
            var snapshot = _pins.Current;

            var pinIds = snapshot.Pins.Select(pin => pin.Id).ToHashSet();
            for (int index = Pins.Count - 1; index >= 0; index--)
                if (!pinIds.Contains(Pins[index].Id)) Pins.RemoveAt(index);

            for (int index = 0; index < snapshot.Pins.Length; index++)
            {
                var pin = snapshot.Pins[index];
                snapshot.RuntimeStates.TryGetValue(pin.Id, out var runtime);
                var existing = Pins.FirstOrDefault(item => item.Id == pin.Id);
                if (existing is null) Pins.Insert(index, new PinnedAppItemViewModel(pin, runtime));
                else
                {
                    int previous = Pins.IndexOf(existing);
                    if (previous != index) Pins.Move(previous, index);
                    existing.Update(pin, runtime);
                }
            }

            var live = latestWindows.Select(window => window.Id).ToHashSet();
            for (int index = Windows.Count - 1; index >= 0; index--)
                if (!live.Contains(Windows[index].Id)) Windows.RemoveAt(index);
            for (int index = 0; index < latestWindows.Count; index++)
            {
                var window = latestWindows[index];
                var existing = Windows.FirstOrDefault(item => item.Id == window.Id);
                if (existing is null) Windows.Insert(index, new RunningWindowItemViewModel(window));
                else
                {
                    int previous = Windows.IndexOf(existing);
                    if (previous != index) Windows.Move(previous, index);
                    existing.Update(window);
                }
            }
            NotifyState();
        }

        public Task<bool> ActivateAsync(RunningWindowItemViewModel entry, CancellationToken cancellationToken) =>
            ActivateWindowAsync(entry.Window, cancellationToken);

        public Task<bool> ActivateWindowByIdAsync(RunningWindowId id, CancellationToken cancellationToken)
        {
            var window = _windows.Current.FirstOrDefault(candidate => candidate.Id == id);
            return window is null ? Task.FromResult(false) : ActivateWindowAsync(window, cancellationToken);
        }

        internal async Task<IReadOnlyList<RunningWindow>> GetLiveWindowsAsync(bool forceRefresh, CancellationToken cancellationToken)
        {
            if (_disposed) return Array.Empty<RunningWindow>();
            await InitializeAsync(cancellationToken);
            if (forceRefresh || _windows.Current.Count == 0)
            {
                await _windows.RefreshNowAsync(cancellationToken);
                if (!_disposed) ReconcileAll();
            }
            return _windows.Current;
        }

        private static readonly HashSet<string> GenericWebTokens = new(StringComparer.OrdinalIgnoreCase)
        {
            "www", "m", "app", "web", "open", "play",
            "com", "org", "net", "io", "co", "tv", "me", "uk", "de", "fr", "jp", "in", "edu", "gov"
        };

        private static readonly string[] BrowserProcessStems =
        {
            "msedge", "chrome", "brave", "vivaldi", "opera", "firefox", "comet"
        };

        /// <summary>Matches the best running window for the active media source (track title, PWA site tokens, then SourceAppId stem).</summary>
        internal static RunningWindow? FindPlayingSourceWindow(
            IReadOnlyList<RunningWindow> windows,
            string? trackTitle,
            string? sourceAppId)
        {
            if (windows is null || windows.Count == 0) return null;

            string? cleanTitle = string.IsNullOrWhiteSpace(trackTitle) ? null : trackTitle.Trim();
            if (cleanTitle is not null
                && !string.Equals(cleanTitle, "No active media", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(cleanTitle, "Waiting for media", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(cleanTitle, "Now playing", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var window in windows)
                {
                    if (!string.IsNullOrWhiteSpace(window.Title)
                        && window.Title.Contains(cleanTitle, StringComparison.OrdinalIgnoreCase))
                    {
                        return window;
                    }
                }
            }

            var siteTokens = ExtractPwaSiteTokens(sourceAppId);
            if (siteTokens.Count > 0)
            {
                RunningWindow? bestSiteMatch = null;
                int bestScore = 0;
                foreach (var window in windows)
                {
                    if (string.IsNullOrWhiteSpace(window.Title)) continue;
                    int score = 0;
                    foreach (string token in siteTokens)
                    {
                        if (window.Title.Contains(token, StringComparison.OrdinalIgnoreCase))
                            score++;
                    }
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestSiteMatch = window;
                    }
                }
                if (bestSiteMatch is not null) return bestSiteMatch;
            }

            string? stem = ExtractSourceAppStem(sourceAppId);
            if (stem is not null)
            {
                foreach (var window in windows)
                {
                    if (MatchesWindowProcess(window, stem)) return window;
                }
            }

            if (siteTokens.Count > 0 || IsWebPwaAppId(sourceAppId))
            {
                foreach (string browser in BrowserProcessStems)
                {
                    foreach (var window in windows)
                    {
                        if (MatchesWindowProcess(window, browser)) return window;
                    }
                }
            }

            return null;
        }

        private static bool MatchesWindowProcess(RunningWindow window, string stem)
        {
            if (MatchesStem(window.ProcessName, stem)) return true;
            if (!string.IsNullOrWhiteSpace(window.ExecutablePath))
            {
                string exeStem = System.IO.Path.GetFileNameWithoutExtension(window.ExecutablePath);
                if (MatchesStem(exeStem, stem)) return true;
            }
            return false;
        }

        private static bool IsWebPwaAppId(string? sourceAppId)
        {
            if (string.IsNullOrWhiteSpace(sourceAppId)) return false;
            return sourceAppId.Contains("_pd8mbgmqs65xy", StringComparison.OrdinalIgnoreCase)
                || sourceAppId.Contains("._crx_", StringComparison.OrdinalIgnoreCase);
        }

        private static IReadOnlyList<string> ExtractPwaSiteTokens(string? sourceAppId)
        {
            if (string.IsNullOrWhiteSpace(sourceAppId)) return Array.Empty<string>();
            string value = sourceAppId.Trim();
            int bangIndex = value.IndexOf('!');
            if (bangIndex >= 0) value = value[..bangIndex];
            int underscoreIndex = value.LastIndexOf('_');
            if (underscoreIndex > 0) value = value[..underscoreIndex];

            if (!value.Contains('.')) return Array.Empty<string>();

            // Strip trailing Chromium/Edge PWA hex hash suffix (e.g. "www.youtube.com-54E21B02").
            int dashIndex = value.LastIndexOf('-');
            if (dashIndex > 0 && dashIndex + 1 < value.Length)
            {
                string suffix = value[(dashIndex + 1)..];
                if (suffix.Length >= 6 && suffix.All(Uri.IsHexDigit))
                    value = value[..dashIndex];
            }

            var tokens = new List<string>();
            foreach (string part in value.Split(new[] { '.', '-' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = part.Trim();
                if (trimmed.Length >= 3 && !GenericWebTokens.Contains(trimmed))
                    tokens.Add(trimmed);
            }
            return tokens;
        }

        private static bool MatchesStem(string? candidate, string stem)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            return candidate.Contains(stem, StringComparison.OrdinalIgnoreCase)
                || (candidate.Length >= 3 && stem.Contains(candidate, StringComparison.OrdinalIgnoreCase));
        }

        private static string? ExtractSourceAppStem(string? sourceAppId)
        {
            if (string.IsNullOrWhiteSpace(sourceAppId)) return null;
            string value = sourceAppId.Trim();
            if (value.Contains("308046B0AF4A39CB", StringComparison.OrdinalIgnoreCase)) return "chrome";

            int bangIndex = value.IndexOf('!');
            if (bangIndex >= 0)
            {
                string entry = value[(bangIndex + 1)..].Trim();
                if (!string.IsNullOrEmpty(entry) && !string.Equals(entry, "App", StringComparison.OrdinalIgnoreCase))
                    return MapKnownSourceStem(entry);
                value = value[..bangIndex];
                int underscoreIndex = value.LastIndexOf('_');
                if (underscoreIndex > 0) value = value[..underscoreIndex];
                int dotIndex = value.LastIndexOf('.');
                if (dotIndex >= 0 && dotIndex + 1 < value.Length) value = value[(dotIndex + 1)..];
            }
            if (value.Contains('\\') || value.Contains('/'))
                value = System.IO.Path.GetFileNameWithoutExtension(value);
            else if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                value = value[..^4];

            string trimmed = value.Trim();
            return string.IsNullOrWhiteSpace(trimmed) ? null : MapKnownSourceStem(trimmed);
        }

        private static string MapKnownSourceStem(string stem)
        {
            if (stem.Contains("308046B0AF4A39CB", StringComparison.OrdinalIgnoreCase)
                || stem.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return "chrome";
            if (stem.Contains("MSEdge", StringComparison.OrdinalIgnoreCase)) return "msedge";
            if (stem.Contains("Brave", StringComparison.OrdinalIgnoreCase)) return "brave";
            if (stem.Contains("Opera", StringComparison.OrdinalIgnoreCase)) return "opera";
            if (stem.Contains("Vivaldi", StringComparison.OrdinalIgnoreCase)) return "vivaldi";
            if (stem.Contains("Firefox", StringComparison.OrdinalIgnoreCase)) return "firefox";
            if (stem.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return "spotify";
            if (stem.Contains("VLC", StringComparison.OrdinalIgnoreCase)) return "vlc";
            return stem;
        }

        private async Task<bool> ActivateWindowAsync(RunningWindow window, CancellationToken cancellationToken)
        {
            if (_disposed || _busy) return false;
            BeginCommand();
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
                var result = await _windows.ActivateAsync(window, linked.Token);
                if (_disposed) return false;
                _commandStatus = result switch
                {
                    WindowActivationResult.Unavailable => "That window is no longer available.",
                    WindowActivationResult.Denied => "Windows did not allow switching. Select the window again.",
                    WindowActivationResult.Failed => "The window could not be restored.",
                    _ => null
                };
                return result == WindowActivationResult.Success;
            }
            catch (OperationCanceledException) when (_disposed || cancellationToken.IsCancellationRequested) { return false; }
            finally { EndCommand(); }
        }

        public async Task<bool> MinimizeWindowAsync(RunningWindowId id, CancellationToken cancellationToken)
        {
            if (_disposed || _busy) return false;
            BeginCommand();
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
                bool accepted = await _windows.MinimizeWindowAsync(id, linked.Token);
                if (_disposed) return false;
                _commandStatus = accepted ? null : "That window could not be minimized.";
                return accepted;
            }
            catch (OperationCanceledException) when (_disposed || cancellationToken.IsCancellationRequested) { return false; }
            finally { EndCommand(); }
        }

        public async Task<bool> CloseWindowAsync(RunningWindowId id, CancellationToken cancellationToken)
        {
            if (_disposed || _busy) return false;
            BeginCommand();
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
                bool accepted = await _windows.CloseWindowAsync(id, linked.Token);
                if (_disposed) return false;
                _commandStatus = accepted ? null : "That window could not be closed.";
                return accepted;
            }
            catch (OperationCanceledException) when (_disposed || cancellationToken.IsCancellationRequested) { return false; }
            finally { EndCommand(); }
        }

        public async Task<bool> EndTaskAsync(RunningWindowId id, CancellationToken cancellationToken)
        {
            if (_disposed || _busy) return false;
            BeginCommand();
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
                bool terminated = await _windows.EndTaskAsync(id, linked.Token);
                if (_disposed) return false;
                _commandStatus = terminated ? null : "That task could not be ended.";
                return terminated;
            }
            catch (OperationCanceledException) when (_disposed || cancellationToken.IsCancellationRequested) { return false; }
            finally { EndCommand(); }
        }

        public async Task<bool> LaunchAsync(PinnedAppItemViewModel pin)
        {
            if (_disposed) return false;
            if (_launches++ == 0) _launchesDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            NotifyState();
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                var result = await _applications.OpenAsync(pin.Id, linked.Token);
                _commandStatus = result.Status == ApplicationLaunchStatus.Accepted ? "Windows accepted the launch request." :
                result.Message ?? result.Status switch
                {
                    ApplicationLaunchStatus.Busy => "A launch request is already in progress.",
                    ApplicationLaunchStatus.OutcomeUnknown => "The launch outcome is unknown. Check the application before trying again.",
                    ApplicationLaunchStatus.Unavailable or ApplicationLaunchStatus.StaleTarget => "This application is unavailable. Check its target, then retry availability.",
                    _ => "Windows could not start this application. You can retry the pinned entry."
                };
                return false;
            }
            catch (OperationCanceledException) when (_disposed) { return false; }
            finally
            {
                if (--_launches == 0) _launchesDrained?.TrySetResult();
                if (!_disposed)
                {
                    NotifyState();
                    ScheduleStatusClear();
                }
            }
        }

        internal Task<IReadOnlyList<InstalledAppCandidate>> GetInstalledAppsAsync(CancellationToken cancellationToken) =>
            _applications.GetInstalledAppsAsync(cancellationToken);

        internal static IEnumerable<InstalledAppCandidate> FilterApps(IEnumerable<InstalledAppCandidate> apps, string search)
        {
            string query = search.Trim();
            return apps.Where(app => app.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        internal Task PinSourceAsync(LaunchReference source, CancellationToken cancellationToken) => RunCommandAsync(async token =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellationToken);
            _commandStatus = MutationMessage(await _pins.PinAsync(source, linked.Token), "Application added to Pinned.");
        });

        public Task AddApplicationAsync() => RunCommandAsync(async token =>
        {
            _pickerActive = true; NotifyProperty(nameof(PickerActive));
            try
            {
                var selection = await _applications.SelectSourceAsync(token);
                if (selection.Status == ApplicationSourceSelectionStatus.Canceled) return;
                if (selection.Status != ApplicationSourceSelectionStatus.Selected || selection.Source is not { } source)
                { _commandStatus = selection.Message ?? "The application chooser could not select a target. Retry Add application."; return; }
                var result = await _pins.PinAsync(source, token);
                _commandStatus = MutationMessage(result, "Application added to Pinned.");
            }
            finally { _pickerActive = false; NotifyProperty(nameof(PickerActive)); }
        });

        public Task UnpinAsync(PinnedAppItemViewModel pin) => RunMutationAsync(token => _pins.UnpinAsync(pin.Id, token), "Application unpinned.");

        public Task MoveAsync(PinnedAppItemViewModel pin, int delta) => RunCommandAsync(async token =>
        {
            var current = _pins.Current.Pins;
            int index = -1;
            for (int candidate = 0; candidate < current.Length; candidate++)
                if (current[candidate].Id == pin.Id) { index = candidate; break; }
            if (index < 0) return;
            int target = Math.Clamp(index + delta, 0, current.Length - 1);
            if (target == index) { _commandStatus = "This application is already at that end of Pinned."; return; }
            PinId? before = target < index ? current[target].Id : target > index && target + 1 < current.Length ? current[target + 1].Id : null;
            var result = await _pins.MoveAsync(pin.Id, before, token);
            _commandStatus = MutationMessage(result, "Pinned order updated.");
        });

        public Task RetryAvailabilityAsync(PinnedAppItemViewModel pin) => RunCommandAsync(async token =>
        {
            await _pins.RefreshAvailabilityAsync(pin.Id, token);
            _commandStatus = _pins.Current.RuntimeStates.TryGetValue(pin.Id, out var state) &&
                state.Resolution?.Status == ApplicationResolutionStatus.Available ? "Application is available." :
                state?.Resolution?.Message ?? "Application remains unavailable. Check its target and try again.";
        });

        public Task PinWindowAsync(RunningWindowItemViewModel window) => RunCommandAsync(async token =>
        {
                var result = await _pins.ResolveWindowAsync(window.Id, token);
                if (result.Status != ApplicationResolutionStatus.Available || result.RelaunchReference is not { } source)
                { _commandStatus = "A safe launch target is not available for this window."; return; }
                _commandStatus = MutationMessage(await _pins.PinAsync(source, token), "Application pinned.");
        });

        internal async Task<bool> CanPinWindowAsync(RunningWindowItemViewModel window)
        {
            if (_disposed) return false;
            try
            {
                var result = await _pins.ResolveWindowAsync(window.Id, _lifetime.Token);
                return !_disposed && result.Status == ApplicationResolutionStatus.Available && result.RelaunchReference is not null;
            }
            catch (OperationCanceledException) when (_disposed) { return false; }
        }

        public Task ReloadPinsAsync() => RunCommandAsync(async token =>
        {
            var result = await _pins.InitializeAsync(token);
            _commandStatus = result.Message ?? (result.WriteAccess == PinsWriteAccess.Writable ? "Pins reloaded." : "Pins remain read-only. Repair the storage issue, then reload.");
        });

        public Task ImportNativePinsAsync() => RunCommandAsync(async token =>
        {
            var result = await _pins.ImportNativePinsAsync(token);
            _commandStatus = result.Message ?? MutationMessage(result, "Windows taskbar pins imported.");
        });

        private async Task RunMutationAsync(Func<CancellationToken, Task<PinMutationResult>> mutation, string success) =>
            await RunCommandAsync(async token => _commandStatus = MutationMessage(await mutation(token), success));

        private async Task RunCommandAsync(Func<CancellationToken, Task> command)
        {
            if (_disposed || _busy) return;
            BeginCommand();
            try { using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); await command(linked.Token); }
            catch (OperationCanceledException) when (_disposed) { }
            catch (Exception failure) when (failure is InvalidOperationException or ObjectDisposedException)
            { _commandStatus = "The request could not be completed. Retry the action."; }
            finally { EndCommand(); }
        }

        public void ClearStatus()
        {
            CancelStatusClear();
            if (_commandStatus is null) return;
            _commandStatus = null;
            if (!_disposed) NotifyState();
        }

        private void CancelStatusClear()
        {
            CancellationTokenSource? previous;
            lock (_disposalGate)
            {
                previous = _statusClearCts;
                _statusClearCts = null;
            }
            if (previous is null) return;
            try { previous.Cancel(); }
            catch (ObjectDisposedException) { }
            finally { previous.Dispose(); }
        }

        private void ScheduleStatusClear()
        {
            CancellationTokenSource cts;
            lock (_disposalGate)
            {
                CancelStatusClearLocked();
                if (_disposed || string.IsNullOrEmpty(_commandStatus)) return;
                cts = new CancellationTokenSource();
                _statusClearCts = cts;
            }
            _ = AutoClearStatusAsync(cts, _statusClearDelay);
        }

        private void CancelStatusClearLocked()
        {
            var previous = _statusClearCts;
            _statusClearCts = null;
            if (previous is null) return;
            try { previous.Cancel(); }
            catch (ObjectDisposedException) { }
            finally { previous.Dispose(); }
        }

        private async Task AutoClearStatusAsync(CancellationTokenSource cts, TimeSpan delay)
        {
            try
            {
                await Task.Delay(delay, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            _dispatcher.TryEnqueue(() =>
            {
                bool active;
                lock (_disposalGate)
                {
                    active = !_disposed && !cts.IsCancellationRequested && ReferenceEquals(_statusClearCts, cts);
                    if (active)
                    {
                        _statusClearCts = null;
                        cts.Dispose();
                    }
                }
                if (!active) return;
                if (_commandStatus is null) return;
                _commandStatus = null;
                NotifyState();
            });
        }

        private void BeginCommand()
        {
            CancelStatusClear();
            _commandDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _busy = true; _commandStatus = null; NotifyState();
        }

        private void EndCommand()
        {
            _busy = false; _commandDrained?.TrySetResult();
            if (!_disposed)
            {
                NotifyState();
                ScheduleStatusClear();
            }
        }

        private static string? MutationMessage(PinMutationResult result, string success) => result.Status switch
        {
            PinMutationStatus.Saved or PinMutationStatus.Unchanged => success,
            PinMutationStatus.AlreadyPinned => "That application is already pinned.",
            PinMutationStatus.InvalidSource => result.Message ?? "That application target is not supported.",
            PinMutationStatus.ReadOnly or PinMutationStatus.Conflict or PinMutationStatus.SaveFailed => result.Message ?? "Pins could not be saved. Resolve the storage issue and reload pins.",
            _ => result.Message ?? "The pin change could not be completed. Retry the action."
        };

        private void NotifyProperty(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        private void NotifyState()
        {
            NotifyProperty(nameof(StatusText)); NotifyProperty(nameof(StatusVisibility));
        }

        public void Dispose() => _ = DisposeAsync();

        public ValueTask DisposeAsync()
        {
            TaskCompletionSource completion;
            Task disposal;
            Task? initialization;
            lock (_disposalGate)
            {
                if (_disposal is not null) return new(_disposal);
                _disposed = true;
                CancelStatusClearLocked();
                _windows.Changed -= OnWindowsChanged; _pins.Changed -= OnPinsChanged;
                initialization = _initialization;
                completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                disposal = completion.Task;
                _disposal = disposal;
            }
            Exception? cancelFailure = null;
            try { _lifetime.Cancel(); }
            catch (Exception failure) { cancelFailure = failure; }
            _ = DisposeServicesAsync(completion, initialization, cancelFailure);
            return new(disposal);
        }

        private async Task DisposeServicesAsync(TaskCompletionSource completion, Task? initialization, Exception? cancelFailure)
        {
            try
            {
                var failures = new List<Exception>();
                void Record(Exception failure) => RecordFailure(failures, failure);
                if (cancelFailure is not null) Record(cancelFailure);

                if (initialization is not null)
                {
                    try { await initialization.ConfigureAwait(true); }
                    catch (OperationCanceledException) when (initialization.IsCanceled) { }
                    catch (Exception failure) { Record(failure); }
                }
                if (_commandDrained is not null)
                {
                    try { await _commandDrained.Task.ConfigureAwait(true); }
                    catch (Exception failure) { Record(failure); }
                }
                if (_launchesDrained is not null)
                {
                    try { await _launchesDrained.Task.ConfigureAwait(true); }
                    catch (Exception failure) { Record(failure); }
                }
                try { await _applications.DisposeAsync().ConfigureAwait(true); }
                catch (Exception failure) { Record(failure); }
                try { await _pins.DisposeAsync().ConfigureAwait(true); }
                catch (Exception failure) { Record(failure); }
                try { _windows.Dispose(); }
                catch (Exception failure) { Record(failure); }
                try { _lifetime.Dispose(); }
                catch (Exception failure) { Record(failure); }

                if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
                if (failures.Count > 1) throw new AggregateException(failures);
                completion.TrySetResult();
            }
            catch (Exception failure)
            {
                completion.TrySetException(failure);
            }
        }

        private static void RecordFailure(List<Exception> failures, Exception failure)
        {
            if (failure is AggregateException aggregate)
            {
                foreach (Exception inner in aggregate.Flatten().InnerExceptions) failures.Add(inner);
                return;
            }
            failures.Add(failure);
        }
    }
}
