using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Controllers;
using IslandTaskbar.Models;
using IslandTaskbar.Persistence;
using IslandTaskbar.Presentation.Windows;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

namespace IslandTaskbar
{
    /// <summary>
    /// Application entry point and top-level lifecycle coordinator for IslandTaskbar.
    /// </summary>
    public partial class App : Application
    {
        private IslandWindow? _mainWindow;
        private FirstRunWindow? _firstRunWindow;
        private IIslandWindowController? _windowController;
        private DisplayRefreshCoordinator? _displayRefresh;
        private ShellLifecycleCoordinator? _shellLifecycle;
        private TaskbarLifecycleService? _taskbarLifecycle;
        private bool _shuttingDown;
        private IWindowSystem? _taskbarWindowEvents;
        private int _validatingTaskbar;
        private long _lastTopmostTick;
        private WindowsAppSdkIslandWindowAdapter? _nativeIslandWindow;
        private DispatcherQueueTimer? _taskbarWatch;
        private readonly CancellationTokenSource _taskbarLifetime = new();

        /// <summary>
        /// Initializes a new instance of <see cref="App"/>.
        /// </summary>
        public App()
        {
            InitializeComponent();
            UnhandledException += OnUnhandledException;
        }

        /// <summary>
        /// Creates and initializes the Phase 3.1 prototype without requesting activation.
        /// </summary>
        /// <param name="args">Launch activation details provided by the Windows App SDK.</param>
        protected override async void OnLaunched(LaunchActivatedEventArgs args)
        {
            try
            {
                // Safe UI-only verification surface: never creates taskbar ownership or writes settings.
                if (Environment.GetCommandLineArgs().Contains("--first-run-preview", StringComparer.Ordinal))
                {
                    _firstRunWindow = new FirstRunWindow(false, "Preview: settings will not be saved.");
                    await _firstRunWindow.PromptAsync();
                    _firstRunWindow = null;
                    Exit();
                    return;
                }
                // D-012 / assigned R1 delivery: safe preview is the default. Never hide silently on first run.
                if (Environment.GetCommandLineArgs().Contains("--native-taskbar", StringComparer.Ordinal))
                {
                    // D-006 / OD-012: consent must precede even construction of taskbar ownership.
                    var firstRun = new FirstRunCoordinator(new SettingsFileService(), async (canPersist, warning) =>
                    {
                        _firstRunWindow = new FirstRunWindow(canPersist, warning);
                        return await _firstRunWindow.PromptAsync();
                    });
                    if (!await firstRun.ConfirmStartupAsync(requiresNativeTaskbar: true))
                    {
                        Environment.ExitCode = 0;
                        Exit();
                        return;
                    }
                    var dispatcher = DispatcherQueue.GetForCurrentThread();
                    _taskbarLifecycle = new TaskbarLifecycleService(new Win32TaskbarVisibilityController(),
                        new TaskbarRecoveryAgent(Path.Combine(AppContext.BaseDirectory, "IslandTaskbar.RecoveryHelper.exe")),
                        reassertVisibility: true);
                    _taskbarLifecycle.OwnershipAvailabilityChangedAsync = available =>
                        SetTaskbarAvailabilityAsync(dispatcher, available);
                    _taskbarLifecycle.OwnershipLost += (_, _) => dispatcher.TryEnqueue(() =>
                    {
                        if (_shuttingDown) return;
                        LifecycleTrace.Write("OwnershipLostDispatch", _taskbarLifecycle is null ? "null" : $"state={_taskbarLifecycle.State}");
                        Debug.WriteLine(_taskbarLifecycle?.LastError);
                        if (_mainWindow is not null) _mainWindow.Close();
                        else Exit();
                    });
                    var acquired = await _taskbarLifecycle.AcquireAsync(waitForWindows: true);
                    if (!acquired.Succeeded || !_taskbarLifecycle.OwnsVisibility)
                    {
                        LifecycleTrace.Write("AcquireFailed", $"owns={_taskbarLifecycle.OwnsVisibility}");
                        await RestoreNativeTaskbarAsync();
                        Win32TaskbarVisibilityController.ReportStartupFailure(acquired.Message);
                        Environment.ExitCode = 1;
                        Exit();
                        return;
                    }
                }
                await InitializeWindowAsync();
                _firstRunWindow?.DismissAfterStartup();
                _firstRunWindow = null;
            }
            catch
            {
                await RestoreNativeTaskbarAsync();
                throw;
            }
        }

