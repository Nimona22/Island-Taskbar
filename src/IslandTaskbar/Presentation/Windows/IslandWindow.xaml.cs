using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.UI.ViewManagement;
using Windows.System;
using IslandTaskbar.Models;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;
using IslandTaskbar.Presentation.Backdrops;
using WinRT.Interop;

namespace IslandTaskbar.Presentation.Windows
{
    using Windows = global::Windows;

    /// <summary>
    /// Phase 3.2 music UI prototype. Native window behavior remains behind the controller/adapters.
    /// </summary>
    public sealed partial class IslandWindow : Window
    {
        private readonly DispatcherTimer _transitionTimer;
        private readonly Stopwatch _transitionClock = new();
        private readonly List<UIElement> _waveBars = new();
        private readonly List<Button> _calendarDayButtons = new(CalendarService.GridCellCount);
        private readonly List<TextBlock> _calendarHeaderLabels = new(7);
        private readonly SolidColorBrush _transparentBrush = new(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        private readonly List<(Visual Visual, string Property)> _compositionLoops = new();
        private readonly List<CompositionObject> _animationResources = new();
        private bool _motionPrepared;
        private bool? _musicMotionActive;
        private readonly UISettings _uiSettings = new();
        private readonly double _notchRadius;
        private readonly double _expandedRadius;
        private readonly double _statusRadius;
        private readonly double _statusTopMargin;
        private readonly double _durationMilliseconds;
        private bool _isExpanded;
        private bool _isClosed;
        private bool _isTransitioning;
        private double _progress;
        private double _transitionStart;
        private double _rotationSeconds;
        private bool _isWindowVisible;
        private bool _isInViewport = true;
        private bool _surfaceLayoutDirty = true;
        private XamlRoot? _observedXamlRoot;
        private IReadOnlyList<IslandSurfacePoint>? _surfaceOutline;
        private IslandSurfaceLayoutEventArgs? _lastLayout;
        private IslandMode _expandedMode = IslandMode.Music;
        private bool _taskbarActivated;
        private bool _controlCenterActivated;
        private double _expandedWidth = IslandPrototypeGeometry.ExpandedWidth;
        private double _expandedHeight = IslandPrototypeGeometry.ExpandedHeight;
        private readonly DispatcherTimer _autoDismissTimer;
        private readonly DispatcherTimer _outsideClickTimer;
        private readonly PointerEventHandler _surfacePressedHandler;
        private readonly PointerEventHandler _surfaceReleasedHandler;
        private readonly PointerEventHandler _surfaceCaptureLostHandler;
        private readonly PointerEventHandler _surfaceWheelHandler;
        private nint _windowHandle;
        private bool _isPointerInside;
        private bool _isPointerPressedInside;
        private bool _hasKeyboardFocusInside;
        private bool _isContextMenuOpen;
        private bool _wasMouseDown;
        private bool _openedByKeyboard;
        private Control? _lastTaskbarReturnTarget;
        private bool _allowClose;
        private bool _closing;
        private readonly Func<Task> _prepareShutdownAsync;
        private readonly IPointerInputProbe _pointerInputProbe;
        private bool _measuringTaskbar;
        private bool _taskbarMeasureDirty = true;
        private readonly Dictionary<ListView, (TextBlock Title, FrameworkElement? Sample)> _rowMeasurementProbes = new();
        private readonly Dictionary<string, ImageSource> _trayIconCache = new(StringComparer.Ordinal);
        private bool _yieldingToShell;
        private double _textScaleFactor;
        private double _availableDisplayWidthPixels = double.PositiveInfinity;
        private double _availableDisplayPixels = double.PositiveInfinity;
        private IClockChangeSource? _clockChanges;
        private TaskbarWidthMode _taskbarWidthMode = TaskbarWidthMode.Compact;
        private int _autoDismissDelayMs = 1500;
        private ToggleSwitch? _startupToggle;
        private ToggleSwitch? _waveformToggle;
        private ToggleSwitch? _statusToggle;
        private ComboBox? _widthComboBox;
        private ComboBox? _dismissDelayComboBox;
        private TextBlock? _settingsStatusText;
        private readonly float[] _waveLevels = new float[AudioSpectrumAnalyzer.DefaultBandCount];
        private const float IdleWaveBarScale = 0.16f;
        private bool _settingsExitRequested;
        private bool _settingsDialogOpen;
        private bool _appPickerDialogOpen;
        private bool DialogOpen => _appPickerDialogOpen || _settingsDialogOpen || TaskbarState.PickerActive;
        private readonly bool _surfaceProbeEnabled = Environment.GetEnvironmentVariable("IslandTaskbar_SurfaceProbe") == "1";
        private long _surfaceProbeSequence;
        private HighContrastCoordinator? _appearanceCoordinator;
        private bool _useOpaqueAppearance;
        private BitmapImage? _fallbackArtwork;
        private string? _currentArtworkKey;
        private long _artworkGeneration;

        internal event EventHandler<IslandSurfaceLayoutEventArgs>? SurfaceLayoutChanged;
        internal MusicPrototypeViewModel MusicState { get; }
        internal TaskbarViewModel TaskbarState { get; }
        internal ShellExperienceViewModel ShellState { get; }
        internal AudioViewModel AudioState { get; }
        internal ClockViewModel ClockState { get; }
        internal NetworkStatusViewModel NetworkState { get; }
        internal PowerStatusViewModel PowerState { get; }
        internal NotificationViewModel NotificationState { get; }
        internal CalendarViewModel CalendarState { get; }
        internal TrayViewModel TrayState { get; }
        internal SettingsViewModel SettingsState { get; }
        internal ControlCenterViewModel ControlCenterState { get; }
        internal SystemActivityViewModel SystemActivityState { get; }
        internal StatusHudViewModel StatusHudState { get; }
        internal IslandViewModel IslandState { get; }
        internal LauncherViewModel LauncherState { get; }
        internal nint NativeWindowHandle => _windowHandle;
        internal bool IsClosing => _closing;
        internal bool UsesOpaqueAppearance => _useOpaqueAppearance;

        internal IslandWindow(MusicPrototypeViewModel musicState, TaskbarViewModel taskbarState, IslandViewModel islandState,
            LauncherViewModel launcherState,
            ShellExperienceViewModel shellState, AudioViewModel audioState, ClockViewModel clockState,
            NetworkStatusViewModel networkState, PowerStatusViewModel powerState, NotificationViewModel notificationState,
            CalendarViewModel calendarState,
            TrayViewModel trayState, SettingsViewModel settingsState, ControlCenterViewModel controlCenterState,
            SystemActivityViewModel systemActivityState, StatusHudViewModel statusHudState,
            Func<Task> prepareShutdownAsync, IPointerInputProbe pointerInputProbe,
            Func<nint, IHighContrastSource> createHighContrastSource,
            Func<nint, IIslandBackdropEffects> createBackdropEffects)
        {
            _prepareShutdownAsync = prepareShutdownAsync;
            _pointerInputProbe = pointerInputProbe;
            MusicState = musicState;
            TaskbarState = taskbarState;
            IslandState = islandState;
            LauncherState = launcherState;
            ShellState = shellState;
            AudioState = audioState;
            ClockState = clockState;
            NetworkState = networkState;
            PowerState = powerState;
            NotificationState = notificationState;
            CalendarState = calendarState;
            TrayState = trayState;
            SettingsState = settingsState;
            ControlCenterState = controlCenterState;
            SystemActivityState = systemActivityState;
            StatusHudState = statusHudState;
            InitializeComponent();
            // Window x:Bind normally waits for Activated; this overlay deliberately avoids activation.
            Bindings.Initialize();
            ShellState.PropertyChanged += OnShellStateChanged;
            AudioState.PropertyChanged += OnAudioStateChanged;
            ClockState.PropertyChanged += OnClockStateChanged;
            PowerState.PropertyChanged += OnPowerStateChanged;
            NotificationState.PropertyChanged += OnNotificationStateChanged;
            NotificationState.Items.CollectionChanged += OnNotificationItemsChanged;
            CalendarState.PropertyChanged += OnCalendarStateChanged;
            TrayState.PropertyChanged += OnTrayStateChanged;
            TrayState.Items.CollectionChanged += OnTrayItemsChanged;
            SettingsState.ExitRequested += OnSettingsExitRequested;
            ControlCenterState.PropertyChanged += OnControlCenterStateChanged;
            SystemActivityState.PropertyChanged += OnSystemActivityStateChanged;
            StatusHudState.PropertyChanged += OnStatusHudStateChanged;
            ResourceDictionary resources = Application.Current.Resources;
            _notchRadius = ((CornerRadius)resources["Radius.Notch"]).BottomLeft;
            _expandedRadius = ((CornerRadius)resources["Radius.Island"]).BottomLeft;
            _statusRadius = ((CornerRadius)resources["StatusHud.CornerRadius"]).BottomLeft;
            _statusTopMargin = (double)resources["StatusHud.TopMargin"];
            _durationMilliseconds = (double)resources["Motion.Standard"];
            // IdleSurface keeps its named Surface.IslandFallback token from XAML for a crisp notch silhouette.
            _rotationSeconds = (double)resources["Music.Artwork.RotationSeconds"];
            _fallbackArtwork = new BitmapImage(new Uri("ms-appx:///Assets/PrototypeAlbum.png"))
            {
                DecodePixelWidth = (int)(double)resources["Music.Artwork.DecodeWidth"]
            };
            AlbumDisc.Fill = new ImageBrush { ImageSource = _fallbackArtwork, Stretch = Stretch.UniformToFill };
            for (int bar = 0; bar < MusicState.BarCount; bar++)
            {
                var waveBar = new Border
                {
                    Width = (double)resources["Music.Waveform.BarWidth"],
                    Height = (double)resources["Music.Waveform.Height"],
                    CornerRadius = new CornerRadius((double)resources["Music.Waveform.BarRadius"]),
                    Background = (SolidColorBrush)resources["Music.Waveform.Fill"],
                    RenderTransformOrigin = new Point(.5, .5)
                };
                _waveBars.Add(waveBar);
                IllustrativeWaveform.Children.Add(waveBar);
            }
            _windowHandle = WindowNative.GetWindowHandle(this);
            AppWindow.Closing += OnAppWindowClosing;
            _transitionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.0 / 60) };
            _transitionTimer.Tick += OnTransitionTick;
            _autoDismissTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _autoDismissTimer.Tick += OnAutoDismissTick;
            _outsideClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
            _outsideClickTimer.Tick += OnOutsideClickTick;
            _surfacePressedHandler = new PointerEventHandler(OnSurfacePointerPressed);
            _surfaceReleasedHandler = new PointerEventHandler(OnSurfacePointerReleased);
            _surfaceCaptureLostHandler = new PointerEventHandler(OnSurfacePointerCaptureLost);
            _surfaceWheelHandler = new PointerEventHandler(OnSurfacePointerWheelChanged);
            IslandSurface.PointerEntered += OnSurfacePointerEntered;
            IslandSurface.PointerExited += OnSurfacePointerExited;
            IslandSurface.AddHandler(UIElement.PointerPressedEvent, _surfacePressedHandler, true);
            IslandSurface.AddHandler(UIElement.PointerReleasedEvent, _surfaceReleasedHandler, true);
            IslandSurface.AddHandler(UIElement.PointerCaptureLostEvent, _surfaceCaptureLostHandler, true);
            IslandSurface.AddHandler(UIElement.PointerWheelChangedEvent, _surfaceWheelHandler, true);
            IslandSurface.GotFocus += OnSurfaceGotFocus;
            IslandSurface.LostFocus += OnSurfaceLostFocus;
            Activated += OnWindowActivated;
            IslandSurface.EffectiveViewportChanged += OnEffectiveViewportChanged;
            WindowRoot.SizeChanged += OnRootSizeChanged;
            _uiSettings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
            _uiSettings.TextScaleFactorChanged += OnTextScaleFactorChanged;
            _textScaleFactor = _uiSettings.TextScaleFactor;
            VisibilityChanged += OnPrototypeVisibilityChanged;
            Closed += OnPrototypeClosed;
            MusicState.MediaStateChanged += OnMediaStateChanged;
            MusicState.WaveformLevelsChanged += OnWaveformLevelsChanged;
            IslandState.PropertyChanged += OnModeChanged;
            LauncherState.PropertyChanged += OnLauncherStateChanged;
            LauncherState.AvailableCategories.CollectionChanged += OnLauncherCategoriesChanged;
            LauncherState.RecentSearchChips.CollectionChanged += OnLauncherRecentSearchesChanged;
            LauncherState.LaunchAccepted += OnLauncherLaunchAccepted;
            TaskbarState.Windows.CollectionChanged += OnRunningWindowsChanged;
            TaskbarState.Pins.CollectionChanged += OnPinsChanged;
            TaskbarState.PropertyChanged += OnTaskbarStateChanged;
            PinnedAppsListView.ContainerContentChanging += OnContainerContentChanging;
            RunningWindowsListView.ContainerContentChanging += OnContainerContentChanging;
            TrayItemsRepeater.ElementPrepared += OnTrayElementPrepared;
            InitializeCalendarGridControls();
            SyncCalendarDayHeaders();
            SyncCalendarDays();
            SyncNotificationItems();
            SyncLauncherCategoryChips();
            SyncLauncherRecentSearches();
            UpdateLauncherScrollMode();
            ApplyProgress(0);
            var contrastSource = createHighContrastSource(_windowHandle);
            var appearance = new IslandAppearance(this, IdleSurface, contrastSource,
                createBackdropEffects(_windowHandle),
                callback =>
                {
                    if (!DispatcherQueue.TryEnqueue(() => callback()))
                        Debug.WriteLine("Backdrop fallback rejected by the shutting-down dispatcher.");
                }, error => _appearanceCoordinator?.BackdropFailed(error), SetOpaqueAppearance);
            _appearanceCoordinator = new HighContrastCoordinator(contrastSource, appearance,
                callback => DispatcherQueue.TryEnqueue(() => callback()),
                error => Trace.TraceError($"Island appearance failure: {error}"));
            _appearanceCoordinator.Start();
        }

        private void SetOpaqueAppearance(bool enabled)
        {
            _useOpaqueAppearance = enabled;
            if (enabled)
            {
                bool completeKeyboardExpansion = _isTransitioning && _isExpanded
                    && _expandedMode != IslandMode.Status
                    && (!IsPanelMode(_expandedMode) || _openedByKeyboard)
                    && (IslandToggle.FocusState != FocusState.Unfocused || IsPanelMode(_expandedMode));
                _isTransitioning = false;
                _transitionClock.Stop();
                ApplyProgress(_isExpanded ? 1 : 0);
                if (completeKeyboardExpansion) FocusExpandedContent();
            }
            else
            {
                ApplyAccentTheme(AccentTheme.Default);
            }
            UpdateVisualTimer();
        }

        internal void ApplyCustomization(CustomizationSettings customization)
        {
            ArgumentNullException.ThrowIfNull(customization);
            _taskbarWidthMode = customization.TaskbarWidth;
            _autoDismissDelayMs = CustomizationSettings.IsValidAutoDismissDelayMs(customization.AutoDismissDelayMs)
                ? customization.AutoDismissDelayMs
                : 1500;
            _autoDismissTimer.Interval = GetAutoDismissInterval(IslandState.Mode);
            if (_autoDismissTimer.IsEnabled)
            {
                _autoDismissTimer.Stop();
                _autoDismissTimer.Start();
            }
            ApplyAccentTheme(AccentTheme.Default);
            UpdateTaskbarWrapGridColumns();
            if (IsPanelMode(_expandedMode))
            {
                double scale = IslandSurface.XamlRoot?.RasterizationScale ?? 1;
                _expandedWidth = IslandPrototypeGeometry.GetClampedPanelWidth(_taskbarWidthMode, _availableDisplayWidthPixels / scale);
                _taskbarMeasureDirty = true;
                _surfaceLayoutDirty = true;
                InvalidateTaskbarMeasure(TaskbarContent);
                InvalidateTaskbarMeasure(ControlCenterContent);
                InvalidateTaskbarMeasure(NotificationsContent);
                InvalidateTaskbarMeasure(LauncherContent);
                _expandedHeight = _expandedMode switch
                {
                    IslandMode.ControlCenter => CalculateControlCenterHeight(),
                    IslandMode.Notifications => CalculateNotificationsHeight(),
                    IslandMode.Launcher => CalculateLauncherHeight(),
                    _ => CalculateTaskbarHeight()
                };
                if (!_isTransitioning) ApplyProgress(_progress);
                WindowRoot.InvalidateMeasure();
            }
        }