        private async Task InitializeWindowAsync()
        {
            var dispatcher = DispatcherQueue.GetForCurrentThread();
            var nativeWindows = new Win32WindowSystem();
            var windows = new WindowManagerService(nativeWindows);
            _taskbarWindowEvents = nativeWindows;
            _taskbarWindowEvents.WindowsChanged += OnNativeWindowsChanged;
            var resolver = new Win32ApplicationResolver();
            var nativePinsReader = new Win32NativeTaskbarPinsReader(isSelfShortcut: resolver.IsSelfShortcut);
            var pins = new PinManagerService(new PinsFileService(), resolver, windows, nativePinsReader);
            var clockViewModel = new ClockViewModel(new ClockService(new WindowsSystemClock()), callback =>
            {
                if (!dispatcher.TryEnqueue(() => callback()))
                    Debug.WriteLine("Clock refresh rejected by the shutting-down UI dispatcher.");
            });
            var settingsStore = new SettingsFileService();
            SettingsLoadResult initialSettings = settingsStore.Load();
            bool initialAudioReactiveWaveform = initialSettings.Settings.AudioReactiveWaveform;
            bool initialStatusPopups = initialSettings.Settings.StatusPopups;
            var audioService = new AudioService(new Win32AudioService());
            var networkService = new NetworkStatusService(new WinRTNetworkStatusService());
            var powerService = new PowerStatusService(new Win32PowerStatusService());
            var applications = new ApplicationLauncherService(pins, new Win32ApplicationLauncher(),
                new Win32ApplicationSourcePicker(() => _mainWindow?.NativeWindowHandle ?? 0),
                new Win32InstalledAppsCatalog(resolver.ReadCatalogShortcutAsync));
            var powerActions = new Win32PowerActionService();
            var controlCenterService = new ControlCenterService(new WinRTControlCenterService(() => _mainWindow?.NativeWindowHandle ?? 0));
            _mainWindow = new IslandWindow(new MusicPrototypeViewModel(
                new MediaPlaybackService(new WindowsMediaSessionService()), dispatcher,
                new AudioVisualizerService(new Win32LoopbackAudioService(), initialAudioReactiveWaveform)),
                new TaskbarViewModel(windows, pins, applications, dispatcher),
                new IslandViewModel(),
                new LauncherViewModel(applications, powerActions, dispatcher, windows, pins, new LauncherHistoryFileService()),
                new ShellExperienceViewModel(new Win32ShellExperienceLauncher(() => _mainWindow?.NativeWindowHandle ?? 0)),
                new AudioViewModel(audioService, callback =>
                {
                    if (!dispatcher.TryEnqueue(() => callback()))
                        Debug.WriteLine("Audio refresh rejected by the shutting-down UI dispatcher.");
                }),
                clockViewModel,
                new NetworkStatusViewModel(networkService, callback =>
                {
                    if (!dispatcher.TryEnqueue(() => callback()))
                        Debug.WriteLine("Network refresh rejected by the shutting-down UI dispatcher.");
                }),
                new PowerStatusViewModel(powerService, callback =>
                {
                    if (!dispatcher.TryEnqueue(() => callback()))
                        Debug.WriteLine("Power refresh rejected by the shutting-down UI dispatcher.");
                }),
                new NotificationViewModel(
                    new NotificationService(new Win32NotificationService(() => _mainWindow?.NativeWindowHandle ?? 0)),
                    dispatcher: callback =>
                    {
                        if (!dispatcher.TryEnqueue(() => callback()))
                            Debug.WriteLine("Notification refresh rejected by the shutting-down UI dispatcher.");
                    }),
                new CalendarViewModel(new CalendarService()),
                new TrayViewModel(new TrayService(new Win32TrayService()), callback =>
                {
                    if (!dispatcher.TryEnqueue(() => callback()))
                        Debug.WriteLine("Tray refresh rejected by the shutting-down UI dispatcher.");
                }),
                new SettingsViewModel(new SettingsService(settingsStore, new WindowsStartupRegistration())),
                new ControlCenterViewModel(controlCenterService, callback =>
                {
                    if (!dispatcher.TryEnqueue(() => callback()))
                        Debug.WriteLine("Control Center refresh rejected by the shutting-down UI dispatcher.");
                }),
                new SystemActivityViewModel(new SystemActivityService(new Win32SystemActivityService()), callback =>
                {
                    if (!dispatcher.TryEnqueue(() => callback()))
                        Debug.WriteLine("System Activity refresh rejected by the shutting-down UI dispatcher.");
                }),
                new StatusHudViewModel(new StatusHudService(enabled: initialStatusPopups), audioService, powerService,
                    networkService, callback =>
                    {
                        if (!dispatcher.TryEnqueue(() => callback()))
                            Debug.WriteLine("Status HUD refresh rejected by the shutting-down UI dispatcher.");
                    },
                    controlCenterService),
                RestoreNativeTaskbarAsync,
                new Win32PointerInputProbe(),
                handle => new WindowsHighContrastSource(handle),
                handle => new WindowsIslandBackdropEffects(handle));
            _mainWindow.Closed += OnMainWindowClosed;
            _mainWindow.SurfaceLayoutChanged += OnSurfaceLayoutChanged;
            _mainWindow.IslandState.PropertyChanged += OnIslandStateChanged;

            try
            {
                _mainWindow.ObserveClockChanges(new Win32ClockChangeSource(_mainWindow.NativeWindowHandle));
                // Manual construction keeps prototype behavior behind the existing adapter boundary.
                var display = new WindowsAppSdkDisplayService();
                var initialBounds = display.GetPrimaryDisplayBounds();
                _mainWindow.SetAvailableDisplayBounds(initialBounds.Width, initialBounds.Height);
                _mainWindow.ApplyCustomization(initialSettings.Settings.EffectiveCustomization);
                _nativeIslandWindow = new WindowsAppSdkIslandWindowAdapter(_mainWindow, !_mainWindow.UsesOpaqueAppearance);
                _windowController = new IslandWindowController(_nativeIslandWindow, display);
                _windowController.Initialize();
                var lastDisplay = (initialBounds.X, initialBounds.Y, initialBounds.Width, initialBounds.Height, _nativeIslandWindow.RasterizationScale);
                void RefreshDisplayState(bool alwaysRefresh)
                {
                    if (_shuttingDown || _mainWindow is null) return;
                    try
                    {
                        if (_taskbarLifecycle is { OwnsVisibility: true })
                            OnNativeWindowsChanged(this, EventArgs.Empty);
                        var bounds = display.GetPrimaryDisplayBounds();
                        var current = (bounds.X, bounds.Y, bounds.Width, bounds.Height, _nativeIslandWindow!.RasterizationScale);
                        if (!alwaysRefresh && lastDisplay == current) return;
                        _windowController?.RefreshDisplay();
                        var postMoveScale = _nativeIslandWindow.RasterizationScale;
                        _mainWindow.RefreshDisplayLayout(bounds.Height, bounds.Width);
                        _mainWindow.RefreshControlCenterIfActivated();
                        lastDisplay = (bounds.X, bounds.Y, bounds.Width, bounds.Height, postMoveScale);
                    }
                    catch (Exception failure)
                    {
                        LifecycleTrace.Write("DisplayRefreshFailed", $"{failure.GetType().Name}:0x{failure.HResult:X8}");
                        Debug.WriteLine($"Display adaptation failed: {failure}");
                        _mainWindow.Close(); // Existing close path restores native taskbar ownership.
                    }
                }
                void RefreshOnShellLifecycle()
                {
                    if (_shuttingDown || _mainWindow is null) return;
                    _mainWindow.RefreshTrayIfActivated();
                    clockViewModel.Refresh();
                    _mainWindow.RefreshControlCenterIfActivated();
                    RefreshDisplayState(alwaysRefresh: true);
                }
                _displayRefresh = new DisplayRefreshCoordinator(
                    new Win32DisplayChangeSource(_mainWindow.NativeWindowHandle),
                    callback => dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => callback()),
                    () => RefreshDisplayState(alwaysRefresh: false));
                _shellLifecycle = new ShellLifecycleCoordinator(
                    new Win32ShellLifecycleSource(_mainWindow.NativeWindowHandle),
                    callback => dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => callback()),
                    RefreshOnShellLifecycle,
                    RefreshOnShellLifecycle,
                    () =>
                    {
                        LifecycleTrace.Write("WM_ENDSESSION");
                        ShutdownForExit();
                    });
            }
            catch
            {
                _mainWindow.Closed -= OnMainWindowClosed;
                _shellLifecycle?.Dispose();
                _shellLifecycle = null;
                _displayRefresh?.Dispose();
                _displayRefresh = null;
                _mainWindow.SurfaceLayoutChanged -= OnSurfaceLayoutChanged;
                _windowController?.Dispose();
                _windowController = null;
                _nativeIslandWindow = null;
                // US-003: this setup-failure path has detached the Closed fallback.
                await RestoreNativeTaskbarAsync();
                _mainWindow.Close();
                _mainWindow = null;
                throw;
            }
            try { await System.Threading.Tasks.Task.WhenAll(_mainWindow.InitializeTaskbarAsync(CancellationToken.None),
                _mainWindow.InitializeMediaAsync(CancellationToken.None)); }
            catch (OperationCanceledException) when (_mainWindow is null || _mainWindow.IsClosing)
            {
                // Normal close cancels a still-pending GSMTC manager request.
            }
            if (_taskbarLifecycle is not null && !_shuttingDown && _mainWindow is not null && !_mainWindow.IsClosing
                && pins.LoadStatus == PinsLoadStatus.Missing)
            {
                var candidates = await System.Threading.Tasks.Task.Run(nativePinsReader.ReadPinnedShortcuts);
                if (!_shuttingDown && _mainWindow is not null && !_mainWindow.IsClosing)
                    await pins.ImportMissingPinsAsync(candidates, CancellationToken.None);
            }
            if (_taskbarLifecycle is not null && !_shuttingDown)
            {
                // WinEvents are the primary trigger. A timer also catches a replacement notification
                // coalesced while a previous validation was running; it never hides the preview.
                _taskbarWatch = dispatcher.CreateTimer();
                _taskbarWatch.Interval = TimeSpan.FromMilliseconds(250);
                _taskbarWatch.Tick += OnTaskbarWatchTick;
                _taskbarWatch.Start();
            }
            if (!_shuttingDown && _mainWindow is not null && !_mainWindow.IsClosing)
            {
                _ = PrewarmLauncherAfterDelayAsync(dispatcher);
            }
        }

        private Task SetTaskbarAvailabilityAsync(DispatcherQueue dispatcher, bool available)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!dispatcher.TryEnqueue(() =>
            {
                try
                {
                    if (_shuttingDown || _nativeIslandWindow is null)
                        throw new OperationCanceledException("The island is shutting down.");
                    _nativeIslandWindow.SetOwnershipVisibility(available);
                    completion.TrySetResult();
                }
                catch (Exception error) { completion.TrySetException(error); }
            })) completion.TrySetException(new InvalidOperationException("The window dispatcher is unavailable."));
            return completion.Task.WaitAsync(_taskbarLifetime.Token);
        }

        private async Task PrewarmLauncherAfterDelayAsync(DispatcherQueue dispatcher)
        {
            try
            {
                await Task.Delay(1500, _taskbarLifetime.Token);
                if (_shuttingDown) return;
                var window = _mainWindow;
                if (window is null || window.IsClosing) return;
                dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (!_shuttingDown && ReferenceEquals(_mainWindow, window) && !window.IsClosing)
                        _ = window.PrewarmLauncherAsync();
                });
            }
            catch (OperationCanceledException) when (_shuttingDown || _taskbarLifetime.IsCancellationRequested) { }
        }

        private void OnTaskbarWatchTick(DispatcherQueueTimer sender, object args) =>
            OnNativeWindowsChanged(sender, EventArgs.Empty);

        private void OnSurfaceLayoutChanged(object? sender, IslandSurfaceLayoutEventArgs e)
        {
            try
            {
                _windowController?.UpdateSurfaceRegion(e);
            }
            catch (Win32Exception failure)
            {
                LifecycleTrace.Write("SurfaceRegionFailed", $"{failure.GetType().Name}:0x{failure.HResult:X8}:win32={failure.NativeErrorCode}");
                Debug.WriteLine($"Prototype surface region failed ({failure.NativeErrorCode}): {failure.Message}");
                var window = _mainWindow;
                if (window is null)
                {
                    return;
                }

                window.SurfaceLayoutChanged -= OnSurfaceLayoutChanged;
                // Let the current layout/launch callback unwind before normal close/disposal.
                if (!window.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (ReferenceEquals(_mainWindow, window))
                        {
                            window.Close();
                        }
                    }))
                {
                    window.Close();
                }
            }
        }

        private void OnIslandStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_shuttingDown || e.PropertyName != nameof(ViewModels.IslandViewModel.Mode)) return;
            _windowController?.EnsureTopmost();
        }

        private void ScheduleEnsureTopmost()
        {
            if (_shuttingDown) return;
            long now = Environment.TickCount64;
            long prev = Interlocked.Read(ref _lastTopmostTick);
            if (now - prev < 100 || Interlocked.CompareExchange(ref _lastTopmostTick, now, prev) != prev) return;
            var window = _mainWindow;
            if (window is null) return;
            window.DispatcherQueue.TryEnqueue(() =>
            {
                if (!_shuttingDown) _windowController?.EnsureTopmost();
            });
        }

        private async void OnNativeWindowsChanged(object? sender, EventArgs e)
        {
            if (_shuttingDown) return;
            ScheduleEnsureTopmost();
            if (_taskbarLifecycle is null || Interlocked.Exchange(ref _validatingTaskbar, 1) != 0) return;
            try
            {
                var lifecycle = _taskbarLifecycle;
                if (lifecycle is not null) await lifecycle.ValidateOwnershipAsync(_taskbarLifetime.Token);
            }
            catch (OperationCanceledException) when (_shuttingDown || _taskbarLifetime.IsCancellationRequested) { }
            finally { Interlocked.Exchange(ref _validatingTaskbar, 0); }
        }

        private void OnMainWindowClosed(object sender, WindowEventArgs args)
        {
            LifecycleTrace.Write("MainWindowClosed");
            ShutdownForExit();
        }

        private void ShutdownForExit()
        {
            if (_shuttingDown) return;
            _shuttingDown = true;
            LifecycleTrace.Write("ShutdownForExit");
            _shellLifecycle?.Dispose();
            _shellLifecycle = null;
            _displayRefresh?.Dispose();
            _displayRefresh = null;
            _taskbarLifetime.Cancel();
            if (_mainWindow is not null)
            {
                _mainWindow.Closed -= OnMainWindowClosed;
                _mainWindow.SurfaceLayoutChanged -= OnSurfaceLayoutChanged;
                _mainWindow.IslandState.PropertyChanged -= OnIslandStateChanged;
                _windowController?.Dispose();
                _windowController = null;
                _nativeIslandWindow = null;
                _mainWindow = null;
            }
            // D-010 / US-003: direct Close() and WM_ENDSESSION paths must not return with restoration pending.
            // Cancel dispatcher-bound validation and detach UI timers before blocking on background work.
            StopTaskbarMonitoring();
            if (_taskbarLifecycle is not null)
                Task.Run(RestoreNativeTaskbarAsync).GetAwaiter().GetResult();
            Exit();
        }

        private void StopTaskbarMonitoring()
        {
            _taskbarLifetime.Cancel();
            if (_taskbarWatch is not null)
            {
                _taskbarWatch.Stop();
                _taskbarWatch.Tick -= OnTaskbarWatchTick;
                _taskbarWatch = null;
            }
            if (_taskbarWindowEvents is not null)
            {
                _taskbarWindowEvents.WindowsChanged -= OnNativeWindowsChanged;
                _taskbarWindowEvents = null;
            }
        }

        private async Task RestoreNativeTaskbarAsync()
        {
            StopTaskbarMonitoring();
            var lifecycle = _taskbarLifecycle;
            if (lifecycle is null) return;
            var result = await lifecycle.RestoreAsync().ConfigureAwait(false);
            // On failure, pipe closure starts independent recovery before a modal report can block shutdown.
            await lifecycle.DisposeAsync().ConfigureAwait(false);
            _taskbarLifecycle = null;
            if (!result.Succeeded)
            {
                Debug.WriteLine(result.Message);
                Win32TaskbarVisibilityController.ReportStartupFailure(result.Message);
            }
        }

        private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            // Phase 1 bootstrap: minimal local diagnostic output until IAppLogger (OD-022) is introduced.
            // Intentionally leave e.Handled as false so unexpected faults are not silently swallowed (CONVENTIONS.md §H.2).
            LifecycleTrace.Write("UnhandledUiException", $"{e.Exception.GetType().Name}:0x{e.Exception.HResult:X8}");
            Debug.WriteLine($"Unhandled UI exception: {e.Exception.GetType().Name}");
        }
    }
}