        private void ApplyAccentTheme(AccentTheme theme)
        {
            if (_useOpaqueAppearance) return;
            ResourceDictionary resources = Application.Current.Resources;
            Windows.UI.Color primary;
            Windows.UI.Color secondary;
            Windows.UI.Color playStart;
            Windows.UI.Color playEnd;
            Windows.UI.Color subtle;
            Windows.UI.Color onFill;
            switch (theme)
            {
                case AccentTheme.OceanBlue:
                    primary = (Windows.UI.Color)resources["Accent.Ocean.PrimaryColor"];
                    secondary = (Windows.UI.Color)resources["Accent.Ocean.SecondaryColor"];
                    playStart = (Windows.UI.Color)resources["Accent.Ocean.PlayStartColor"];
                    playEnd = (Windows.UI.Color)resources["Accent.Ocean.PlayEndColor"];
                    subtle = (Windows.UI.Color)resources["Accent.Ocean.SubtleColor"];
                    onFill = (Windows.UI.Color)resources["Accent.Ocean.OnFillColor"];
                    break;
                case AccentTheme.SystemAccent:
                    Windows.UI.Color systemColor = _uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
                    if (systemColor.A == 0)
                        systemColor = (Windows.UI.Color)resources["Accent.Default.PrimaryColor"];
                    if (resources["Accent.Platform"] is SolidColorBrush platformBrush)
                        platformBrush.Color = systemColor;
                    primary = systemColor;
                    secondary = systemColor;
                    playStart = systemColor;
                    playEnd = systemColor;
                    subtle = Windows.UI.Color.FromArgb(0x29, systemColor.R, systemColor.G, systemColor.B);
                    Windows.UI.Color lightOnFill = (Windows.UI.Color)resources["Accent.Default.OnFillColor"];
                    Windows.UI.Color darkOnFill = (Windows.UI.Color)resources["Accent.Ocean.OnFillColor"];
                    RgbaColor chosenOnFill = ColorContrast.SelectContrastingForeground(
                        new RgbaColor(255, systemColor.R, systemColor.G, systemColor.B),
                        new RgbaColor(lightOnFill.A, lightOnFill.R, lightOnFill.G, lightOnFill.B),
                        new RgbaColor(darkOnFill.A, darkOnFill.R, darkOnFill.G, darkOnFill.B));
                    onFill = Windows.UI.Color.FromArgb(chosenOnFill.A, chosenOnFill.R, chosenOnFill.G, chosenOnFill.B);
                    break;
                default:
                    primary = (Windows.UI.Color)resources["Accent.Default.PrimaryColor"];
                    secondary = (Windows.UI.Color)resources["Accent.Default.SecondaryColor"];
                    playStart = (Windows.UI.Color)resources["Accent.Default.PlayStartColor"];
                    playEnd = (Windows.UI.Color)resources["Accent.Default.PlayEndColor"];
                    subtle = (Windows.UI.Color)resources["Accent.Default.SubtleColor"];
                    onFill = (Windows.UI.Color)resources["Accent.Default.OnFillColor"];
                    break;
            }
            if (resources["Music.Waveform.Fill"] is SolidColorBrush waveBrush) waveBrush.Color = primary;
            if (resources["Accent.Active.Fill"] is SolidColorBrush activeBrush) activeBrush.Color = primary;
            if (resources["Accent.OnFill"] is SolidColorBrush onFillBrush) onFillBrush.Color = onFill;
            if (resources["Music.Ring.Fill"] is SolidColorBrush ringBrush) ringBrush.Color = secondary;
            if (resources["Accent.Active.Subtle"] is SolidColorBrush subtleBrush) subtleBrush.Color = subtle;
            if (resources["ControlCenter.Active.Border"] is SolidColorBrush ccBorderBrush) ccBorderBrush.Color = primary;
            Windows.UI.Color neutralBorder = (Windows.UI.Color)resources["Accent.Default.BorderTintColor"];
            if (resources["Music.Border"] is SolidColorBrush rimBrush) rimBrush.Color = neutralBorder;
            if (resources["Accent.Border.Tint"] is SolidColorBrush borderTintBrush) borderTintBrush.Color = neutralBorder;
            if (resources["Music.Play.Surface"] is LinearGradientBrush playBrush && playBrush.GradientStops.Count >= 2)
            {
                playBrush.GradientStops[0].Color = playStart;
                playBrush.GradientStops[1].Color = playEnd;
            }
            if (resources["SliderTrackValueFill"] is SolidColorBrush sliderTrack) sliderTrack.Color = primary;
            if (resources["SliderTrackValueFillPointerOver"] is SolidColorBrush sliderTrackHover) sliderTrackHover.Color = secondary;
            if (resources["SliderTrackValueFillPressed"] is SolidColorBrush sliderTrackPressed) sliderTrackPressed.Color = primary;
            if (resources["SliderThumbBackground"] is SolidColorBrush sliderThumb) sliderThumb.Color = primary;
            if (resources["SliderThumbBackgroundPointerOver"] is SolidColorBrush sliderThumbHover) sliderThumbHover.Color = secondary;
            if (resources["SliderThumbBackgroundPressed"] is SolidColorBrush sliderThumbPressed) sliderThumbPressed.Color = primary;
        }

        private void UpdateTaskbarWrapGridColumns()
        {
            int maxColumns = _taskbarWidthMode == TaskbarWidthMode.Wide ? 5 : 4;
            if (PinnedAppsListView.ItemsPanelRoot is ItemsWrapGrid pinGrid)
                pinGrid.MaximumRowsOrColumns = maxColumns;
            if (RunningWindowsListView.ItemsPanelRoot is ItemsWrapGrid windowGrid)
                windowGrid.MaximumRowsOrColumns = maxColumns;
            if (LauncherAppsGrid.ItemsPanelRoot is ItemsWrapGrid launcherGrid)
                launcherGrid.MaximumRowsOrColumns = maxColumns;
        }

        private void OnLauncherAppsGridLoaded(object sender, RoutedEventArgs e) => UpdateTaskbarWrapGridColumns();

        private void OnLauncherAppsGridContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (!args.InRecycleQueue) UpdateTaskbarWrapGridColumns();
        }

        internal Task PrewarmLauncherAsync() => LauncherState.LoadAsync();

        internal Task InitializeMediaAsync(CancellationToken cancellationToken) => MusicState.InitializeAsync(cancellationToken);
        internal Task InitializeTaskbarAsync(CancellationToken cancellationToken) => TaskbarState.InitializeAsync(cancellationToken);
        internal void RefreshTrayIfActivated()
        {
            if (_taskbarActivated) TrayState.Refresh();
        }

        internal void RefreshControlCenterIfActivated()
        {
            if (_controlCenterActivated) _ = ControlCenterState.RefreshAsync(CancellationToken.None);
        }

        internal void SetAvailableDisplayHeight(double pixels) => _availableDisplayPixels = pixels;
        internal void SetAvailableDisplayBounds(double widthPixels, double heightPixels)
        {
            _availableDisplayWidthPixels = widthPixels;
            _availableDisplayPixels = heightPixels;
        }

        internal void RefreshDisplayLayout(double pixels, double widthPixels = double.PositiveInfinity)
        {
            if (_isClosed || _closing) return;
            _availableDisplayPixels = pixels;
            if (double.IsFinite(widthPixels) && widthPixels > 0)
                _availableDisplayWidthPixels = widthPixels;
            if (IsPanelMode(_expandedMode))
            {
                double scale = IslandSurface.XamlRoot?.RasterizationScale ?? 1;
                _expandedWidth = IslandPrototypeGeometry.GetClampedPanelWidth(_taskbarWidthMode, _availableDisplayWidthPixels / scale);
                if (!_isTransitioning) IslandSurface.Width = Lerp(IslandPrototypeGeometry.NotchWidth, _expandedWidth, _progress);
            }
            _lastLayout = null;
            _surfaceLayoutDirty = true;
            _taskbarMeasureDirty = true;
            InvalidateTaskbarMeasure(TaskbarContent);
            InvalidateTaskbarMeasure(ControlCenterContent);
            InvalidateTaskbarMeasure(NotificationsContent);
            InvalidateTaskbarMeasure(LauncherContent);
            WindowRoot.InvalidateMeasure();
        }

        internal void ObserveClockChanges(IClockChangeSource source)
        {
            ArgumentNullException.ThrowIfNull(source);
            if (_clockChanges is not null) throw new InvalidOperationException("Clock notifications are already attached.");
            _clockChanges = source;
            source.Changed += OnSystemClockChanged;
        }

        private void OnSystemClockChanged(object? sender, EventArgs e) => ClockState.Refresh();

        private void OnVolumeMuteClick(object sender, RoutedEventArgs e)
        {
            if (!_isClosed && !_closing) AudioState.ToggleMute();
        }

        private void OnVolumeSliderValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (!_isClosed && !_closing) AudioState.SetVolumePercent(e.NewValue);
        }

        private async void OnNetworkStatusClick(object sender, RoutedEventArgs e)
        {
            if (_isClosed || _closing) return;
            try
            {
                await NetworkState.OpenSettingsAsync(CancellationToken.None);
            }
            catch (Exception failure)
            {
                // The view model reports expected adapter failures; never let an async click crash the island.
                Debug.WriteLine($"Network settings click failed: {failure.GetType().Name}.");
            }
        }

        private async void OnBatteryStatusClick(object sender, RoutedEventArgs e)
        {
            if (_isClosed || _closing) return;
            try
            {
                await PowerState.OpenSettingsAsync(CancellationToken.None);
            }
            catch (Exception failure)
            {
                // The view model reports expected adapter failures; never let an async click crash the island.
                Debug.WriteLine($"Power settings click failed: {failure.GetType().Name}.");
            }
        }

        private void OnPowerStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_isClosed || _closing) return;
            if (e.PropertyName == nameof(PowerStatusViewModel.HasBattery) || e.PropertyName == nameof(PowerStatusViewModel.PercentText))
            {
                _taskbarMeasureDirty = true;
                WindowRoot.InvalidateMeasure();
            }
        }

        private void OnClockNotificationsClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            _openedByKeyboard = IsKeyboardOrigin(sender);
            _lastTaskbarReturnTarget = TaskbarClock;
            IslandState.OpenNotifications();
        }

        private async void OnWindowsNotificationsClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed || IslandState.Mode is not (IslandMode.Taskbar or IslandMode.Notifications)) return;
            try
            {
                bool accepted = await NotificationState.OpenCalendarAndNotificationsAsync();
                if (_closing || _isClosed) return;
                if (accepted)
                {
                    // Windows owns focus, placement and Escape dismissal after the Win+N handoff.
                    _yieldingToShell = true;
                    try { IslandState.Collapse(); }
                    finally { _yieldingToShell = false; }
                }
                else if (IslandState.Mode == IslandMode.Taskbar && !NotificationState.IsBusy)
                {
                    TaskbarClock.Focus(FocusState.Keyboard);
                }
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Windows Notifications handoff failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnNotificationsGrantAccessClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try
            {
                await NotificationState.RequestAccessAsync();
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Notification access request failed: {failure.GetType().Name}.");
            }
        }

        private async void OnNotificationsClearAllClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try
            {
                if (_uiSettings.AnimationsEnabled && NotificationItemsPanel.Children.Count > 0)
                {
                    var cards = NotificationItemsPanel.Children.OfType<UIElement>().ToArray();
                    const int maxStaggerMs = 150;
                    const int animDurationMs = 160;
                    int maxDelayMs = 0;
                    for (int index = 0; index < cards.Length; index++)
                    {
                        var visual = ElementCompositionPreview.GetElementVisual(cards[index]);
                        var compositor = visual.Compositor;
                        int stagger = Math.Min(index * 25, maxStaggerMs);
                        maxDelayMs = stagger;

                        var slide = compositor.CreateScalarKeyFrameAnimation();
                        slide.InsertKeyFrame(1f, 80f, compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(1f, 1f)));
                        slide.Duration = TimeSpan.FromMilliseconds(animDurationMs);
                        slide.DelayTime = TimeSpan.FromMilliseconds(stagger);

                        var fade = compositor.CreateScalarKeyFrameAnimation();
                        fade.InsertKeyFrame(1f, 0f);
                        fade.Duration = TimeSpan.FromMilliseconds(animDurationMs);
                        fade.DelayTime = TimeSpan.FromMilliseconds(stagger);

                        visual.StartAnimation("Offset.X", slide);
                        visual.StartAnimation("Opacity", fade);
                    }
                    await Task.Delay(animDurationMs + maxDelayMs);
                    if (_closing || _isClosed) return;
                }
                await NotificationState.ClearAllNotificationsAsync();
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Notification clear-all failed: {failure.GetType().Name}.");
            }
        }

        private async void OnNotificationDismissClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed || sender is not FrameworkElement { Tag: uint id }) return;
            try
            {
                await NotificationState.DismissNotificationAsync(id);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Notification dismiss failed: {failure.GetType().Name}.");
            }
        }

        private void OnCalendarPrevMonthClick(object sender, RoutedEventArgs e)
        {
            if (!_closing && !_isClosed) CalendarState.PreviousMonth();
        }

        private void OnCalendarNextMonthClick(object sender, RoutedEventArgs e)
        {
            if (!_closing && !_isClosed) CalendarState.NextMonth();
        }

        private void OnCalendarTodayClick(object sender, RoutedEventArgs e)
        {
            if (!_closing && !_isClosed) CalendarState.GoToToday();
        }

        private void OnCalendarDayClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed || sender is not FrameworkElement { Tag: DateTime date }) return;
            CalendarState.SelectDate(date);
        }

        private void OnCalendarStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_closing || _isClosed) return;
            if (e.PropertyName == nameof(CalendarViewModel.DayHeaders))
            {
                SyncCalendarDayHeaders();
            }
            else if (e.PropertyName is nameof(CalendarViewModel.MonthYearTitle)
                or nameof(CalendarViewModel.SelectedDate)
                or nameof(CalendarViewModel.VisibleMonth)
                or nameof(CalendarViewModel.VisibleYear))
            {
                SyncCalendarDays();
                if (IslandState.Mode == IslandMode.Notifications)
                {
                    _taskbarMeasureDirty = true;
                    InvalidateTaskbarMeasure(NotificationsContent);
                    WindowRoot.InvalidateMeasure();
                }
            }
        }

        private void OnNotificationItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_closing || _isClosed) return;
            SyncNotificationItems();
            if (IslandState.Mode == IslandMode.Notifications)
            {
                _taskbarMeasureDirty = true;
                InvalidateTaskbarMeasure(NotificationsContent);
                WindowRoot.InvalidateMeasure();
            }
        }

        private void InitializeCalendarGridControls()
        {
            ResourceDictionary resources = Application.Current.Resources;
            var captionStyle = (Style)resources["Type.Caption"];
            var mutedBrush = (Brush)resources["Text.Muted"];
            var dayHeight = (double)resources["Calendar.Day.Height"];
            var pillSize = (double)resources["Calendar.Day.PillSize"];
            var pillRadius = (CornerRadius)resources["Calendar.Day.Radius"];
            var dayPadding = (Thickness)resources["Calendar.Day.Padding"];
            var buttonStyle = (Style)WindowRoot.Resources["PrototypeIconButton"];

            CalendarDayHeadersGrid.Children.Clear();
            _calendarHeaderLabels.Clear();
            for (int col = 0; col < 7; col++)
            {
                var header = new TextBlock
                {
                    Style = captionStyle,
                    Foreground = mutedBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center
                };
                Grid.SetColumn(header, col);
                CalendarDayHeadersGrid.Children.Add(header);
                _calendarHeaderLabels.Add(header);
            }

            CalendarDaysGrid.Children.Clear();
            _calendarDayButtons.Clear();
            for (int index = 0; index < CalendarService.GridCellCount; index++)
            {
                var pill = new Border
                {
                    Width = pillSize,
                    Height = pillSize,
                    CornerRadius = pillRadius,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var label = new TextBlock
                {
                    Style = captionStyle,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center
                };
                Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
                pill.Child = label;

                var button = new Button
                {
                    Style = buttonStyle,
                    Content = pill,
                    MinHeight = dayHeight,
                    Padding = dayPadding,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    UseSystemFocusVisuals = true
                };
                button.Click += OnCalendarDayClick;
                AutomationProperties.SetAutomationId(button, $"CalendarDay_{index}");
                Grid.SetRow(button, index / 7);
                Grid.SetColumn(button, index % 7);
                CalendarDaysGrid.Children.Add(button);
                _calendarDayButtons.Add(button);
            }
        }

        private void SyncCalendarDayHeaders()
        {
            IReadOnlyList<string> headers = CalendarState.DayHeaders;
            for (int col = 0; col < _calendarHeaderLabels.Count && col < headers.Count; col++)
            {
                _calendarHeaderLabels[col].Text = headers[col];
            }
        }

        private void SyncCalendarDays()
        {
            ResourceDictionary resources = Application.Current.Resources;
            var todayBrush = (Brush)resources["Accent.Active.Fill"];
            var onAccentText = (Brush)resources["Accent.OnFill"];
            var selectedBorder = (Brush)resources["Border.Subtle"];
            var selectedWash = (Brush)resources["Surface.ControlHover"];
            var primaryText = (Brush)resources["Text.Primary"];
            var mutedText = (Brush)resources["Text.Muted"];

            for (int index = 0; index < _calendarDayButtons.Count && index < CalendarState.Days.Count; index++)
            {
                CalendarDayCell cell = CalendarState.Days[index];
                Button button = _calendarDayButtons[index];
                button.Tag = cell.Date;
                if (button.Content is Border pill && pill.Child is TextBlock label)
                {
                    label.Text = cell.Day.ToString(System.Globalization.CultureInfo.CurrentCulture);
                    if (cell.IsToday)
                    {
                        pill.Background = todayBrush;
                        pill.BorderBrush = todayBrush;
                        label.Foreground = onAccentText;
                        label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    }
                    else if (cell.IsSelected)
                    {
                        pill.Background = selectedWash;
                        pill.BorderBrush = selectedBorder;
                        label.Foreground = cell.IsCurrentMonth ? primaryText : mutedText;
                        label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    }
                    else
                    {
                        pill.Background = _transparentBrush;
                        pill.BorderBrush = _transparentBrush;
                        label.Foreground = cell.IsCurrentMonth ? primaryText : mutedText;
                        label.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                    }
                }
                string accessibleDate = cell.Date.ToString("D", System.Globalization.CultureInfo.CurrentCulture);
                AutomationProperties.SetName(button, cell.IsToday ? $"{accessibleDate}, Today" : accessibleDate);
            }
        }

        private void SyncNotificationItems()
        {
            foreach (UIElement child in NotificationItemsPanel.Children)
            {
                if (child is Border border && FindChild<Button>(border) is Button existingDismiss)
                    existingDismiss.Click -= OnNotificationDismissClick;
            }
            NotificationItemsPanel.Children.Clear();
            if (NotificationState.Items.Count == 0) return;

            ResourceDictionary resources = Application.Current.Resources;
            var cardBackground = (Brush)resources["Surface.ControlHover"];
            var borderBrush = (Brush)resources["Divider.Subtle"];
            var itemPadding = (Thickness)resources["Notifications.Item.Padding"];
            var cardRadius = (CornerRadius)resources["Radius.Control"];
            var compactSpace = (double)resources["Space.Compact"];
            var microSpace = (double)resources["Space.Micro"];
            var dismissSize = (double)resources["Notifications.Dismiss.Size"];
            var controlLabelStyle = (Style)resources["Type.ControlLabel"];
            var captionStyle = (Style)resources["Type.Caption"];
            var primaryText = (Brush)resources["Text.Primary"];
            var secondaryText = (Brush)resources["Text.Secondary"];
            var mutedText = (Brush)resources["Text.Muted"];
            var iconButtonStyle = (Style)WindowRoot.Resources["PrototypeMusicIconButton"];

            foreach (UserNotificationItem item in NotificationState.Items)
            {
                var contentGrid = new Grid { ColumnSpacing = compactSpace };
                contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var textStack = new StackPanel { Spacing = microSpace };
                var metaGrid = new Grid { ColumnSpacing = compactSpace };
                metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var appLabel = new TextBlock
                {
                    Text = item.AppName,
                    Style = captionStyle,
                    Foreground = mutedText,
                    MaxLines = 1,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                var timeLabel = new TextBlock
                {
                    Text = item.TimeText,
                    Style = captionStyle,
                    Foreground = mutedText,
                    TextWrapping = TextWrapping.NoWrap,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Typography.SetNumeralAlignment(timeLabel, FontNumeralAlignment.Tabular);
                Grid.SetColumn(timeLabel, 1);
                metaGrid.Children.Add(appLabel);
                metaGrid.Children.Add(timeLabel);
                textStack.Children.Add(metaGrid);

                textStack.Children.Add(new TextBlock
                {
                    Text = item.Title,
                    Style = controlLabelStyle,
                    Foreground = primaryText,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                if (!string.IsNullOrWhiteSpace(item.Body))
                {
                    textStack.Children.Add(new TextBlock
                    {
                        Text = item.Body,
                        Style = captionStyle,
                        Foreground = secondaryText,
                        MaxLines = 2,
                        TextWrapping = TextWrapping.Wrap,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }

                var dismissButton = new Button
                {
                    Style = iconButtonStyle,
                    Width = dismissSize,
                    Height = dismissSize,
                    VerticalAlignment = VerticalAlignment.Top,
                    Tag = item.Id,
                    UseSystemFocusVisuals = true,
                    Content = new FontIcon
                    {
                        FontFamily = new FontFamily("Segoe Fluent Icons"),
                        Glyph = "\uE711",
                        FontSize = (double)resources["Type.Caption.Size"],
                        IsTextScaleFactorEnabled = false
                    }
                };
                dismissButton.Click += OnNotificationDismissClick;
                AutomationProperties.SetAutomationId(dismissButton, $"NotificationDismiss_{item.Id}");
                AutomationProperties.SetName(dismissButton, $"Dismiss notification from {item.AppName}");
                ToolTipService.SetToolTip(dismissButton, "Dismiss");
                Grid.SetColumn(dismissButton, 1);

                contentGrid.Children.Add(textStack);
                contentGrid.Children.Add(dismissButton);

                NotificationItemsPanel.Children.Add(new Border
                {
                    Background = cardBackground,
                    BorderThickness = new Thickness(0),
                    CornerRadius = cardRadius,
                    Padding = itemPadding,
                    Child = contentGrid
                });
            }
        }

        private async void OnNotificationSettingsClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try
            {
                await NotificationState.OpenSettingsAsync();
            }
            catch (Exception failure)
            {
                // The view model reports expected adapter failures; never let an async click crash the island.
                Debug.WriteLine($"Notification settings click failed: {failure.GetType().Name}.");
            }
        }

        private void OnNotificationStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_closing || _isClosed) return;
            _taskbarMeasureDirty = true;
            if (IslandState.Mode == IslandMode.Notifications)
                InvalidateTaskbarMeasure(NotificationsContent);
            WindowRoot.InvalidateMeasure();
            EvaluateAutoDismiss();
        }

        private void OnTrayStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_closing || _isClosed) return;
            if (e.PropertyName is nameof(TrayViewModel.HasItems) or nameof(TrayViewModel.HasStatus) or nameof(TrayViewModel.StatusText))
            {
                _taskbarMeasureDirty = true;
                WindowRoot.InvalidateMeasure();
                if (IslandState.Mode == IslandMode.Taskbar) UpdateDynamicTaskbarHeight();
            }
            EvaluateAutoDismiss();
        }

        private void OnTrayItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_closing || _isClosed) return;
            _taskbarMeasureDirty = true;
            WindowRoot.InvalidateMeasure();
            if (IslandState.Mode == IslandMode.Taskbar) UpdateDynamicTaskbarHeight();
        }

        private async void OnTrayItemClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed || sender is not FrameworkElement { Tag: string itemId }) return;
            try
            {
                await TrayState.InvokeItemAsync(itemId, CancellationToken.None);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Tray item click failed: {failure.GetType().Name}.");
            }
        }

        private void OnTrayOverflowClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            var menu = new MenuFlyout();
            menu.Opening += OnContextFlyoutOpening;
            menu.Closed += OnContextFlyoutClosed;
            foreach (var item in TrayState.Items)
            {
                var option = new MenuFlyoutItem { Text = item.DisplayName, Tag = item.Id };
                if (!string.IsNullOrEmpty(item.IconHash) && _trayIconCache.TryGetValue(item.IconHash, out ImageSource? cached))
                    option.Icon = new ImageIcon { Source = cached };
                else
                    option.Icon = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = item.FallbackGlyph };
                ToolTipService.SetToolTip(option, item.Tooltip);
                option.Click += OnTrayItemClick;
                menu.Items.Add(option);
            }
            if (menu.Items.Count == 0)
                menu.Items.Add(new MenuFlyoutItem { Text = "No tray items found", IsEnabled = false });
            menu.Items.Add(new MenuFlyoutSeparator());
            var refresh = new MenuFlyoutItem
            {
                Text = "Refresh tray",
                Icon = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = "\uE72C" }
            };
            refresh.Click += OnTrayRefreshClick;
            menu.Items.Add(refresh);
            var windows = new MenuFlyoutItem
            {
                Text = "Windows hidden icons (bottom)",
                Icon = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = "\uE70E" }
            };
            windows.Click += OnWindowsOverflowClick;
            menu.Items.Add(windows);
            menu.ShowAt(TrayOverflowButton);
        }

        private async void OnWindowsOverflowClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try
            {
                await TrayState.OpenWindowsOverflowAsync(CancellationToken.None);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Tray overflow click failed: {failure.GetType().Name}.");
            }
        }

        private void OnTrayRefreshClick(object sender, RoutedEventArgs e)
        {
            if (!_closing && !_isClosed) TrayState.Refresh();
        }

        private void OnTrayElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
        {
            if (args.Index < 0 || args.Index >= TrayState.Items.Count) return;
            if (args.Element is FrameworkElement root && FindNamedChild<Grid>(root, "TrayItemIconHost") is Grid host)
            {
                TrayItemViewModel item = TrayState.Items[args.Index];
                host.Resources["TrayItemVm"] = item;
                UpdateTrayItemIconHost(host, item);
            }
        }

        private TrayItemViewModel? ResolveTrayItem(Grid host)
        {
            if (host.Resources.TryGetValue("TrayItemVm", out object stored) && stored is TrayItemViewModel prepared)
                return prepared;
            if (host.DataContext is TrayItemViewModel dc)
                return dc;
            for (DependencyObject? current = VisualTreeHelper.GetParent(host);
                 current is not null;
                 current = VisualTreeHelper.GetParent(current))
            {
                if (current is Button { Tag: string itemId })
                    return TrayState.Items.FirstOrDefault(candidate => string.Equals(candidate.Id, itemId, StringComparison.Ordinal));
            }
            return null;
        }

        private void OnTrayItemIconHostLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not Grid host) return;
            if (!host.Resources.ContainsKey("TrayIconToken"))
            {
                host.Resources["TrayIconToken"] = host.RegisterPropertyChangedCallback(FrameworkElement.TagProperty,
                    (_, _) => UpdateTrayItemIconHost(host, ResolveTrayItem(host)));
            }
            UpdateTrayItemIconHost(host, ResolveTrayItem(host));
        }

        private void OnTrayItemIconHostUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is Grid host)
            {
                if (host.Resources.TryGetValue("TrayIconToken", out object token))
                {
                    host.UnregisterPropertyChangedCallback(FrameworkElement.TagProperty, (long)token);
                    host.Resources.Remove("TrayIconToken");
                }
                host.Resources.Remove("TrayItemVm");
                host.Resources.Remove("TrayAppliedHash");
            }
        }

        private void OnTrayItemIconHostDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
        {
            if (sender is Grid host)
                UpdateTrayItemIconHost(host, args.NewValue as TrayItemViewModel ?? ResolveTrayItem(host));
        }

        private async void UpdateTrayItemIconHost(Grid host, TrayItemViewModel? item)
        {
            if (host.Children.Count < 2 || host.Children[0] is not Image image || host.Children[1] is not FontIcon fallback)
                return;

            TrayItemViewModel? expectedItem = item ?? ResolveTrayItem(host);
            if (expectedItem is null) return;
            string? hash = expectedItem.IconHash;
            string appliedKey = $"{expectedItem.Id}|{hash ?? expectedItem.FallbackGlyph}";
            if (host.Resources.TryGetValue("TrayAppliedHash", out object applied) && Equals(applied, appliedKey) &&
                ((hash is not null && image.Source is not null && image.Visibility == Visibility.Visible) ||
                 (hash is null && fallback.Visibility == Visibility.Visible)))
            {
                return;
            }

            ImageSource? decoded = await TryDecodeTrayIconAsync(expectedItem);
            if (_isClosed || _closing) return;
            TrayItemViewModel? currentItem = ResolveTrayItem(host);
            if (currentItem is not null && !string.Equals(currentItem.Id, expectedItem.Id, StringComparison.Ordinal))
                return;
            if (currentItem is not null && !string.Equals(currentItem.IconHash, hash, StringComparison.Ordinal))
                return;

            if (decoded is not null)
            {
                image.Source = decoded;
                image.Visibility = Visibility.Visible;
                fallback.Visibility = Visibility.Collapsed;
            }
            else
            {
                image.Source = null;
                image.Visibility = Visibility.Collapsed;
                fallback.Glyph = expectedItem.FallbackGlyph;
                fallback.Visibility = Visibility.Visible;
            }
            host.Resources["TrayAppliedHash"] = appliedKey;
        }

        private async Task<ImageSource?> TryDecodeTrayIconAsync(TrayItemViewModel? item)
        {
            if (item is null || !item.HasIconPng || item.IconPng is null || string.IsNullOrEmpty(item.IconHash))
                return null;
            string hash = item.IconHash;
            if (_trayIconCache.TryGetValue(hash, out ImageSource? cached))
                return cached;

            try
            {
                // Bound decoded icon cache size cleanly without GC/working-set hacks (D-017).
                if (_trayIconCache.Count >= 64) _trayIconCache.Clear();
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(item.IconPng.AsBuffer());
                await stream.FlushAsync();
                stream.Seek(0);
                var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
                var pixelData = await decoder.GetPixelDataAsync(
                    Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                    Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                    new Windows.Graphics.Imaging.BitmapTransform(),
                    Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
                    Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
                byte[] bgra = pixelData.DetachPixelData();
                int width = checked((int)decoder.PixelWidth);
                int height = checked((int)decoder.PixelHeight);
                if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) return null;
                var bitmap = new WriteableBitmap(width, height);
                using (Stream pixels = bitmap.PixelBuffer.AsStream())
                    pixels.Write(bgra, 0, width * height * 4);
                bitmap.Invalidate();
                _trayIconCache[hash] = bitmap;
                return bitmap;
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Tray icon PNG decode failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
                return null;
            }
        }

        private void OnAudioStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_isClosed || _closing) return;
            if (e.PropertyName == nameof(AudioViewModel.VolumeText))
            {
                _taskbarMeasureDirty = true;
                WindowRoot.InvalidateMeasure();
            }
        }

        private void OnClockStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_isClosed || _closing) return;
            if (e.PropertyName == nameof(ClockViewModel.TimeText) || e.PropertyName == nameof(ClockViewModel.DateText))
            {
                _taskbarMeasureDirty = true;
                WindowRoot.InvalidateMeasure();
            }
        }

        private void UpdateClockActivity() => ClockState.SetActive(!_isClosed && !_closing
            && _isWindowVisible && IslandState.Mode == IslandMode.Taskbar);

        private void UpdateSystemActivity() => SystemActivityState.SetActive(!_isClosed && !_closing
            && _isWindowVisible && _isInViewport && _isExpanded && _expandedMode == IslandMode.ControlCenter);

        private Brush StatusIconBrush(bool alert) =>
            (Brush)Application.Current.Resources[alert ? "Text.Muted" : "Text.Primary"];

        private double StatusBarOpacity(bool alert) =>
            alert ? (double)Application.Current.Resources["StatusHud.Bar.MutedOpacity"] : 1.0;

        private double SliderOpacity(bool isMuted) => isMuted ? 0.45 : 1.0;

        private Visibility StatusTextVisibility(bool hasLevel) =>
            hasLevel ? Visibility.Collapsed : Visibility.Visible;

        private void OnStatusHudStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_isClosed || _closing) return;
            if (e.PropertyName == nameof(StatusHudViewModel.HasNotice))
            {
                if (StatusHudState.HasNotice)
                {
                    if (IslandState.Mode == IslandMode.Idle) IslandState.ShowStatus();
                }
                else if (IslandState.Mode == IslandMode.Status)
                {
                    IslandState.DismissStatus();
                }
            }
        }

        private void OnStatusHudClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            _openedByKeyboard = IsKeyboardOrigin(sender);
            _lastTaskbarReturnTarget = null;
            IslandState.OpenControlCenter();
            StatusHudState.Dismiss();
            StatusHudState.SetHovered(false);
        }

        private void OnSystemActivityStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_closing || _isClosed || IslandState.Mode != IslandMode.ControlCenter) return;
            if (e.PropertyName is nameof(SystemActivityViewModel.NetworkText)
                or nameof(SystemActivityViewModel.HasMemoryDetail))
            {
                _taskbarMeasureDirty = true;
                InvalidateTaskbarMeasure(ControlCenterContent);
                WindowRoot.InvalidateMeasure();
            }
        }

        private async void OnAppWindowClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
        {
            if (_allowClose) return;
            args.Cancel = true;
            await CloseAfterCleanupAsync();
        }

        private async Task CloseAfterCleanupAsync()
        {
            if (_closing) return;
            _closing = true;
            UpdateSystemActivity();
            try
            {
                try { await ShellState.DisposeAsync(); }
                finally
                {
                    try { await NotificationState.DisposeAsync(); }
                    finally
                    {
                        try { await TaskbarState.DisposeAsync(); }
                        finally { await _prepareShutdownAsync(); }
                    }
                }
            }
            finally { _allowClose = true; Close(); }
        }

        private void OnMediaStateChanged(object? sender, EventArgs e)
        {
            if (_isClosed) return;
            IslandState.UpdateMedia(MusicState.SessionId, MusicState.IsPlaying, MusicState.HasSession, MusicState.IsSessionTransitioning);
            if (IslandState.Mode == IslandMode.ControlCenter)
            {
                _taskbarMeasureDirty = true;
                InvalidateTaskbarMeasure(ControlCenterContent);
                WindowRoot.InvalidateMeasure();
            }
            _ = UpdateAlbumArtworkAsync();
            UpdateVisualTimer();
        }

        private async Task UpdateAlbumArtworkAsync()
        {
            if (_isClosed) return;
            string? targetKey = MusicState.ThumbnailKey;
            if (string.Equals(_currentArtworkKey, targetKey, StringComparison.Ordinal))
            {
                return;
            }

            _currentArtworkKey = targetKey;
            long generation = ++_artworkGeneration;
            ReadOnlyMemory<byte> payload = MusicState.ThumbnailBytes;
            if (payload.IsEmpty || string.IsNullOrEmpty(targetKey))
            {
                SetAlbumArtwork(_fallbackArtwork);
                return;
            }

            try
            {
                var bitmap = new BitmapImage
                {
                    DecodePixelWidth = (int)(double)Application.Current.Resources["Music.Artwork.DecodeWidth"]
                };
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(payload.ToArray().AsBuffer());
                if (_isClosed || generation != _artworkGeneration) return;
                stream.Seek(0);
                await bitmap.SetSourceAsync(stream);
                if (_isClosed || generation != _artworkGeneration) return;
                SetAlbumArtwork(bitmap);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Album artwork decode failed: {failure.GetType().Name}.");
                if (!_isClosed && generation == _artworkGeneration)
                {
                    SetAlbumArtwork(_fallbackArtwork);
                }
            }
        }

        private void SetAlbumArtwork(ImageSource? source)
        {
            if (source is null) return;
            if (AlbumDisc.Fill is ImageBrush brush)
            {
                brush.ImageSource = source;
            }
            else
            {
                AlbumDisc.Fill = new ImageBrush { ImageSource = source, Stretch = Stretch.UniformToFill };
            }
        }

        private void OnIslandToggleClick(object sender, RoutedEventArgs e)
        {
            _openedByKeyboard = IslandToggle.FocusState == FocusState.Keyboard;
            _lastTaskbarReturnTarget = null;
            IslandState.OpenTaskbar();
        }

        private void OnCollapseClick(object sender, RoutedEventArgs e) => IslandState.Collapse();

        private async void OnSettingsClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed || DialogOpen) return;
            bool openedByKeyboard = IsKeyboardOrigin(sender);
            _settingsDialogOpen = true;
            _autoDismissTimer.Stop();
            _taskbarMeasureDirty = true;
            UpdateDynamicTaskbarHeight();
            try
            {
                await SettingsState.InitializeAsync();
                MusicState.SetVisualizerEnabled(SettingsState.AudioReactiveWaveform);
                ApplyCustomization(new CustomizationSettings(SettingsState.AccentTheme, SettingsState.TaskbarWidth, SettingsState.AutoDismissDelayMs));
                UpdateVisualTimer();
                ResourceDictionary resources = Application.Current.Resources;
                double bodyFontSize = (double)resources["Type.Body.Size"];
                _startupToggle = new ToggleSwitch
                {
                    Header = "Start IslandTaskbar in taskbar replacement mode when I sign in",
                    FontSize = bodyFontSize,
                    OnContent = "On",
                    OffContent = "Off",
                    IsOn = SettingsState.LaunchOnLogin,
                    IsEnabled = SettingsState.CanChangeStartup,
                    UseSystemFocusVisuals = true
                };
                AutomationProperties.SetName(_startupToggle, "Start IslandTaskbar in taskbar replacement mode when I sign in");
                _startupToggle.Toggled += OnStartupToggleToggled;
                _waveformToggle = new ToggleSwitch
                {
                    Header = "Audio-reactive waveform",
                    FontSize = bodyFontSize,
                    OnContent = "On",
                    OffContent = "Off",
                    IsOn = SettingsState.AudioReactiveWaveform,
                    IsEnabled = SettingsState.CanChangeWaveform,
                    UseSystemFocusVisuals = true
                };
                AutomationProperties.SetAutomationId(_waveformToggle, "SettingsWaveformToggle");
                AutomationProperties.SetName(_waveformToggle, "Audio-reactive waveform");
                _waveformToggle.Toggled += OnWaveformToggleToggled;
                _statusToggle = new ToggleSwitch
                {
                    Header = "Show temporary status notifications on the island",
                    FontSize = bodyFontSize,
                    OnContent = "On",
                    OffContent = "Off",
                    IsOn = SettingsState.StatusPopups,
                    IsEnabled = SettingsState.CanChangeStatusPopups,
                    UseSystemFocusVisuals = true
                };
                AutomationProperties.SetAutomationId(_statusToggle, "SettingsStatusPopupsToggle");
                AutomationProperties.SetName(_statusToggle, "Show temporary status notifications on the island");
                _statusToggle.Toggled += OnStatusPopupsToggleToggled;
                _widthComboBox = new ComboBox
                {
                    Header = "Taskbar width",
                    FontSize = bodyFontSize,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    IsEnabled = SettingsState.CanChangeCustomization,
                    UseSystemFocusVisuals = true,
                    ItemsSource = new[]
                    {
                        new ComboBoxItem { Content = "Compact (420 DIP)", Tag = TaskbarWidthMode.Compact },
                        new ComboBoxItem { Content = "Wide (520 DIP)", Tag = TaskbarWidthMode.Wide }
                    },
                    SelectedIndex = SettingsState.TaskbarWidth == TaskbarWidthMode.Wide ? 1 : 0
                };
                AutomationProperties.SetAutomationId(_widthComboBox, "SettingsTaskbarWidthCombo");
                AutomationProperties.SetName(_widthComboBox, "Taskbar width");
                _widthComboBox.SelectionChanged += OnTaskbarWidthSelectionChanged;
                _dismissDelayComboBox = new ComboBox
                {
                    Header = "Auto-dismiss delay",
                    FontSize = bodyFontSize,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    IsEnabled = SettingsState.CanChangeCustomization,
                    UseSystemFocusVisuals = true,
                    ItemsSource = new[]
                    {
                        new ComboBoxItem { Content = "1.0 s", Tag = 1000 },
                        new ComboBoxItem { Content = "1.5 s", Tag = 1500 },
                        new ComboBoxItem { Content = "3.0 s", Tag = 3000 }
                    },
                    SelectedIndex = SettingsState.AutoDismissDelayMs switch
                    {
                        1000 => 0,
                        3000 => 2,
                        _ => 1
                    }
                };
                AutomationProperties.SetAutomationId(_dismissDelayComboBox, "SettingsAutoDismissDelayCombo");
                AutomationProperties.SetName(_dismissDelayComboBox, "Auto-dismiss delay");
                _dismissDelayComboBox.SelectionChanged += OnAutoDismissDelaySelectionChanged;
                _settingsStatusText = new TextBlock
                {
                    Text = SettingsState.StatusText,
                    TextWrapping = TextWrapping.Wrap,
                    Style = (Style)resources["Type.Caption"],
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)resources["Text.Secondary"]
                };
                AutomationProperties.SetLiveSetting(_settingsStatusText, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
                var sectionStyle = (Style)resources["Type.Caption"];
                var captionStyle = (Style)resources["Type.Caption"];
                var mutedBrush = (Microsoft.UI.Xaml.Media.Brush)resources["Text.Muted"];
                double standardSpace = (double)resources["Space.Standard"];
                double microSpace = (double)resources["Space.Micro"];
                double settingsMaxWidth = (double)resources["Settings.Dialog.MaxWidth"];
                double settingsMaxHeight = (double)resources["Settings.Dialog.MaxHeight"];
                TextBlock SectionHeader(string text) => new()
                {
                    Text = text,
                    Style = sectionStyle,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = mutedBrush
                };
                var contentPanel = new StackPanel
                {
                    Spacing = standardSpace,
                    MaxWidth = settingsMaxWidth,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Children =
                    {
                        new StackPanel
                        {
                            Spacing = microSpace,
                            Children =
                            {
                                SectionHeader("General"),
                                _startupToggle,
                                new TextBlock
                                {
                                    Text = "Starts at sign-in with automatic taskbar recovery. Choose Exit IslandTaskbar to restore the native taskbar.",
                                    TextWrapping = TextWrapping.Wrap,
                                    Style = captionStyle,
                                    Foreground = mutedBrush
                                }
                            }
                        },
                        new StackPanel
                        {
                            Spacing = microSpace,
                            Children =
                            {
                                SectionHeader("Appearance"),
                                _waveformToggle,
                                _widthComboBox
                            }
                        },
                        new StackPanel
                        {
                            Spacing = microSpace,
                            Children =
                            {
                                SectionHeader("Behavior"),
                                _statusToggle,
                                _dismissDelayComboBox
                            }
                        },
                        _settingsStatusText
                    }
                };
                var scrollViewer = new ScrollViewer
                {
                    Content = contentPanel,
                    MaxWidth = settingsMaxWidth,
                    MaxHeight = settingsMaxHeight,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                };
                AutomationProperties.SetAutomationId(scrollViewer, "SettingsContentScrollViewer");
                var dialog = new ContentDialog
                {
                    Title = "IslandTaskbar settings",
                    Content = scrollViewer,
                    PrimaryButtonText = "Done",
                    CloseButtonText = "Exit IslandTaskbar",
                    DefaultButton = ContentDialogButton.Primary,
                    RequestedTheme = ElementTheme.Dark,
                    XamlRoot = WindowRoot.XamlRoot
                };
                ApplyIslandDialogTheme(dialog, resources, stylePrimaryAsNeutralAccent: true);
                dialog.CloseButtonClick += OnSettingsExitClick;
                _settingsExitRequested = false;
                await dialog.ShowAsync();
                if (_settingsExitRequested && !_isClosed) await CloseAfterCleanupAsync();
            }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or System.IO.IOException)
            {
                Debug.WriteLine($"Settings could not be opened: {error.GetType().Name}: {error.Message}");
                var dialog = new ContentDialog
                {
                    Title = "Settings unavailable",
                    Content = "IslandTaskbar settings could not be opened. Try again after dismissing any other dialog.",
                    CloseButtonText = "Close",
                    RequestedTheme = ElementTheme.Dark,
                    XamlRoot = WindowRoot.XamlRoot
                };
                ApplyIslandDialogTheme(dialog, Application.Current.Resources, stylePrimaryAsNeutralAccent: false);
                try { await dialog.ShowAsync(); }
                catch (InvalidOperationException) { }
            }
            finally
            {
                if (_startupToggle is not null) _startupToggle.Toggled -= OnStartupToggleToggled;
                _startupToggle = null;
                if (_waveformToggle is not null) _waveformToggle.Toggled -= OnWaveformToggleToggled;
                _waveformToggle = null;
                if (_statusToggle is not null) _statusToggle.Toggled -= OnStatusPopupsToggleToggled;
                _statusToggle = null;
                if (_widthComboBox is not null) _widthComboBox.SelectionChanged -= OnTaskbarWidthSelectionChanged;
                _widthComboBox = null;
                if (_dismissDelayComboBox is not null) _dismissDelayComboBox.SelectionChanged -= OnAutoDismissDelaySelectionChanged;
                _dismissDelayComboBox = null;
                _settingsStatusText = null;
                _settingsDialogOpen = false;
                if (!_closing && !_isClosed)
                {
                    _taskbarMeasureDirty = true;
                    UpdateDynamicTaskbarHeight();
                    WindowRoot.InvalidateMeasure();
                    if (openedByKeyboard && IslandState.Mode == IslandMode.Taskbar)
                        SettingsButton.Focus(FocusState.Keyboard);
                    EvaluateAutoDismiss();
                }
            }
        }

        private async void OnStartupToggleToggled(object sender, RoutedEventArgs e)
        {
            if (sender is not ToggleSwitch toggle) return;
            try
            {
                toggle.IsEnabled = false;
                await SettingsState.SetLaunchOnLoginAsync(toggle.IsOn);
                toggle.IsOn = SettingsState.LaunchOnLogin;
                toggle.IsEnabled = SettingsState.CanChangeStartup;
                if (_settingsStatusText is not null) _settingsStatusText.Text = SettingsState.StatusText;
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Startup toggle failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnWaveformToggleToggled(object sender, RoutedEventArgs e)
        {
            if (sender is not ToggleSwitch toggle) return;
            try
            {
                toggle.IsEnabled = false;
                await SettingsState.SetAudioReactiveWaveformAsync(toggle.IsOn);
                toggle.IsOn = SettingsState.AudioReactiveWaveform;
                toggle.IsEnabled = SettingsState.CanChangeWaveform;
                MusicState.SetVisualizerEnabled(SettingsState.AudioReactiveWaveform);
                UpdateVisualTimer();
                if (_settingsStatusText is not null) _settingsStatusText.Text = SettingsState.StatusText;
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Waveform toggle failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnStatusPopupsToggleToggled(object sender, RoutedEventArgs e)
        {
            if (sender is not ToggleSwitch toggle) return;
            try
            {
                toggle.IsEnabled = false;
                await SettingsState.SetStatusPopupsAsync(toggle.IsOn);
                toggle.IsOn = SettingsState.StatusPopups;
                toggle.IsEnabled = SettingsState.CanChangeStatusPopups;
                StatusHudState.SetEnabled(SettingsState.StatusPopups);
                if (_settingsStatusText is not null) _settingsStatusText.Text = SettingsState.StatusText;
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Status popups toggle failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnTaskbarWidthSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox combo || combo.SelectedItem is not ComboBoxItem { Tag: TaskbarWidthMode widthMode }) return;
            try
            {
                combo.IsEnabled = false;
                await SettingsState.SetTaskbarWidthAsync(widthMode);
                combo.IsEnabled = SettingsState.CanChangeCustomization;
                ApplyCustomization(new CustomizationSettings(SettingsState.AccentTheme, SettingsState.TaskbarWidth, SettingsState.AutoDismissDelayMs));
                if (_settingsStatusText is not null) _settingsStatusText.Text = SettingsState.StatusText;
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Taskbar width selection failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnAutoDismissDelaySelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox combo || combo.SelectedItem is not ComboBoxItem { Tag: int delayMs }) return;
            try
            {
                combo.IsEnabled = false;
                await SettingsState.SetAutoDismissDelayMsAsync(delayMs);
                combo.IsEnabled = SettingsState.CanChangeCustomization;
                ApplyCustomization(new CustomizationSettings(SettingsState.AccentTheme, SettingsState.TaskbarWidth, SettingsState.AutoDismissDelayMs));
                if (_settingsStatusText is not null) _settingsStatusText.Text = SettingsState.StatusText;
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Auto-dismiss delay selection failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnMusicWaveformFlyoutToggleClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try
            {
                bool nextEnabled = !MusicState.IsVisualizerEnabled;
                await SettingsState.InitializeAsync();
                if (SettingsState.CanChangeWaveform)
                {
                    await SettingsState.SetAudioReactiveWaveformAsync(nextEnabled);
                    MusicState.SetVisualizerEnabled(SettingsState.AudioReactiveWaveform);
                }
                else
                {
                    MusicState.SetVisualizerEnabled(nextEnabled);
                }
                UpdateVisualTimer();
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Music waveform flyout toggle failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private void OnSettingsExitClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            SettingsState.RequestExit();
        }

        private void OnSettingsExitRequested(object? sender, EventArgs e)
        {
            LifecycleTrace.Write("SettingsExitRequested");
            _settingsExitRequested = true;
        }

        private void OnStartClick(object sender, RoutedEventArgs e)
        {
            _openedByKeyboard = IsKeyboardOrigin(sender);
            _lastTaskbarReturnTarget = StartButton;
            LauncherState.SetMode(searchFirst: false);
            IslandState.OpenLauncher();
        }
        private void OnSearchClick(object sender, RoutedEventArgs e)
        {
            _openedByKeyboard = IsKeyboardOrigin(sender);
            _lastTaskbarReturnTarget = SearchButton;
            LauncherState.SetMode(searchFirst: true);
            IslandState.OpenLauncher();
            FocusLauncherSearch(_openedByKeyboard ? FocusState.Keyboard : FocusState.Programmatic);
        }

        private void FocusLauncherSearch(FocusState focusState = FocusState.Programmatic) =>
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_isClosed || _closing || IslandState.Mode != IslandMode.Launcher) return;
                LauncherSearchBox.Focus(focusState);
            });

        private async Task OpenShellAsync(ShellExperience experience)
        {
            if (_closing || _isClosed || IslandState.Mode is not (IslandMode.Taskbar or IslandMode.Launcher)) return;
            bool accepted = await ShellState.OpenAsync(experience);
            if (_closing || _isClosed) return;
            if (accepted)
            {
                // Windows owns focus, placement and Escape dismissal after the handoff.
                _yieldingToShell = true;
                try { IslandState.Collapse(); }
                finally { _yieldingToShell = false; }
            }
            else if (!ShellState.IsBusy)
            {
                if (IslandState.Mode == IslandMode.Taskbar)
                    (experience == ShellExperience.Start ? StartButton : SearchButton).Focus(FocusState.Keyboard);
            }
        }

        private void OnShellStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_closing || _isClosed) return;
            _taskbarMeasureDirty = true;
            WindowRoot.InvalidateMeasure();
            EvaluateAutoDismiss();
        }

        private void UpdateLauncherScrollMode()
        {
            bool allowOuterScroll = !LauncherState.ShowStartGrid;
            LauncherScrollViewer.VerticalScrollMode = allowOuterScroll ? ScrollMode.Enabled : ScrollMode.Disabled;
            LauncherScrollViewer.VerticalScrollBarVisibility = allowOuterScroll ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            if (!allowOuterScroll)
                LauncherScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
        }

        private void OnLauncherStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_closing || _isClosed) return;
            if (e.PropertyName is nameof(LauncherViewModel.SelectedCategory))
                SyncLauncherCategoryChips();
            if (e.PropertyName is nameof(LauncherViewModel.IsSearchFirst) or nameof(LauncherViewModel.ShowStartGrid) or nameof(LauncherViewModel.ShowSearchList))
                UpdateLauncherScrollMode();
            if (e.PropertyName is nameof(LauncherViewModel.StatusText) or nameof(LauncherViewModel.HasStatus)
                or nameof(LauncherViewModel.IsLoading)
                or nameof(LauncherViewModel.IsSearchFirst) or nameof(LauncherViewModel.ShowStartGrid)
                or nameof(LauncherViewModel.ShowSearchList) or nameof(LauncherViewModel.HasPinnedQuickApps)
                or nameof(LauncherViewModel.HasSearchResults) or nameof(LauncherViewModel.HasRecentSearches)
                or nameof(LauncherViewModel.ShowRecentSearches))
            {
                _taskbarMeasureDirty = true;
                InvalidateTaskbarMeasure(LauncherContent);
                WindowRoot.InvalidateMeasure();
                if (IslandState.Mode == IslandMode.Launcher) UpdateDynamicTaskbarHeight();
            }
            EvaluateAutoDismiss();
        }

        private void OnLauncherCategoriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_closing || _isClosed) return;
            SyncLauncherCategoryChips();
            _taskbarMeasureDirty = true;
            InvalidateTaskbarMeasure(LauncherContent);
            WindowRoot.InvalidateMeasure();
            if (IslandState.Mode == IslandMode.Launcher) UpdateDynamicTaskbarHeight();
        }

        private void OnLauncherRecentSearchesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_closing || _isClosed) return;
            SyncLauncherRecentSearches();
            _taskbarMeasureDirty = true;
            InvalidateTaskbarMeasure(LauncherContent);
            WindowRoot.InvalidateMeasure();
            if (IslandState.Mode == IslandMode.Launcher) UpdateDynamicTaskbarHeight();
        }

        private void SyncLauncherCategoryChips()
        {
            ResourceDictionary resources = Application.Current.Resources;
            var selectedBackground = (Brush)resources["Accent.Active.Fill"];
            var normalBackground = (Brush)resources["Surface.ElevatedFallback"];
            var selectedBorder = (Brush)resources["Accent.Active.Fill"];
            var normalBorder = (Brush)resources["Border.Subtle"];
            var onAccentText = (Brush)resources["Accent.OnFill"];
            var normalText = (Brush)resources["Text.Secondary"];

            if (!CategoryStripMatchesAvailableCategories())
            {
                foreach (UIElement child in LauncherCategoryStrip.Children)
                {
                    if (child is Button existing)
                        existing.Click -= OnLauncherCategoryChipClick;
                }
                LauncherCategoryStrip.Children.Clear();

                var chipStyle = (Style)WindowRoot.Resources["LauncherChipButton"];
                var captionStyle = (Style)resources["Type.Caption"];
                var chipPadding = (Thickness)resources["Launcher.Chip.Padding"];
                var chipBorderThickness = (Thickness)resources["Launcher.Chip.BorderThickness"];
                var chipRadius = (CornerRadius)resources["Launcher.Chip.Radius"];

                foreach (LauncherCategory category in LauncherState.AvailableCategories)
                {
                    string label = LauncherAppCategorizer.GetDisplayName(category);
                    var pill = new Border
                    {
                        Padding = chipPadding,
                        BorderThickness = chipBorderThickness,
                        CornerRadius = chipRadius,
                        Child = new TextBlock
                        {
                            Text = label,
                            Style = captionStyle
                        }
                    };

                    var chip = new Button
                    {
                        Style = chipStyle,
                        Tag = category,
                        Content = pill
                    };
                    AutomationProperties.SetAutomationId(chip, $"LauncherCategory_{category}");
                    chip.Click += OnLauncherCategoryChipClick;
                    LauncherCategoryStrip.Children.Add(chip);
                }
            }

            foreach (UIElement child in LauncherCategoryStrip.Children)
            {
                if (child is not Button { Tag: LauncherCategory category } chip) continue;
                bool isSelected = category == LauncherState.SelectedCategory;
                string label = LauncherAppCategorizer.GetDisplayName(category);
                if (chip.Content is Border pill)
                {
                    pill.Background = isSelected ? selectedBackground : normalBackground;
                    pill.BorderBrush = isSelected ? selectedBorder : normalBorder;
                    if (pill.Child is TextBlock text)
                    {
                        text.Foreground = isSelected ? onAccentText : normalText;
                        text.FontWeight = isSelected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
                    }
                }
                AutomationProperties.SetName(chip, isSelected ? $"{label}, selected" : label);
                AutomationProperties.SetItemStatus(chip, isSelected ? "Selected" : "");
            }
        }

        private bool CategoryStripMatchesAvailableCategories()
        {
            if (LauncherCategoryStrip.Children.Count != LauncherState.AvailableCategories.Count)
                return false;
            for (int i = 0; i < LauncherState.AvailableCategories.Count; i++)
            {
                if (LauncherCategoryStrip.Children[i] is not Button { Tag: LauncherCategory existingCategory }
                    || existingCategory != LauncherState.AvailableCategories[i])
                    return false;
            }
            return true;
        }

        private void SyncLauncherRecentSearches()
        {
            foreach (UIElement child in LauncherRecentSearches.Children)
            {
                if (child is Button existing)
                    existing.Click -= OnLauncherRecentSearchChipClick;
            }
            LauncherRecentSearches.Children.Clear();

            if (LauncherState.RecentSearchChips.Count == 0) return;

            ResourceDictionary resources = Application.Current.Resources;
            var chipStyle = (Style)WindowRoot.Resources["LauncherChipButton"];
            var captionStyle = (Style)resources["Type.Caption"];
            var background = (Brush)resources["Surface.ElevatedFallback"];
            var border = (Brush)resources["Border.Subtle"];
            var text = (Brush)resources["Text.Secondary"];
            var maxWidth = (double)resources["Launcher.RecentChip.MaxWidth"];
            var chipPadding = (Thickness)resources["Launcher.Chip.Padding"];
            var chipBorderThickness = (Thickness)resources["Launcher.Chip.BorderThickness"];
            var chipRadius = (CornerRadius)resources["Launcher.Chip.Radius"];

            foreach (string term in LauncherState.RecentSearchChips)
            {
                var chip = new Button
                {
                    Style = chipStyle,
                    Tag = term,
                    Content = new Border
                    {
                        Padding = chipPadding,
                        BorderThickness = chipBorderThickness,
                        CornerRadius = chipRadius,
                        Background = background,
                        BorderBrush = border,
                        Child = new TextBlock
                        {
                            Text = term,
                            Style = captionStyle,
                            Foreground = text,
                            MaxWidth = maxWidth,
                            MaxLines = 1,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        }
                    }
                };
                AutomationProperties.SetName(chip, $"Recent search: {term}");
                ToolTipService.SetToolTip(chip, term);
                chip.Click += OnLauncherRecentSearchChipClick;
                LauncherRecentSearches.Children.Add(chip);
            }
        }

        private void OnLauncherCategoryChipClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed || sender is not FrameworkElement { Tag: LauncherCategory category }) return;
            LauncherState.SelectCategory(category);
        }

        private void OnLauncherRecentSearchChipClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed || sender is not FrameworkElement { Tag: string query }) return;
            LauncherState.ApplyRecentSearch(query);
            LauncherSearchBox.Focus(FocusState.Programmatic);
        }

        private void OnLauncherLaunchAccepted(object? sender, EventArgs e)
        {
            if (_closing || _isClosed) return;
            IslandState.Collapse();
        }

        private void OnLauncherBackClick(object sender, RoutedEventArgs e)
        {
            _openedByKeyboard = IsKeyboardOrigin(sender);
            IslandState.OpenTaskbar();
        }

        private async void OnLauncherAppTileClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_closing || _isClosed || sender is not FrameworkElement { Tag: AppPickerItemViewModel item }) return;
                await LauncherState.LaunchAppAsync(item.Candidate);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Launcher application click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnLauncherSearchResultClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_closing || _isClosed || sender is not FrameworkElement { Tag: LauncherSearchResultItemViewModel item }) return;
                await LauncherState.ActivateOrLaunchAsync(item);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Launcher search result click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnLauncherLockClick(object sender, RoutedEventArgs e) => await RunPowerActionAsync(SystemPowerAction.Lock);
        private async void OnLauncherSleepClick(object sender, RoutedEventArgs e) => await RunPowerActionAsync(SystemPowerAction.Sleep);
        private async void OnLauncherRestartClick(object sender, RoutedEventArgs e) => await RunPowerActionAsync(SystemPowerAction.Restart);
        private async void OnLauncherShutdownClick(object sender, RoutedEventArgs e) => await RunPowerActionAsync(SystemPowerAction.Shutdown);

        private async Task RunPowerActionAsync(SystemPowerAction action)
        {
            try
            {
                if (_closing || _isClosed) return;
                if (action is SystemPowerAction.Restart or SystemPowerAction.Shutdown
                    && !await ConfirmPowerActionAsync(action)) return;
                if (_closing || _isClosed) return;
                await LauncherState.ExecutePowerActionAsync(action);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Launcher power action failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async Task<bool> ConfirmPowerActionAsync(SystemPowerAction action)
        {
            string label = action == SystemPowerAction.Restart ? "Restart" : "Shut down";
            var dialog = new ContentDialog
            {
                Title = label + " this PC?",
                Content = "IslandTaskbar will ask Windows to " + label.ToLowerInvariant()
                    + ". Unsaved work may be lost.",
                PrimaryButtonText = label,
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = ElementTheme.Dark,
                XamlRoot = WindowRoot.XamlRoot
            };
            ApplyIslandDialogTheme(dialog, Application.Current.Resources, stylePrimaryAsNeutralAccent: false);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }

        private void OnOpenTaskbarClick(object sender, RoutedEventArgs e)
        {
            _openedByKeyboard = IsKeyboardOrigin(sender);
            IslandState.OpenTaskbar();
        }
        private void OnOpenControlCenterClick(object sender, RoutedEventArgs e)
        {
            _openedByKeyboard = IsKeyboardOrigin(sender);
            _lastTaskbarReturnTarget = TaskbarOpenControlCenterButton;
            IslandState.OpenControlCenter();
        }
        private void OnOpenMusicClick(object sender, RoutedEventArgs e)
        {
            _openedByKeyboard = IsKeyboardOrigin(sender);
            if (_expandedMode == IslandMode.Taskbar) _lastTaskbarReturnTarget = TaskbarOpenMusicButton;
            IslandState.OpenMusic(MusicState.HasSession);
        }

        private void OnControlCenterStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_closing || _isClosed) return;
            if (e.PropertyName is nameof(ControlCenterViewModel.HasBrightness)
                or nameof(ControlCenterViewModel.HasStatus)
                or nameof(ControlCenterViewModel.StatusText))
            {
                _taskbarMeasureDirty = true;
                InvalidateTaskbarMeasure(ControlCenterContent);
                InvalidateTaskbarMeasure(TaskbarContent);
                WindowRoot.InvalidateMeasure();
                if (e.PropertyName == nameof(ControlCenterViewModel.HasBrightness) && IslandState.Mode == IslandMode.Taskbar)
                    UpdateDynamicTaskbarHeight();
            }
            EvaluateAutoDismiss();
        }

        private Brush CardBorderBrush(bool active) =>
            (Brush)Application.Current.Resources[active ? "ControlCenter.Active.Border" : "Border.Subtle"];

        private Brush CardBackgroundBrush(bool active) =>
            (Brush)Application.Current.Resources[active ? "ControlCenter.Active.Background" : "Surface.ElevatedFallback"];

        private Brush StatusDotBrush(bool active) =>
            (Brush)Application.Current.Resources[active ? "Accent.Active.Fill" : "Text.Muted"];

        private async void OnControlCenterWifiClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try { await ControlCenterState.ToggleWifiOrOpenSettingsAsync(CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Control Center Wi-Fi click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnControlCenterWifiSettingsClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try { await ControlCenterState.OpenSettingsAsync(ControlCenterTarget.WifiSettings, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Control Center Wi-Fi settings click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnControlCenterBluetoothClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try { await ControlCenterState.ToggleBluetoothOrOpenSettingsAsync(CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Control Center Bluetooth click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnControlCenterBluetoothSettingsClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try { await ControlCenterState.OpenSettingsAsync(ControlCenterTarget.BluetoothSettings, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Control Center Bluetooth settings click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnControlCenterDisplaySettingsClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try { await ControlCenterState.OpenSettingsAsync(ControlCenterTarget.DisplaySettings, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Control Center display settings click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnControlCenterNightLightClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try { await ControlCenterState.OpenSettingsAsync(ControlCenterTarget.NightLightSettings, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Control Center night light click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnControlCenterPowerSettingsClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try { await ControlCenterState.OpenSettingsAsync(ControlCenterTarget.PowerSettings, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Control Center power settings click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnControlCenterSoundSettingsClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try { await ControlCenterState.OpenSettingsAsync(ControlCenterTarget.SoundSettings, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Control Center sound settings click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnControlCenterEnergySaverClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try { await ControlCenterState.OpenSettingsAsync(ControlCenterTarget.BatterySaverSettings, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Control Center energy saver click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnControlCenterAirplaneModeClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try { await ControlCenterState.OpenSettingsAsync(ControlCenterTarget.AirplaneModeSettings, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Control Center airplane mode click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnControlCenterHotspotClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try { await ControlCenterState.OpenSettingsAsync(ControlCenterTarget.HotspotSettings, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Control Center hotspot click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnControlCenterDoNotDisturbClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try { await ControlCenterState.OpenSettingsAsync(ControlCenterTarget.FocusSettings, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Control Center Do Not Disturb click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnControlCenterCastClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed || IslandState.Mode != IslandMode.ControlCenter) return;
            try
            {
                bool accepted = await ControlCenterState.OpenCastAsync(CancellationToken.None);
                if (_closing || _isClosed) return;
                if (accepted)
                {
                    _yieldingToShell = true;
                    try { IslandState.Collapse(); }
                    finally { _yieldingToShell = false; }
                }
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Control Center Cast click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnControlCenterProjectClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed || IslandState.Mode != IslandMode.ControlCenter) return;
            try
            {
                bool accepted = await ControlCenterState.OpenProjectAsync(CancellationToken.None);
                if (_closing || _isClosed) return;
                if (accepted)
                {
                    _yieldingToShell = true;
                    try { IslandState.Collapse(); }
                    finally { _yieldingToShell = false; }
                }
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Control Center Project click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private void OnBrightnessSliderValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (!_isClosed && !_closing) ControlCenterState.SetBrightness(e.NewValue);
        }

        private async void OnControlCenterQuickSettingsClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed || IslandState.Mode != IslandMode.ControlCenter) return;
            try
            {
                bool accepted = await ControlCenterState.OpenQuickSettingsAsync(CancellationToken.None);
                if (_closing || _isClosed) return;
                if (accepted)
                {
                    _yieldingToShell = true;
                    try { IslandState.Collapse(); }
                    finally { _yieldingToShell = false; }
                }
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Control Center quick settings click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }
        private void OnContextFlyoutOpening(object? sender, object e)
        {
            _isContextMenuOpen = true;
            _autoDismissTimer.Stop();
        }
        private void OnContextFlyoutClosed(object? sender, object e)
        {
            _isContextMenuOpen = false;
            EvaluateAutoDismiss();
        }

        private async void OnWindowFlyoutOpening(object? sender, object e)
        {
            try
            {
                OnContextFlyoutOpening(sender, e);
                if (sender is MenuFlyout flyout
                    && flyout.Items.OfType<MenuFlyoutItem>()
                        .FirstOrDefault(item => string.Equals(item.Name, "PinWindowMenuItem", StringComparison.Ordinal))
                        is { Tag: RunningWindowItemViewModel window } action)
                {
                    action.IsEnabled = false;
                    action.Text = "Checking application…";
                    action.Visibility = Visibility.Visible;
                    bool canPin = await TaskbarState.CanPinWindowAsync(window);
                    if (_isClosed || _closing) return;
                    action.IsEnabled = canPin;
                    action.Text = canPin ? "Pin application" : "Pinning unavailable for this window";
                }
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Window flyout opening failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private void OnModeChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_isClosed || e.PropertyName != nameof(IslandViewModel.Mode)) return;
            _taskbarMeasureDirty = true;
            if (IslandState.Mode != IslandMode.Idle)
            {
                _expandedMode = IslandState.Mode;
                double scale = IslandSurface.XamlRoot?.RasterizationScale ?? 1;
                _expandedWidth = IslandState.Mode switch
                {
                    IslandMode.Status => IslandPrototypeGeometry.StatusWidth,
                    _ when IsPanelMode(_expandedMode) => IslandPrototypeGeometry.GetClampedPanelWidth(
                        _taskbarWidthMode, _availableDisplayWidthPixels / scale),
                    _ => IslandPrototypeGeometry.ExpandedWidth
                };
                _expandedHeight = _expandedMode switch
                {
                    IslandMode.Status => IslandPrototypeGeometry.StatusHeight,
                    IslandMode.Taskbar => CalculateTaskbarHeight(),
                    IslandMode.ControlCenter => CalculateControlCenterHeight(),
                    IslandMode.Notifications => CalculateNotificationsHeight(),
                    IslandMode.Launcher => CalculateLauncherHeight(),
                    _ => IslandPrototypeGeometry.ExpandedHeight
                };
            }
            if (IslandState.Mode != IslandMode.Taskbar)
            {
                ShellState.CancelPending();
                TaskbarState.ClearStatus();
            }
            if (IslandState.Mode is not (IslandMode.Taskbar or IslandMode.Notifications))
            {
                NotificationState.CancelPending();
            }
            if (SupportsDismissal(IslandState.Mode))
            {
                _autoDismissTimer.Interval = GetAutoDismissInterval(IslandState.Mode);
                _wasMouseDown = false;
                _outsideClickTimer.Start();
                if (IslandState.Mode == IslandMode.Taskbar)
                {
                    _taskbarActivated = true;
                    TrayState.Refresh();
                    if (!_controlCenterActivated)
                    {
                        _controlCenterActivated = true;
                        _ = ControlCenterState.RefreshAsync(CancellationToken.None);
                    }
                }
                else if (IslandState.Mode == IslandMode.ControlCenter)
                {
                    _controlCenterActivated = true;
                    _ = ControlCenterState.RefreshAsync(CancellationToken.None);
                }
                else if (IslandState.Mode == IslandMode.Notifications)
                {
                    CalendarState.GoToToday();
                    SyncCalendarDayHeaders();
                    SyncCalendarDays();
                    SyncNotificationItems();
                    _ = NotificationState.RefreshFeedAsync(CancellationToken.None);
                }
                else if (IslandState.Mode == IslandMode.Launcher)
                {
                    UpdateLauncherScrollMode();
                    UpdateTaskbarWrapGridColumns();
                    DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, UpdateTaskbarWrapGridColumns);
                    _ = LauncherState.LoadAsync();
                }
            }
            else
            {
                _autoDismissTimer.Stop();
                _autoDismissTimer.Interval = GetAutoDismissInterval(IslandState.Mode);
                _outsideClickTimer.Stop();
                _isPointerPressedInside = false;
                _hasKeyboardFocusInside = false;
                _openedByKeyboard = false;
                _lastTaskbarReturnTarget = null;
                _wasMouseDown = false;
            }
            if (IslandState.Mode != IslandMode.Status)
                StatusHudState.SetHovered(false);
            SetExpanded(IslandState.Mode != IslandMode.Idle);
            ApplyProgress(_progress);
            UpdateClockActivity();
            UpdateSystemActivity();
            if (IslandState.Mode != IslandMode.Idle && !_isTransitioning && ShouldAutoFocusExpanded)
            {
                FocusExpandedContent();
            }
            UpdateVisualTimer();
            EvaluateAutoDismiss();
        }

        private async void OnWindowRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.F4
                || (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) & Windows.UI.Core.CoreVirtualKeyStates.Down) == 0)
            {
                return;
            }

            e.Handled = true;
            if (_closing || _isClosed) return;
            LifecycleTrace.Write("Alt+F4");

            try
            {
                await CloseAfterCleanupAsync();
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Alt+F4 shutdown failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private void OnPrototypeKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (!_isExpanded || DialogOpen) return;
            if (e.Key == VirtualKey.Escape)
            {
                if (IslandState.Mode == IslandMode.Status) StatusHudState.Dismiss();
                IslandState.Collapse();
                e.Handled = true;
                return;
            }
            bool isAltDown = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
            if ((e.Key == VirtualKey.GoBack || (isAltDown && e.Key == VirtualKey.Left))
                && IslandState.Mode is IslandMode.ControlCenter or IslandMode.Notifications or IslandMode.Launcher or IslandMode.Music)
            {
                _openedByKeyboard = true;
                IslandState.OpenTaskbar();
                e.Handled = true;
            }
        }

        private void SetExpanded(bool expanded)
        {
            IslandToggle.IsHitTestVisible = !expanded;
            IslandToggle.IsTabStop = !expanded;
            ToolTipService.SetToolTip(IslandToggle, expanded ? null : "Expand IslandTaskbar");
            ExpandedContent.IsHitTestVisible = expanded && _expandedMode == IslandMode.Music;
            TaskbarContent.IsHitTestVisible = expanded && _expandedMode == IslandMode.Taskbar;
            ControlCenterContent.IsHitTestVisible = expanded && _expandedMode == IslandMode.ControlCenter;
            NotificationsContent.IsHitTestVisible = expanded && _expandedMode == IslandMode.Notifications;
            LauncherContent.IsHitTestVisible = expanded && _expandedMode == IslandMode.Launcher;
            StatusHudContent.IsHitTestVisible = expanded && _expandedMode == IslandMode.Status;
            // A panel/Music change keeps the envelope expanded, but still changes its input owner.
            if (_isExpanded == expanded) return;
            _isExpanded = expanded;
            if (!expanded && !ShellState.IsBusy && !NotificationState.IsBusy && !ControlCenterState.IsBusy
                && !_yieldingToShell && _expandedMode != IslandMode.Status)
            {
                IslandToggle.Focus(FocusState.Programmatic);
            }

            if (_useOpaqueAppearance || !_uiSettings.AnimationsEnabled)
            {
                _isTransitioning = false;
                ApplyProgress(_isExpanded ? 1 : 0);
                if (ShouldAutoFocusExpanded && _isExpanded && IslandToggle.FocusState != FocusState.Unfocused)
                {
                    FocusExpandedContent();
                }
                UpdateVisualTimer();
                return;
            }

            // Reverse from the current geometry rather than jumping to a previous endpoint.
            _transitionStart = _progress;
            _isTransitioning = true;
            _transitionClock.Restart();
            UpdateVisualTimer();
        }

        private void OnTransitionTick(object? sender, object e)
        {
            if (_isTransitioning)
            {
                double target = _isExpanded ? 1 : 0;
                double distance = Math.Abs(target - _transitionStart);
                double time = distance == 0 ? 1 : Math.Min(1,
                    _transitionClock.Elapsed.TotalMilliseconds / (_durationMilliseconds * distance));
                double eased = _isExpanded ? 1 - Math.Pow(1 - time, 3) : Math.Pow(time, 3);
                ApplyProgress(_transitionStart + (target - _transitionStart) * eased);
                if (time >= 1)
                {
                    _isTransitioning = false;
                    _transitionClock.Stop();
                    if (ShouldAutoFocusExpanded)
                    {
                        if (IslandToggle.FocusState != FocusState.Unfocused || IsPanelMode(_expandedMode))
                        {
                            FocusExpandedContent();
                        }
                    }
                }
            }

            UpdateVisualTimer();
        }

        private async void OnMusicSourceClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed) return;
            try
            {
                var running = await TaskbarState.GetLiveWindowsAsync(forceRefresh: TaskbarState.Windows.Count == 0, CancellationToken.None);
                var match = TaskbarViewModel.FindPlayingSourceWindow(running, MusicState.TrackTitle, MusicState.SourceAppId);
                if (match is null)
                {
                    running = await TaskbarState.GetLiveWindowsAsync(forceRefresh: true, CancellationToken.None);
                    match = TaskbarViewModel.FindPlayingSourceWindow(running, MusicState.TrackTitle, MusicState.SourceAppId);
                }
                if (match is null)
                {
                    Debug.WriteLine($"Music source jump: no window matched (title='{MusicState.TrackTitle}', appId='{MusicState.SourceAppId}', windows={running.Count}).");
                    return;
                }
                bool switched = await TaskbarState.ActivateWindowByIdAsync(match.Id, CancellationToken.None);
                if (switched && !_closing && !_isClosed && IslandState.Mode == IslandMode.Music)
                    IslandState.Collapse();
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Music source click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnPlayPauseClick(object sender, RoutedEventArgs e)
        {
            try { await MusicState.ExecuteAsync(MediaCommand.TogglePlayback, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Play/pause click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnPreviousClick(object sender, RoutedEventArgs e)
        {
            try { await MusicState.ExecuteAsync(MediaCommand.Previous, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Previous click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private async void OnNextClick(object sender, RoutedEventArgs e)
        {
            try { await MusicState.ExecuteAsync(MediaCommand.Next, CancellationToken.None); }
            catch (Exception failure) { Debug.WriteLine($"Next click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }

        private void PrepareMusicMotion()
        {
            if (_motionPrepared) return;
            var album = ElementCompositionPreview.GetElementVisual(AlbumDisc);
            album.CenterPoint = new Vector3((float)AlbumDisc.Width / 2, (float)AlbumDisc.Height / 2, 0);
            StartLoop(album, "RotationAngleInDegrees", 0, 360, _rotationSeconds, false);
            // Keep the decorative ring static and understated so album artwork and real waveform lead.
            ApplyIdleWaveform();
            _motionPrepared = true;
            _musicMotionActive = null;
        }

        private void OnWaveformLevelsChanged(object? sender, EventArgs e)
        {
            if (_isClosed || _closing) return;
            ApplyWaveformLevels();
        }

        private void ApplyIdleWaveform()
        {
            IllustrativeWaveform.Opacity = MusicState.IsPlaying ? 1.0 : 0.35;
            for (int index = 0; index < _waveBars.Count; index++)
            {
                var bar = (FrameworkElement)_waveBars[index];
                var visual = ElementCompositionPreview.GetElementVisual(bar);
                visual.CenterPoint = new Vector3((float)bar.Width / 2f, (float)bar.Height / 2f, 0f);
                visual.Scale = new Vector3(1f, IdleWaveBarScale, 1f);
            }
        }

        private void ApplyWaveformLevels()
        {
            if (!ShouldCaptureWaveform)
            {
                ApplyIdleWaveform();
                return;
            }

            MusicState.CopyBandLevels(_waveLevels);
            int count = Math.Min(_waveBars.Count, _waveLevels.Length);
            for (int index = 0; index < count; index++)
            {
                var bar = (FrameworkElement)_waveBars[index];
                var visual = ElementCompositionPreview.GetElementVisual(bar);
                visual.CenterPoint = new Vector3((float)bar.Width / 2f, (float)bar.Height / 2f, 0f);
                float level = Math.Clamp(_waveLevels[index], 0f, 1f);
                float scaleY = IdleWaveBarScale + level * (1f - IdleWaveBarScale);
                visual.Scale = new Vector3(1f, scaleY, 1f);
            }
        }

        private void StartLoop(Visual visual, string property, float from, float to,
            double seconds, bool alternate)
        {
            var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
            var easing = visual.Compositor.CreateLinearEasingFunction();
            animation.InsertKeyFrame(0, from);
            animation.InsertKeyFrame(1, to, easing);
            animation.Duration = TimeSpan.FromSeconds(seconds);
            animation.IterationBehavior = AnimationIterationBehavior.Forever;
            animation.Direction = alternate ? AnimationDirection.Alternate : AnimationDirection.Normal;
            visual.StartAnimation(property, animation);
            _compositionLoops.Add((visual, property));
            _animationResources.Add(animation);
            _animationResources.Add(easing);
        }

        private bool ShouldAnimateMusic => _isExpanded && IslandState.Mode == IslandMode.Music && MusicState.IsPlaying
            && _isWindowVisible && _isInViewport && !_useOpaqueAppearance && _uiSettings.AnimationsEnabled;

        private bool ShouldCaptureWaveform => !_isClosed && !_closing && _isWindowVisible && _isInViewport
            && _isExpanded && _expandedMode == IslandMode.Music && MusicState.IsVisualizerEnabled
            && !_useOpaqueAppearance && _uiSettings.AnimationsEnabled;

        private void OnPrototypeVisibilityChanged(object sender, WindowVisibilityChangedEventArgs e)
        {
            _isWindowVisible = e.Visible;
            UpdateClockActivity();
            UpdateSystemActivity();
            UpdateVisualTimer();
        }

        private void OnEffectiveViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs e)
        {
            bool inViewport = e.EffectiveViewport.Width > 0 && e.EffectiveViewport.Height > 0;
            if (_isInViewport == inViewport) return;
            _isInViewport = inViewport;
            UpdateSystemActivity();
            UpdateVisualTimer();
        }

        private void UpdateVisualTimer()
        {
            bool animateMusic = ShouldAnimateMusic;
            if (_motionPrepared && _musicMotionActive != animateMusic)
            {
                foreach (var loop in _compositionLoops)
                {
                    var controller = loop.Visual.TryGetAnimationController(loop.Property);
                    if (animateMusic) controller?.Resume(); else controller?.Pause();
                }
                _musicMotionActive = animateMusic;
            }

            bool captureWaveform = ShouldCaptureWaveform;
            MusicState.SetVisualizerSurfaceActive(captureWaveform);
            IllustrativeWaveform.Opacity = MusicState.IsPlaying ? 1.0 : 0.35;
            if (!captureWaveform) ApplyIdleWaveform();

            // Continuous music motion runs on composition; the UI timer serves geometry transitions only.
            if (!_isClosed && _isWindowVisible && _isInViewport && _isTransitioning)
            {
                if (_isTransitioning && !_transitionClock.IsRunning)
                {
                    _transitionClock.Start();
                }
                _transitionTimer.Start();
            }
            else
            {
                _transitionTimer.Stop();
                _transitionClock.Stop();
            }
        }

        private void ApplyProgress(double progress)
        {
            _surfaceLayoutDirty = true;
            _progress = progress;
            IslandSurface.Width = Lerp(IslandPrototypeGeometry.NotchWidth, _expandedWidth, progress);
            IslandSurface.Height = Lerp(IslandPrototypeGeometry.NotchHeight, _expandedHeight, progress);
            bool isStatusPill = _expandedMode == IslandMode.Status;
            IslandSurface.Margin = isStatusPill
                ? new Thickness(0, _statusTopMargin * progress, 0, 0)
                : new Thickness(0, 0, 0, 0);
            IdleSurface.Opacity = 1 - progress;
            MusicSurface.Opacity = progress;
            MusicSurface.Visibility = progress > 0 ? Visibility.Visible : Visibility.Collapsed;
            MusicSurfaceRim.Opacity = progress;
            MusicSurfaceRim.Visibility = MusicSurface.Visibility;
            IslandToggle.CornerRadius = (CornerRadius)Application.Current.Resources["Radius.Notch"];
            double targetRadius = isStatusPill ? _statusRadius : _expandedRadius;
            double currentRadius = Lerp(_notchRadius, targetRadius, progress);
            _surfaceOutline = progress > 0
                ? (isStatusPill
                    ? IslandSurfaceOutline.CreatePill(IslandSurface.Width, IslandSurface.Height, currentRadius)
                    : IslandSurfaceOutline.Create(IslandSurface.Width, IslandSurface.Height,
                        IslandPrototypeGeometry.ShoulderInset * progress, currentRadius))
                : null;
            if (_surfaceOutline is not null)
            {
                UpdateSurfaceGeometry(MusicSurface, _surfaceOutline, 0, true);
                // Status pill renders as a detached closed border; notch-attached panels omit the top y=0 edge.
                UpdateSurfaceGeometry(MusicSurfaceRim, _surfaceOutline, isStatusPill ? 0 : 1, isStatusPill);
            }
            // Fade the whole idle button, including any pointer-over wash retained after the click.
            IslandToggle.Opacity = 1 - Math.Min(1, progress * 3);
            NotchIcon.Visibility = progress >= 1 ? Visibility.Collapsed : Visibility.Visible;
            ExpandedContent.Opacity = Math.Max(0, (progress - 0.4) / 0.6);
            ExpandedContent.Visibility = progress > 0.4 && _expandedMode == IslandMode.Music ? Visibility.Visible : Visibility.Collapsed;
            TaskbarContent.Opacity = ExpandedContent.Opacity;
            TaskbarContent.Visibility = progress > 0.4 && _expandedMode == IslandMode.Taskbar ? Visibility.Visible : Visibility.Collapsed;
            TaskbarScrollViewer.Visibility = TaskbarContent.Visibility;
            ControlCenterContent.Opacity = ExpandedContent.Opacity;
            ControlCenterContent.Visibility = progress > 0.4 && _expandedMode == IslandMode.ControlCenter ? Visibility.Visible : Visibility.Collapsed;
            ControlCenterScrollViewer.Visibility = ControlCenterContent.Visibility;
            NotificationsContent.Opacity = ExpandedContent.Opacity;
            NotificationsContent.Visibility = progress > 0.4 && _expandedMode == IslandMode.Notifications ? Visibility.Visible : Visibility.Collapsed;
            NotificationsScrollViewer.Visibility = NotificationsContent.Visibility;
            LauncherContent.Opacity = ExpandedContent.Opacity;
            LauncherContent.Visibility = progress > 0.4 && _expandedMode == IslandMode.Launcher ? Visibility.Visible : Visibility.Collapsed;
            LauncherScrollViewer.Visibility = LauncherContent.Visibility;
            StatusHudContent.Opacity = ExpandedContent.Opacity;
            StatusHudContent.Visibility = progress > 0.4 && _expandedMode == IslandMode.Status ? Visibility.Visible : Visibility.Collapsed;
            // Layout animation is deliberate: layout and native hit testing must use the same geometry.
            // LayoutUpdated reports after width, height, position and radii have all been applied.
        }

        private static void UpdateSurfaceGeometry(Microsoft.UI.Xaml.Shapes.Path surface,
            IReadOnlyList<IslandSurfacePoint> outline, int firstPoint, bool isClosed)
        {
            // US-028: retain the native geometry graph across animation frames instead of
            // allocating another figure and its LineSegments for each sampled outline.
            if (surface.Data is not PathGeometry geometry)
            {
                geometry = new PathGeometry { FillRule = FillRule.Nonzero };
                geometry.Figures.Add(new PathFigure { IsClosed = isClosed });
                surface.Data = geometry;
            }
            PathFigure figure = geometry.Figures[0];
            figure.IsClosed = isClosed;
            figure.StartPoint = new Point(outline[firstPoint].X, outline[firstPoint].Y);
            int segmentCount = outline.Count - 1;
            for (int index = 0; index < segmentCount; index++)
            {
                IslandSurfacePoint point = outline[(firstPoint + index + 1) % outline.Count];
                var endpoint = new Point(point.X, point.Y);
                if (index == figure.Segments.Count)
                    figure.Segments.Add(new LineSegment { Point = endpoint });
                else
                    ((LineSegment)figure.Segments[index]).Point = endpoint;
            }
            while (figure.Segments.Count > segmentCount)
                figure.Segments.RemoveAt(figure.Segments.Count - 1);
        }

        private static double Lerp(double from, double to, double progress) => from + (to - from) * progress;

        private void OnSurfaceLoaded(object sender, RoutedEventArgs e)
        {
            _isWindowVisible = Visible;
            UpdateClockActivity();
            UpdateSystemActivity();
            if (_observedXamlRoot is null && IslandSurface.XamlRoot is XamlRoot root)
            {
                _observedXamlRoot = root;
                root.Changed += OnXamlRootChanged;
            }
            _surfaceLayoutDirty = true;
            PrepareMusicMotion();
            ReportSurfaceLayout();
            UpdateVisualTimer();
        }

        private void OnSurfaceLayoutUpdated(object? sender, object e)
        {
            if (_taskbarMeasureDirty && (TaskbarContent.Visibility == Visibility.Visible
                || ControlCenterContent.Visibility == Visibility.Visible
                || NotificationsContent.Visibility == Visibility.Visible
                || LauncherContent.Visibility == Visibility.Visible)) UpdateDynamicTaskbarHeight();
            if (_surfaceProbeEnabled && TaskbarContent.Visibility == Visibility.Visible && TaskbarClock.XamlRoot is not null)
            {
                object Bounds(FrameworkElement element)
                {
                    Point position = element.TransformToVisual(WindowRoot).TransformPoint(new Point(0, 0));
                    return new { X = position.X, Y = position.Y, Width = element.ActualWidth, Height = element.ActualHeight };
                }
                // The text peer intentionally exposes a single complete accessible value. Opt-in
                // layout evidence observes both rendered lines without changing that public UIA tree.
                AutomationProperties.SetItemStatus(TaskbarClock, JsonSerializer.Serialize(new
                {
                    ProcessId = Environment.ProcessId, Scale = TaskbarClock.XamlRoot.RasterizationScale,
                    Clock = Bounds(TaskbarClock), Time = Bounds(ClockTimeText), Date = Bounds(ClockDateText),
                    TimeTrimmed = ClockTimeText.IsTextTrimmed, DateTrimmed = ClockDateText.IsTextTrimmed,
                }));
                if (PinnedAppsListView.ItemsPanelRoot is ItemsWrapGrid pinGrid)
                {
                    AutomationProperties.SetItemStatus(PinnedAppsListView, JsonSerializer.Serialize(new
                    {
                        ProcessId = Environment.ProcessId, Scale = TaskbarClock.XamlRoot.RasterizationScale,
                        TextScaleFactor = _uiSettings.TextScaleFactor, pinGrid.ItemHeight,
                        MinimumRowHeight = (double)Application.Current.Resources["Taskbar.Row.Height"],
                    }));
                }
            }
            ReportSurfaceLayout();
        }
        private void OnRootSizeChanged(object sender, SizeChangedEventArgs e) { _surfaceLayoutDirty = true; }
        private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs e) { _surfaceLayoutDirty = true; _taskbarMeasureDirty = true; }

        private void ReportSurfaceLayout()
        {
            if (!_surfaceLayoutDirty || _isClosed || IslandSurface is null || IslandSurface.XamlRoot is null
                || IslandSurface.ActualWidth <= 0 || IslandSurface.ActualHeight <= 0)
            {
                return;
            }
            _surfaceLayoutDirty = false;

            Point position = IslandSurface.TransformToVisual(WindowRoot).TransformPoint(new Point(0, 0));
            bool isStatusPill = _expandedMode == IslandMode.Status;
            double targetRadius = isStatusPill ? _statusRadius : _expandedRadius;
            double currentRadius = Lerp(_notchRadius, targetRadius, _progress);
            double upperRadius = isStatusPill ? currentRadius : 0;
            double? requestedHostWidth = IsPanelMode(_expandedMode)
                ? Math.Max(IslandPrototypeGeometry.HostWidth, _expandedWidth + IslandPrototypeGeometry.TaskbarPanelHostMargin)
                : null;
            var layout = new IslandSurfaceLayoutEventArgs(position.X, position.Y,
                IslandSurface.ActualWidth, IslandSurface.ActualHeight, currentRadius,
                IslandSurface.XamlRoot.RasterizationScale, upperRadius, _surfaceOutline,
                IsPanelMode(_expandedMode) ? Math.Max(IslandSurface.ActualHeight, _expandedHeight) : null,
                WindowRoot.ActualWidth,
                requestedHostWidth);
            if (_lastLayout is not null && layout.Left == _lastLayout.Left && layout.Top == _lastLayout.Top
                && layout.Width == _lastLayout.Width && layout.Height == _lastLayout.Height
                && layout.UpperCornerRadius == _lastLayout.UpperCornerRadius
                && layout.LowerCornerRadius == _lastLayout.LowerCornerRadius
                && layout.RasterizationScale == _lastLayout.RasterizationScale
                && layout.HostHeight == _lastLayout.HostHeight
                && layout.MeasuredHostWidth == _lastLayout.MeasuredHostWidth
                && layout.RequestedHostWidth == _lastLayout.RequestedHostWidth
                && ReferenceEquals(layout.Outline, _lastLayout.Outline))
            {
                return;
            }

            _lastLayout = layout;
            if (_surfaceProbeEnabled)
            {
                // Opt-in verification only: expose measured outer layout through an existing UIA peer.
                // This does not infer dimensions from the inner button or change layout/input geometry.
                AutomationProperties.SetItemStatus(IslandToggle, JsonSerializer.Serialize(new
                {
                    ProcessId = Environment.ProcessId, Sequence = ++_surfaceProbeSequence,
                    Mode = _isExpanded ? _expandedMode.ToString() : "Idle", Progress = _progress,
                    layout.Left, layout.Top, layout.Width, layout.Height, layout.RasterizationScale,
                    layout.LowerCornerRadius, layout.UpperCornerRadius, layout.Outline, layout.HostHeight,
                }));
            }
            SurfaceLayoutChanged?.Invoke(this, layout);
        }

        private void OnAnimationsEnabledChanged(UISettings sender, object args)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_isClosed && !_uiSettings.AnimationsEnabled)
                {
                    _isTransitioning = false;
                    _transitionClock.Stop();
                    ApplyProgress(_isExpanded ? 1 : 0);
                    if (_isExpanded && IslandToggle.FocusState != FocusState.Unfocused)
                    {
                        FocusExpandedContent();
                    }
                }
                if (!_isClosed)
                {
                    UpdateVisualTimer();
                }
            });
        }

        private void OnTextScaleFactorChanged(UISettings sender, object args)
        {
            // Let WinUI apply its automatic text scaling before remeasuring the taskbar.
            if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_isClosed || _closing) return;
                double nextScale = _uiSettings.TextScaleFactor;
                if (nextScale == _textScaleFactor) return;
                _textScaleFactor = nextScale;
                _taskbarMeasureDirty = true;
                InvalidateTaskbarMeasure(TaskbarContent);
                InvalidateTaskbarMeasure(ControlCenterContent);
                InvalidateTaskbarMeasure(NotificationsContent);
                InvalidateTaskbarMeasure(LauncherContent);
                WindowRoot.InvalidateMeasure();
            }))
            {
                // The dispatcher can reject work during shutdown; never touch XAML on this thread.
                Debug.WriteLine("Text-scale layout refresh rejected by the window dispatcher.");
            }
        }

        private static void InvalidateTaskbarMeasure(UIElement element)
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
            {
                if (VisualTreeHelper.GetChild(element, index) is UIElement child) InvalidateTaskbarMeasure(child);
            }
            element.InvalidateMeasure();
        }

        private void OnPrototypeClosed(object sender, WindowEventArgs args)
        {
            _isClosed = true;
            _appearanceCoordinator?.Dispose();
            _appearanceCoordinator = null;
            AppWindow.Closing -= OnAppWindowClosing;
            StatusHudState.PropertyChanged -= OnStatusHudStateChanged;
            StatusHudState.Dispose();
            AudioState.PropertyChanged -= OnAudioStateChanged;
            AudioState.Dispose();
            ClockState.PropertyChanged -= OnClockStateChanged;
            ClockState.Dispose();
            NetworkState.Dispose();
            PowerState.PropertyChanged -= OnPowerStateChanged;
            PowerState.Dispose();
            NotificationState.PropertyChanged -= OnNotificationStateChanged;
            NotificationState.Items.CollectionChanged -= OnNotificationItemsChanged;
            _ = NotificationState.DisposeAsync();
            CalendarState.PropertyChanged -= OnCalendarStateChanged;
            CalendarState.Dispose();
            foreach (Button dayButton in _calendarDayButtons) dayButton.Click -= OnCalendarDayClick;
            _calendarDayButtons.Clear();
            _calendarHeaderLabels.Clear();
            foreach (UIElement child in NotificationItemsPanel.Children)
            {
                if (child is Border border && FindChild<Button>(border) is Button existingDismiss)
                    existingDismiss.Click -= OnNotificationDismissClick;
            }
            NotificationItemsPanel.Children.Clear();
            TrayItemsRepeater.ElementPrepared -= OnTrayElementPrepared;
            TrayState.PropertyChanged -= OnTrayStateChanged;
            TrayState.Items.CollectionChanged -= OnTrayItemsChanged;
            TrayState.Dispose();
            _trayIconCache.Clear();
            SettingsState.ExitRequested -= OnSettingsExitRequested;
            ControlCenterState.PropertyChanged -= OnControlCenterStateChanged;
            ControlCenterState.Dispose();
            SystemActivityState.PropertyChanged -= OnSystemActivityStateChanged;
            SystemActivityState.SetActive(false);
            SystemActivityState.Dispose();
            if (_clockChanges is not null)
            {
                _clockChanges.Changed -= OnSystemClockChanged;
                _clockChanges.Dispose();
                _clockChanges = null;
            }
            Bindings.StopTracking();
            ++_artworkGeneration;
            _fallbackArtwork = null;
            MusicState.MediaStateChanged -= OnMediaStateChanged;
            MusicState.WaveformLevelsChanged -= OnWaveformLevelsChanged;
            MusicState.SetVisualizerSurfaceActive(false);
            MusicState.Dispose();
            IslandState.PropertyChanged -= OnModeChanged;
            TaskbarState.Windows.CollectionChanged -= OnRunningWindowsChanged;
            TaskbarState.Pins.CollectionChanged -= OnPinsChanged;
            TaskbarState.PropertyChanged -= OnTaskbarStateChanged;
            PinnedAppsListView.ContainerContentChanging -= OnContainerContentChanging;
            RunningWindowsListView.ContainerContentChanging -= OnContainerContentChanging;
            TaskbarState.Dispose();
            LauncherState.PropertyChanged -= OnLauncherStateChanged;
            LauncherState.AvailableCategories.CollectionChanged -= OnLauncherCategoriesChanged;
            LauncherState.RecentSearchChips.CollectionChanged -= OnLauncherRecentSearchesChanged;
            LauncherState.LaunchAccepted -= OnLauncherLaunchAccepted;
            LauncherState.Dispose();
            ShellState.PropertyChanged -= OnShellStateChanged;
            _ = ShellState.DisposeAsync();
            _autoDismissTimer.Stop();
            _autoDismissTimer.Tick -= OnAutoDismissTick;
            _outsideClickTimer.Stop();
            _outsideClickTimer.Tick -= OnOutsideClickTick;
            _transitionTimer.Stop();
            _transitionTimer.Tick -= OnTransitionTick;
            _transitionClock.Stop();
            foreach (var loop in _compositionLoops) loop.Visual.StopAnimation(loop.Property);
            foreach (var resource in _animationResources) resource.Dispose();
            _compositionLoops.Clear();
            _animationResources.Clear();
            _uiSettings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged;
            _uiSettings.TextScaleFactorChanged -= OnTextScaleFactorChanged;
            VisibilityChanged -= OnPrototypeVisibilityChanged;
            Activated -= OnWindowActivated;
            IslandSurface.PointerEntered -= OnSurfacePointerEntered;
            IslandSurface.PointerExited -= OnSurfacePointerExited;
            IslandSurface.RemoveHandler(UIElement.PointerPressedEvent, _surfacePressedHandler);
            IslandSurface.RemoveHandler(UIElement.PointerReleasedEvent, _surfaceReleasedHandler);
            IslandSurface.RemoveHandler(UIElement.PointerCaptureLostEvent, _surfaceCaptureLostHandler);
            IslandSurface.RemoveHandler(UIElement.PointerWheelChangedEvent, _surfaceWheelHandler);
            IslandSurface.GotFocus -= OnSurfaceGotFocus;
            IslandSurface.LostFocus -= OnSurfaceLostFocus;
            IslandSurface.EffectiveViewportChanged -= OnEffectiveViewportChanged;
            WindowRoot.SizeChanged -= OnRootSizeChanged;
            WindowRoot.PreviewKeyDown -= OnWindowRootPreviewKeyDown;
            if (_observedXamlRoot is not null) _observedXamlRoot.Changed -= OnXamlRootChanged;
            Closed -= OnPrototypeClosed;
        }

        private async void OnRunningWindowClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement { DataContext: RunningWindowItemViewModel entry })
                {
                    bool switched = await TaskbarState.ActivateAsync(entry, CancellationToken.None);
                    if (switched && !_isClosed && IslandState.Mode == IslandMode.Taskbar)
                    {
                        IslandState.Collapse();
                    }
                }
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Running window click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnPinnedAppClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement { DataContext: PinnedAppItemViewModel pin })
                    await TaskbarState.LaunchAsync(pin);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Pinned app click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnSwitchToWindowClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement { Tag: RunningWindowItemViewModel window })
                {
                    bool switched = await TaskbarState.ActivateAsync(window, CancellationToken.None);
                    if (switched && !_isClosed && IslandState.Mode == IslandMode.Taskbar)
                        IslandState.Collapse();
                }
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Switch-to window click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnMinimizeWindowClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement { Tag: RunningWindowItemViewModel window })
                    await TaskbarState.MinimizeWindowAsync(window.Id, CancellationToken.None);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Minimize window click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnCloseWindowClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement { Tag: RunningWindowItemViewModel window })
                    await TaskbarState.CloseWindowAsync(window.Id, CancellationToken.None);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Close window click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async void OnEndTaskWindowClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement { Tag: RunningWindowItemViewModel window })
                    await TaskbarState.EndTaskAsync(window.Id, CancellationToken.None);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"End task click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private async Task ShowAppPickerAsync()
        {
            using var cancellation = new CancellationTokenSource();
            var resources = Application.Current.Resources;
            var search = new TextBox { PlaceholderText = "Search installed apps…" };
            var status = new TextBlock
            {
                Text = "Loading installed apps…", Style = (Style)resources["Type.Caption"],
                Foreground = (Brush)resources["Text.Secondary"], TextWrapping = TextWrapping.Wrap
            };
            var list = new ListView
            {
                IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None,
                MaxHeight = (double)resources["AppPicker.List.MaxHeight"],
                ItemTemplate = (DataTemplate)WindowRoot.Resources["AppPickerRow"]
            };
            var browse = new Button { Content = "Browse .exe / .lnk…", HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetAutomationId(search, "AppPickerSearchBox");
            AutomationProperties.SetAutomationId(list, "AppPickerListView");
            AutomationProperties.SetAutomationId(browse, "AppPickerBrowseButton");
            var dialog = new ContentDialog
            {
                Title = "Add application", CloseButtonText = "Cancel", XamlRoot = WindowRoot.XamlRoot,
                RequestedTheme = ElementTheme.Dark,
                Content = new StackPanel { Spacing = (double)resources["Space.Compact"],
                    Children = { search, status, list, browse } }
            };
            ApplyIslandDialogTheme(dialog, resources, stylePrimaryAsNeutralAccent: false);
            InstalledAppCandidate? selected = null;
            bool useBrowse = false;
            list.ItemClick += (_, args) =>
            {
                selected = ((AppPickerItemViewModel)args.ClickedItem).Candidate;
                dialog.Hide();
            };
            browse.Click += (_, _) => { useBrowse = true; dialog.Hide(); };
            var shown = dialog.ShowAsync();
            _ = LoadAppsAsync(cancellation.Token);
            try { await shown; }
            finally { cancellation.Cancel(); }
            if (_closing || _isClosed) return;
            if (useBrowse) await TaskbarState.AddApplicationAsync();
            else if (selected is not null) await TaskbarState.PinSourceAsync(selected.LaunchReference, CancellationToken.None);

            async Task LoadAppsAsync(CancellationToken token)
            {
                try
                {
                    var apps = await TaskbarState.GetInstalledAppsAsync(token);
                    if (token.IsCancellationRequested || _closing || _isClosed) return;
                    void Filter()
                    {
                        var rows = TaskbarViewModel.FilterApps(apps, search.Text)
                            .Select(app => new AppPickerItemViewModel(app)).ToList();
                        list.ItemsSource = rows;
                        status.Text = "No matching applications found.";
                        status.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    }
                    search.TextChanged += (_, _) => Filter();
                    Filter();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested || _closing || _isClosed) { }
                catch (Exception failure)
                {
                    Debug.WriteLine($"Installed apps unavailable: {failure.GetType().Name}.");
                    if (!token.IsCancellationRequested) status.Text = "Installed apps unavailable. Browse for an application instead.";
                }
            }
        }

        private async void OnAddApplicationClick(object sender, RoutedEventArgs e)
        {
            if (_closing || _isClosed || DialogOpen) return;
            bool openedByKeyboard = IsKeyboardOrigin(sender);
            _appPickerDialogOpen = true;
            _autoDismissTimer.Stop();
            try
            {
                UpdateDynamicTaskbarHeight();
                await ShowAppPickerAsync();
            }
            catch (Exception failure) { Debug.WriteLine($"Add application click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
            finally
            {
                _appPickerDialogOpen = false;
                if (!_closing && !_isClosed)
                {
                    UpdateDynamicTaskbarHeight();
                    if (openedByKeyboard && IslandState.Mode == IslandMode.Taskbar)
                        AddApplicationButton.Focus(FocusState.Keyboard);
                    EvaluateAutoDismiss();
                }
            }
        }
        private async void OnReloadPinsClick(object sender, RoutedEventArgs e)
        {
            try { await TaskbarState.ReloadPinsAsync(); }
            catch (Exception failure) { Debug.WriteLine($"Reload pins click failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }
        private async void OnImportNativePinsClick(object sender, RoutedEventArgs e)
        {
            try { await TaskbarState.ImportNativePinsAsync(); }
            catch (Exception failure) { Debug.WriteLine($"Import Windows taskbar pins failed: {failure.GetType().Name} (0x{failure.HResult:X8})."); }
        }
        private async void OnUnpinClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement { Tag: PinnedAppItemViewModel pin })
                {
                    await TaskbarState.UnpinAsync(pin);
                    if (!_isClosed && !_closing) AddApplicationButton.Focus(FocusState.Keyboard);
                }
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Unpin click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }
        private async void OnMoveEarlierClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement { Tag: PinnedAppItemViewModel pin }) { await TaskbarState.MoveAsync(pin, -1); FocusPin(pin); }
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Move earlier click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }
        private async void OnMoveLaterClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement { Tag: PinnedAppItemViewModel pin }) { await TaskbarState.MoveAsync(pin, 1); FocusPin(pin); }
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Move later click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }
        private async void OnRetryAvailabilityClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement { Tag: PinnedAppItemViewModel pin }) await TaskbarState.RetryAvailabilityAsync(pin);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Retry availability click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }
        private async void OnPinWindowClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement { Tag: RunningWindowItemViewModel window }) await TaskbarState.PinWindowAsync(window);
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Pin window click failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            }
        }

        private void OnRunningWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            _taskbarMeasureDirty = true;
            WindowRoot.InvalidateMeasure();
            if (IslandState.Mode == IslandMode.Taskbar) UpdateDynamicTaskbarHeight();
        }

        private void OnPinsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            _taskbarMeasureDirty = true;
            WindowRoot.InvalidateMeasure();
            if (IslandState.Mode == IslandMode.Taskbar) UpdateDynamicTaskbarHeight();
        }

        private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (!args.InRecycleQueue) _taskbarMeasureDirty = true;
        }

        private void OnTaskbarStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(TaskbarViewModel.StatusVisibility))
            {
                _taskbarMeasureDirty = true;
                WindowRoot.InvalidateMeasure();
            }
            else if (e.PropertyName == nameof(TaskbarViewModel.PickerActive))
            {
                if (TaskbarState.PickerActive) _autoDismissTimer.Stop(); else EvaluateAutoDismiss();
            }
        }

        private double CalculateTaskbarHeight()
        {
            // D-013: measure headings, feedback and actual item containers before budgeting either viewport.
            UpdateTaskbarWrapGridColumns();
            double scale = IslandSurface.XamlRoot?.RasterizationScale ?? 1;
            double panelWidth = IslandPrototypeGeometry.GetClampedPanelWidth(
                _taskbarWidthMode, _availableDisplayWidthPixels / scale);
            double available = _availableDisplayPixels / scale;
            double windowRow = MeasureItemRow(RunningWindowsListView, 2);
            double pinRow = MeasureItemRow(PinnedAppsListView, 1);
            PinnedAppsListView.MaxHeight = pinRow;
            RunningWindowsListView.MaxHeight = windowRow * 3;
            TaskbarContent.Measure(new Size(panelWidth, double.PositiveInfinity));
            double desired = TaskbarContent.DesiredSize.Height;
            double chrome = desired - PinnedAppsListView.DesiredSize.Height - RunningWindowsListView.DesiredSize.Height;
            double viewportBudget = Math.Max(0, available - chrome);
            double pins = Math.Min(PinnedAppsListView.DesiredSize.Height, pinRow);
            double windows = Math.Min(RunningWindowsListView.DesiredSize.Height, windowRow * 3);
            (pins, windows) = TaskbarRowSizing.GetViewportHeights(pins, windows, pinRow, windowRow, viewportBudget);
            PinnedAppsListView.MaxHeight = Math.Max(0, pins);
            RunningWindowsListView.MaxHeight = Math.Max(0, windows);
            TaskbarContent.Measure(new Size(panelWidth, double.PositiveInfinity));
            return Math.Max(IslandPrototypeGeometry.NotchHeight, Math.Min(available, TaskbarContent.DesiredSize.Height));
        }

        private double MeasureItemRow(ListView list, int titleLines)
        {
            ResourceDictionary resources = Application.Current.Resources;
            double itemWidth = (double)resources["Taskbar.Item.Extent"];
            if (!_rowMeasurementProbes.TryGetValue(list, out var probes))
            {
                // US-028: temporary WinUI probes survive GC. Bound
                // their lifetime/count to this window's two lists instead of every measure.
                probes = (new TextBlock { TextWrapping = TextWrapping.Wrap }, null);
                _rowMeasurementProbes.Add(list, probes);
            }
            var titleProbe = probes.Title;
            titleProbe.Style = (Style)resources["Type.Caption"];
            titleProbe.Text = titleLines == 2 ? "Ag\nAg" : "Ag";
            titleProbe.MaxLines = titleLines;
            titleProbe.XamlRoot = list.XamlRoot;
            titleProbe.InvalidateMeasure();
            titleProbe.Measure(new Size((double)resources["Taskbar.Title.Width"], double.PositiveInfinity));
            var measuredHeights = new List<double>();

            void MeasureItem(FrameworkElement item)
            {
                item.Measure(new Size(itemWidth, double.PositiveInfinity));
                double height = item.DesiredSize.Height;
                if (FindChild<StackPanel>(item) is StackPanel content)
                {
                    foreach (UIElement child in content.Children)
                    {
                        if (child is TextBlock title)
                        {
                            // Reserve both permitted lines even when the first virtualized title is short.
                            double contentHeight = content.DesiredSize.Height
                                + Math.Max(0, titleProbe.DesiredSize.Height - title.DesiredSize.Height);
                            if ((item as Button ?? FindChild<Button>(item)) is Button button)
                            {
                                height = Math.Max(height, contentHeight + button.Margin.Top + button.Margin.Bottom);
                            }
                        }
                    }
                }
                measuredHeights.Add(height);
            }

            if (list.ItemsPanelRoot is Panel panel)
            {
                foreach (UIElement child in panel.Children)
                {
                    if (child is ListViewItem item) MeasureItem(item);
                }
            }
            if (measuredHeights.Count == 0)
            {
                if (probes.Sample is null && list.ItemTemplate.LoadContent() is FrameworkElement created)
                {
                    probes.Sample = created;
                    _rowMeasurementProbes[list] = probes;
                }
                if (probes.Sample is FrameworkElement sample)
                {
                    sample.XamlRoot = list.XamlRoot;
                    InvalidateTaskbarMeasure(sample);
                    MeasureItem(sample);
                }
            }

            // D-013: keep the nominal row compact while allowing scaled text to define a taller row.
            double rowHeight = TaskbarRowSizing.GetRowHeight(measuredHeights, (double)resources["Taskbar.Row.Height"]);
            // ItemsWrapGrid uses uniform cells: changing only a later item's DesiredSize is insufficient.
            if (list.ItemsPanelRoot is ItemsWrapGrid wrapGrid) wrapGrid.ItemHeight = rowHeight;
            return rowHeight + list.Padding.Top + list.Padding.Bottom;
        }

        private void UpdateDynamicTaskbarHeight()
        {
            if (_isClosed || !IsPanelMode(IslandState.Mode) || _measuringTaskbar) return;
            _measuringTaskbar = true;
            _taskbarMeasureDirty = false;
            double nextHeight;
            try
            {
                nextHeight = IslandState.Mode switch
                {
                    IslandMode.ControlCenter => CalculateControlCenterHeight(),
                    IslandMode.Notifications => CalculateNotificationsHeight(),
                    IslandMode.Launcher => CalculateLauncherHeight(),
                    _ when _settingsDialogOpen => Math.Min(_availableDisplayPixels / WindowRoot.XamlRoot.RasterizationScale,
                        Math.Max(CalculateTaskbarHeight(), (double)Application.Current.Resources["Settings.Panel.MinHeight"])),
                    _ when _appPickerDialogOpen => Math.Min(_availableDisplayPixels / WindowRoot.XamlRoot.RasterizationScale,
                        Math.Max(CalculateTaskbarHeight(), (double)Application.Current.Resources["AppPicker.Panel.MinHeight"])),
                    _ => CalculateTaskbarHeight()
                };
            }
            finally { _measuringTaskbar = false; }
            if (Math.Abs(nextHeight - _expandedHeight) < 0.5) return;
            _expandedHeight = nextHeight;
            _surfaceLayoutDirty = true;
            WindowRoot.InvalidateMeasure();
            if (!_isTransitioning)
            {
                ApplyProgress(_progress);
            }
        }

        private double CalculateControlCenterHeight()
        {
            double scale = IslandSurface.XamlRoot?.RasterizationScale ?? 1;
            double panelWidth = IslandPrototypeGeometry.GetClampedPanelWidth(
                _taskbarWidthMode, _availableDisplayWidthPixels / scale);
            double width = panelWidth - ControlCenterContent.Margin.Left - ControlCenterContent.Margin.Right;
            double available = _availableDisplayPixels / scale;
            ControlCenterContent.Measure(new Size(width, double.PositiveInfinity));
            return Math.Max(IslandPrototypeGeometry.NotchHeight, Math.Min(available, ControlCenterContent.DesiredSize.Height));
        }

        private double CalculateNotificationsHeight()
        {
            double scale = IslandSurface.XamlRoot?.RasterizationScale ?? 1;
            double panelWidth = IslandPrototypeGeometry.GetClampedPanelWidth(
                _taskbarWidthMode, _availableDisplayWidthPixels / scale);
            double width = panelWidth - NotificationsContent.Margin.Left - NotificationsContent.Margin.Right;
            double available = _availableDisplayPixels / scale;
            NotificationsContent.Measure(new Size(width, double.PositiveInfinity));
            return Math.Max(IslandPrototypeGeometry.NotchHeight, Math.Min(available, NotificationsContent.DesiredSize.Height));
        }

        private double CalculateLauncherHeight()
        {
            double scale = IslandSurface.XamlRoot?.RasterizationScale ?? 1;
            double panelWidth = IslandPrototypeGeometry.GetClampedPanelWidth(
                _taskbarWidthMode, _availableDisplayWidthPixels / scale);
            double width = panelWidth - LauncherContent.Margin.Left - LauncherContent.Margin.Right;
            double available = _availableDisplayPixels / scale;
            LauncherContent.Measure(new Size(width, double.PositiveInfinity));
            return Math.Max(IslandPrototypeGeometry.NotchHeight, Math.Min(available, LauncherContent.DesiredSize.Height));
        }

        private static bool IsPanelMode(IslandMode mode) => mode is IslandMode.Taskbar or IslandMode.ControlCenter or IslandMode.Notifications or IslandMode.Launcher;
        private static bool SupportsDismissal(IslandMode mode) => IsPanelMode(mode) || mode == IslandMode.Music;
        private TimeSpan GetAutoDismissInterval(IslandMode mode) =>
            TimeSpan.FromMilliseconds(mode == IslandMode.Music ? Math.Max(5000, _autoDismissDelayMs) : _autoDismissDelayMs);
        private bool ShouldAutoFocusExpanded => _isExpanded && _expandedMode != IslandMode.Status
            && (!IsPanelMode(_expandedMode) || _openedByKeyboard);

        private void OnSurfacePointerEntered(object sender, PointerRoutedEventArgs e)
        {
            _isPointerInside = true;
            _autoDismissTimer.Stop();
            if (IslandState.Mode == IslandMode.Status) StatusHudState.SetHovered(true);
        }

        private void OnSurfacePointerExited(object sender, PointerRoutedEventArgs e)
        {
            _isPointerInside = false;
            StatusHudState.SetHovered(false);
            EvaluateAutoDismiss();
        }

        private void OnSurfacePointerPressed(object sender, PointerRoutedEventArgs e)
        {
            // A physical press takes over from keyboard navigation, including focus restored to the notch.
            _hasKeyboardFocusInside = false;
            _isPointerPressedInside = true;
            _autoDismissTimer.Stop();
        }

        private void OnSurfacePointerReleased(object sender, PointerRoutedEventArgs e)
        {
            _isPointerPressedInside = false;
            EvaluateAutoDismiss();
        }

        private void OnSurfacePointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            _isPointerPressedInside = false;
            EvaluateAutoDismiss();
        }

        private void OnSurfacePointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (_isClosed || IslandState.Mode != IslandMode.Taskbar) return;
            _autoDismissTimer.Stop();
            EvaluateAutoDismiss();
        }

        private void OnSurfaceGotFocus(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is Control control && control.FocusState == FocusState.Keyboard)
            {
                _hasKeyboardFocusInside = true;
                _autoDismissTimer.Stop();
            }
        }

        private void OnSurfaceLostFocus(object sender, RoutedEventArgs e)
        {
            if (_isClosed || WindowRoot.XamlRoot is null)
            {
                _hasKeyboardFocusInside = false;
                return;
            }
            if (FocusManager.GetFocusedElement(WindowRoot.XamlRoot) is DependencyObject focused && IsDescendantOf(focused, IslandSurface))
            {
                return;
            }
            _hasKeyboardFocusInside = false;
            EvaluateAutoDismiss();
        }

        private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
        {
            if (_isClosed || args.WindowActivationState != WindowActivationState.Deactivated) return;
            if (_isExpanded && SupportsDismissal(IslandState.Mode) && !_isPointerPressedInside && !_isContextMenuOpen && !DialogOpen)
            {
                IslandState.Collapse();
            }
        }

        private void OnAutoDismissTick(object? sender, object e)
        {
            _autoDismissTimer.Stop();
            if (_isClosed || !SupportsDismissal(IslandState.Mode)) return;
            if (_isPointerInside || _isPointerPressedInside || _hasKeyboardFocusInside || _isContextMenuOpen || DialogOpen || ShellState.IsBusy || NotificationState.IsBusy || TrayState.IsBusy || ControlCenterState.IsBusy) return;
            IslandState.Collapse();
        }

        private void OnOutsideClickTick(object? sender, object e)
        {
            if (_isClosed || !SupportsDismissal(IslandState.Mode))
            {
                _outsideClickTimer.Stop();
                return;
            }
            bool isDown = _pointerInputProbe.IsAnyMouseButtonDown();
            bool newPress = isDown && !_wasMouseDown;
            _wasMouseDown = isDown;

            // Authoritative pointer-inside tracking: the layered window with a native region
            // does not reliably raise XAML PointerExited when the cursor leaves the region, so
            // poll the cursor against the surface layout on every tick and drive the auto-dismiss
            // countdown from the inside/outside transitions.
            bool nowInside = _isPointerInside;
            if (_windowHandle != 0 && _lastLayout is not null
                && _pointerInputProbe.TryGetClientCursorPosition(_windowHandle, out int clientX, out int clientY))
            {
                double x = clientX / _lastLayout.RasterizationScale;
                double y = clientY / _lastLayout.RasterizationScale;
                nowInside = _lastLayout.Outline is { Count: >= 3 } outline
                    ? IslandSurfaceOutline.Contains(outline, x - _lastLayout.Left, y - _lastLayout.Top)
                    : _lastLayout.Outline is null
                        && x >= _lastLayout.Left && x <= _lastLayout.Left + _lastLayout.Width
                        && y >= _lastLayout.Top && y <= _lastLayout.Top + _lastLayout.Height;
            }
            if (nowInside != _isPointerInside)
            {
                _isPointerInside = nowInside;
                if (nowInside)
                {
                    _autoDismissTimer.Stop(); // re-entry cancels the pending dismissal
                }
                else
                {
                    EvaluateAutoDismiss(); // leaving starts a fresh mode-specific countdown
                }
            }

            if (!newPress || nowInside || _isPointerPressedInside || _isContextMenuOpen || DialogOpen) return;
            IslandState.Collapse();
        }

        private void EvaluateAutoDismiss()
        {
            if (DialogOpen || ShellState.IsBusy || NotificationState.IsBusy || TrayState.IsBusy || ControlCenterState.IsBusy)
            {
                _autoDismissTimer.Stop();
                return;
            }
            // Do not dismiss the Launcher out from under someone who is typing or has an active query.
            if (IslandState.Mode == IslandMode.Launcher
                && (LauncherSearchBox.FocusState != FocusState.Unfocused || !string.IsNullOrEmpty(LauncherState.SearchQuery)))
            {
                _autoDismissTimer.Stop();
                return;
            }
            if (_isClosed || !SupportsDismissal(IslandState.Mode))
            {
                _autoDismissTimer.Stop();
                return;
            }
            if (_isPointerInside || _isPointerPressedInside || _hasKeyboardFocusInside || _isContextMenuOpen)
            {
                _autoDismissTimer.Stop();
                return;
            }
            // Restart a fresh countdown when pointer/focus leaves so brief re-entry resets it.
            _autoDismissTimer.Stop();
            _autoDismissTimer.Start();
        }

        private static bool IsDescendantOf(DependencyObject child, DependencyObject parent)
        {
            DependencyObject? current = child;
            while (current is not null)
            {
                if (ReferenceEquals(current, parent)) return true;
                current = VisualTreeHelper.GetParent(current);
            }
            return false;
        }

        private static bool IsAltModifierDown() =>
            (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

        private void OnTaskbarKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (IsAltModifierDown()) return;
            if (e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End)) return;
            int columns = _taskbarWidthMode == TaskbarWidthMode.Wide ? 5 : 4;
            if (e.OriginalSource is FrameworkElement { DataContext: PinnedAppItemViewModel pin })
            {
                int pinIndex = TaskbarState.Pins.IndexOf(pin);
                pinIndex = e.Key switch
                {
                    VirtualKey.Left => pinIndex - 1, VirtualKey.Right => pinIndex + 1,
                    VirtualKey.Up => pinIndex - columns, VirtualKey.Down => pinIndex + columns,
                    VirtualKey.Home => 0, _ => TaskbarState.Pins.Count - 1
                };
                if (TaskbarState.Pins.Count > 0) FocusPin(TaskbarState.Pins[Math.Clamp(pinIndex, 0, TaskbarState.Pins.Count - 1)]);
                e.Handled = true;
                return;
            }
            if (e.OriginalSource is not FrameworkElement { DataContext: RunningWindowItemViewModel entry }) return;
            _hasKeyboardFocusInside = true;
            _autoDismissTimer.Stop();
            int index = TaskbarState.Windows.IndexOf(entry);
            index = e.Key switch
            {
                VirtualKey.Left => index - 1,
                VirtualKey.Right => index + 1,
                VirtualKey.Up => index - columns,
                VirtualKey.Down => index + columns,
                VirtualKey.Home => 0,
                _ => TaskbarState.Windows.Count - 1
            };
            FocusRunningWindow(index);
            e.Handled = true;
        }

        private static bool IsKeyboardOrigin(object sender) =>
            sender is Control { FocusState: FocusState.Keyboard };

        private static void ApplyIslandDialogTheme(ContentDialog dialog, ResourceDictionary resources, bool stylePrimaryAsNeutralAccent)
        {
            dialog.Resources["ContentDialogPadding"] = new Thickness(16);
            dialog.Resources["ContentDialogMinWidth"] = 320d;
            dialog.Resources["ContentDialogMaxWidth"] = 408d;
            dialog.Resources["ContentDialogBackground"] = resources["Surface.IslandFallback"];
            dialog.Resources["ContentDialogBorderBrush"] = resources["Border.Subtle"];
            dialog.Resources["ToggleSwitchFillOn"] = resources["Accent.Active.Fill"];
            dialog.Resources["ToggleSwitchFillOnPointerOver"] = resources["Accent.Active.Fill"];
            dialog.Resources["ToggleSwitchFillOnPressed"] = resources["Accent.Active.Fill"];
            dialog.Resources["ToggleSwitchKnobFillOn"] = resources["Accent.OnFill"];
            dialog.Resources["ToggleSwitchKnobFillOnPointerOver"] = resources["Accent.OnFill"];
            dialog.Resources["ToggleSwitchKnobFillOnPressed"] = resources["Accent.OnFill"];
            if (stylePrimaryAsNeutralAccent)
            {
                dialog.Resources["AccentButtonBackground"] = resources["Text.Primary"];
                dialog.Resources["AccentButtonForeground"] = resources["Neutral.OnFill"];
                dialog.Resources["AccentButtonBackgroundPointerOver"] = resources["Text.Secondary"];
                dialog.Resources["AccentButtonForegroundPointerOver"] = resources["Neutral.OnFill"];
                dialog.Resources["AccentButtonBackgroundPressed"] = resources["Text.Muted"];
                dialog.Resources["AccentButtonForegroundPressed"] = resources["Neutral.OnFill"];
                dialog.Resources["AccentButtonBackgroundDisabled"] = resources["Border.Subtle"];
                dialog.Resources["AccentButtonForegroundDisabled"] = resources["Text.Muted"];
            }
        }

        private async void OnLauncherSearchBoxPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (_isClosed || _closing || DialogOpen) return;
            if (e.Key == VirtualKey.Enter && LauncherState.ShowSearchList && LauncherState.SearchResults.Count > 0)
            {
                e.Handled = true;
                try { await LauncherState.ActivateOrLaunchAsync(LauncherState.SearchResults[0]); }
                catch (Exception failure) { Debug.WriteLine($"Launcher Enter activation failed: {failure.GetType().Name}."); }
                return;
            }
            if (e.Key == VirtualKey.Down)
            {
                if (LauncherState.ShowSearchList && LauncherState.HasSearchResults)
                {
                    FocusSearchResult(0);
                    e.Handled = true;
                }
                else if (LauncherState.ShowStartGrid && LauncherState.HasApps)
                {
                    FocusLauncherApp(0);
                    e.Handled = true;
                }
            }
        }

        private void OnLauncherAppsGridKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (IsAltModifierDown()) return;
            if (e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End)) return;
            if (e.OriginalSource is not FrameworkElement { DataContext: AppPickerItemViewModel item }) return;
            int count = LauncherState.FilteredApps.Count;
            if (count == 0) return;
            int columns = _taskbarWidthMode == TaskbarWidthMode.Wide ? 5 : 4;
            int index = LauncherState.FilteredApps.IndexOf(item);
            if (index < 0) return;
            if (e.Key == VirtualKey.Up && index < columns)
            {
                LauncherSearchBox.Focus(FocusState.Keyboard);
                e.Handled = true;
                return;
            }
            int nextIndex = e.Key switch
            {
                VirtualKey.Left => index - 1,
                VirtualKey.Right => index + 1,
                VirtualKey.Up => index - columns,
                VirtualKey.Down => index + columns,
                VirtualKey.Home => 0,
                _ => count - 1
            };
            FocusLauncherApp(Math.Clamp(nextIndex, 0, count - 1));
            e.Handled = true;
        }

        private void OnLauncherSearchResultsKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End)) return;
            if (e.OriginalSource is not FrameworkElement { DataContext: LauncherSearchResultItemViewModel item }) return;
            int count = LauncherState.SearchResults.Count;
            if (count == 0) return;
            int index = LauncherState.SearchResults.IndexOf(item);
            if (index < 0) return;
            if (e.Key == VirtualKey.Up && index == 0)
            {
                LauncherSearchBox.Focus(FocusState.Keyboard);
                e.Handled = true;
                return;
            }
            int nextIndex = e.Key switch
            {
                VirtualKey.Up => index - 1,
                VirtualKey.Down => index + 1,
                VirtualKey.Home => 0,
                _ => count - 1
            };
            FocusSearchResult(Math.Clamp(nextIndex, 0, count - 1));
            e.Handled = true;
        }

        private void OnCalendarDaysKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (IsAltModifierDown()) return;
            if (_calendarDayButtons.Count == 0) return;
            Button? current = e.OriginalSource as Button ?? FindAncestorButton(e.OriginalSource as DependencyObject);
            int index = current is not null ? _calendarDayButtons.IndexOf(current) : -1;
            if (index < 0) return;
            if (e.Key == VirtualKey.PageUp)
            {
                CalendarState.PreviousMonth();
                _calendarDayButtons[index].Focus(FocusState.Keyboard);
                e.Handled = true;
                return;
            }
            if (e.Key == VirtualKey.PageDown)
            {
                CalendarState.NextMonth();
                _calendarDayButtons[index].Focus(FocusState.Keyboard);
                e.Handled = true;
                return;
            }
            if (e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End)) return;
            int next = e.Key switch
            {
                VirtualKey.Left => index - 1,
                VirtualKey.Right => index + 1,
                VirtualKey.Up => index - 7,
                VirtualKey.Down => index + 7,
                VirtualKey.Home => 0,
                _ => _calendarDayButtons.Count - 1
            };
            _calendarDayButtons[Math.Clamp(next, 0, _calendarDayButtons.Count - 1)].Focus(FocusState.Keyboard);
            e.Handled = true;
        }

        private static Button? FindAncestorButton(DependencyObject? node)
        {
            for (DependencyObject? current = node; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is Button button) return button;
            }
            return null;
        }

        private void FocusExpandedContent()
        {
            FocusState focusState = _openedByKeyboard ? FocusState.Keyboard : FocusState.Programmatic;
            if (_expandedMode == IslandMode.Taskbar)
            {
                Control target = _lastTaskbarReturnTarget is not null && _lastTaskbarReturnTarget.IsEnabled && _lastTaskbarReturnTarget.Visibility == Visibility.Visible
                    ? _lastTaskbarReturnTarget
                    : StartButton;
                target.Focus(focusState);
                _lastTaskbarReturnTarget = null;
            }
            else if (_expandedMode == IslandMode.ControlCenter) ControlCenterOpenTaskbarButton.Focus(focusState);
            else if (_expandedMode == IslandMode.Notifications) NotificationsOpenTaskbarButton.Focus(focusState);
            else if (_expandedMode == IslandMode.Launcher) LauncherSearchBox.Focus(focusState);
            else if (_expandedMode == IslandMode.Music) PlayPauseButton.Focus(focusState);
        }

        private void FocusLauncherApp(int index)
        {
            if (_isClosed || _closing || IslandState.Mode != IslandMode.Launcher || LauncherState.FilteredApps.Count == 0) return;
            var entry = LauncherState.FilteredApps[Math.Clamp(index, 0, LauncherState.FilteredApps.Count - 1)];
            LauncherAppsGrid.ScrollIntoView(entry, ScrollIntoViewAlignment.Default);
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_isClosed || _closing || IslandState.Mode != IslandMode.Launcher) return;
                if (LauncherAppsGrid.ContainerFromItem(entry) is DependencyObject container)
                {
                    _hasKeyboardFocusInside = true;
                    FindChild<Button>(container)?.Focus(FocusState.Keyboard);
                }
            });
        }

        private void FocusSearchResult(int index)
        {
            if (_isClosed || _closing || IslandState.Mode != IslandMode.Launcher || LauncherState.SearchResults.Count == 0) return;
            var entry = LauncherState.SearchResults[Math.Clamp(index, 0, LauncherState.SearchResults.Count - 1)];
            LauncherSearchResults.ScrollIntoView(entry, ScrollIntoViewAlignment.Default);
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_isClosed || _closing || IslandState.Mode != IslandMode.Launcher) return;
                if (LauncherSearchResults.ContainerFromItem(entry) is DependencyObject container)
                {
                    _hasKeyboardFocusInside = true;
                    FindChild<Button>(container)?.Focus(FocusState.Keyboard);
                }
            });
        }

        private void FocusPin(PinnedAppItemViewModel pin)
        {
            if (_isClosed || _closing || !TaskbarState.Pins.Contains(pin)) return;
            PinnedAppsListView.ScrollIntoView(pin, ScrollIntoViewAlignment.Default);
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_isClosed || _closing) return;
                if (PinnedAppsListView.ContainerFromItem(pin) is DependencyObject container)
                    FindChild<Button>(container)?.Focus(FocusState.Keyboard);
            });
        }

        private void FocusRunningWindow(int index)
        {
            if (TaskbarState.Windows.Count == 0) { TaskbarCollapseButton.Focus(FocusState.Programmatic); return; }
            var entry = TaskbarState.Windows[Math.Clamp(index, 0, TaskbarState.Windows.Count - 1)];
            RunningWindowsListView.ScrollIntoView(entry, ScrollIntoViewAlignment.Default);
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_isClosed || IslandState.Mode != IslandMode.Taskbar) return;
                if (RunningWindowsListView.ContainerFromItem(entry) is DependencyObject container)
                {
                    var button = FindChild<Button>(container);
                    if (button is not null)
                    {
                        _hasKeyboardFocusInside = _openedByKeyboard || _hasKeyboardFocusInside;
                        button.Focus(_openedByKeyboard ? FocusState.Keyboard : FocusState.Programmatic);
                    }
                }
            });
        }

        private static T? FindNamedChild<T>(DependencyObject root, string name) where T : FrameworkElement
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var child = VisualTreeHelper.GetChild(root, index);
                if (child is T match && string.Equals(match.Name, name, StringComparison.Ordinal)) return match;
                if (FindNamedChild<T>(child, name) is T descendant) return descendant;
            }
            return null;
        }

        private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var child = VisualTreeHelper.GetChild(root, index);
                if (child is T match) return match;
                if (FindChild<T>(child) is T descendant) return descendant;
            }
            return null;
        }
    }
}
