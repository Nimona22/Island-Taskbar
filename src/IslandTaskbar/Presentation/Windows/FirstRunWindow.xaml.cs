using System;
using System.Threading.Tasks;
using IslandTaskbar.Models;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace IslandTaskbar.Presentation.Windows;

/// <summary>Accessible D-006 / US-029 consent surface. Close and Escape never acknowledge.</summary>
internal sealed partial class FirstRunWindow : Window
{
    private const int StepCount = 3;
    private const double TargetWidthDip = 620;
    private const double TargetHeightDip = 524;
    private const int WorkAreaMarginPx = 48;
    private const int MinWindowExtentPx = 320;

    private static readonly string[] StepTitles =
    {
        "Top-edge notch and taskbar",
        "Control Center, media, and live stats",
        "Native taskbar, safe exit, and recovery",
    };

    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _step = 1;
    private bool _sizedToDpi;

    internal FirstRunWindow(bool canPersist, string? loadWarning)
    {
        InitializeComponent();
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = true;
        }
        ApplyTitleBarTheme();
        if (!canPersist)
        {
            Warning.Text = "Read-only settings: " +
                (loadWarning ?? "Saved settings could not be read safely.") +
                " You can continue for this session, but this prompt will appear again next launch.";
            WarningBanner.Visibility = Visibility.Visible;
        }
        Closed += (_, _) => _completion.TrySetResult(false);
        ShowStep(1);
        PageRoot.Loaded += OnPageLoaded;
    }

    internal Task<bool> PromptAsync()
    {
        Activate();
        return _completion.Task;
    }

    internal void DismissAfterStartup() => Close();

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        if (!_sizedToDpi)
        {
            _sizedToDpi = true;
            ApplyDpiAwareWindowSize();
        }
        CancelButton.Focus(FocusState.Programmatic);
    }

    private void ApplyDpiAwareWindowSize()
    {
        double scale = PageRoot.XamlRoot?.RasterizationScale ?? 1.0;
        if (scale <= 0) scale = 1.0;

        DisplayArea area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        RectInt32 work = area.WorkArea;
        int maxWidth = Math.Max(MinWindowExtentPx, work.Width - WorkAreaMarginPx);
        int maxHeight = Math.Max(MinWindowExtentPx, work.Height - WorkAreaMarginPx);
        int width = Math.Min((int)Math.Round(TargetWidthDip * scale), maxWidth);
        int height = Math.Min((int)Math.Round(TargetHeightDip * scale), maxHeight);
        int x = work.X + (work.Width - width) / 2;
        int y = work.Y + (work.Height - height) / 2;
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    private void ApplyTitleBarTheme()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported() || IsHighContrast())
        {
            return;
        }

        ExtendsContentIntoTitleBar = true;
        TitleBarArea.Visibility = Visibility.Visible;
        SetTitleBar(TitleBarArea);

        Color surface = TokenOpaqueColor("Surface.IslandFallback");
        Color primaryText = TokenOpaqueColor("Text.Primary");
        Color secondaryText = TokenOpaqueColor("Text.Secondary");
        Color hoverOverlay = TokenColor("Surface.ControlHover");
        Color hoverSurface = CompositeOver(surface, hoverOverlay);
        Color pressedSurface = CompositeOver(hoverSurface, hoverOverlay);

        AppWindowTitleBar titleBar = AppWindow.TitleBar;
        titleBar.BackgroundColor = surface;
        titleBar.ForegroundColor = primaryText;
        titleBar.InactiveBackgroundColor = surface;
        titleBar.InactiveForegroundColor = secondaryText;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = primaryText;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveForegroundColor = secondaryText;
        titleBar.ButtonHoverBackgroundColor = hoverSurface;
        titleBar.ButtonHoverForegroundColor = primaryText;
        titleBar.ButtonPressedBackgroundColor = pressedSurface;
        titleBar.ButtonPressedForegroundColor = primaryText;
    }

    private static bool IsHighContrast()
    {
        try
        {
            return new AccessibilitySettings().HighContrast;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void ShowStep(int step)
    {
        _step = Math.Clamp(step, 1, StepCount);
        Slide1.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Slide2.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Slide3.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        StepText.Text = $"Step {_step} of {StepCount}";
        AutomationProperties.SetName(StepText, StepText.Text);
        BackButton.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Visibility = _step < StepCount ? Visibility.Visible : Visibility.Collapsed;
        ContinueButton.Visibility = _step == StepCount ? Visibility.Visible : Visibility.Collapsed;
        UpdateStepDot(StepDot1, StepDot1Shape, 1);
        UpdateStepDot(StepDot2, StepDot2Shape, 2);
        UpdateStepDot(StepDot3, StepDot3Shape, 3);
    }

    private void UpdateStepDot(Button dot, Border shape, int step)
    {
        bool active = step == _step;
        double size = TokenDouble(active ? "FirstRun.StepDot.ActiveSize" : "FirstRun.StepDot.Size");
        shape.Width = size;
        shape.Height = size;
        shape.CornerRadius = new CornerRadius(size / 2);
        shape.Background = TokenBrush(active ? "Accent.Active.Fill" : "Border.Subtle");
        shape.BorderBrush = null;
        shape.BorderThickness = TokenThickness(active ? "FirstRun.StepDot.ActiveBorderThickness" : "FirstRun.StepDot.BorderThickness");
        AutomationProperties.SetName(dot, active
            ? $"Step {step} of {StepCount}, current: {StepTitles[step - 1]}"
            : $"Go to step {step}: {StepTitles[step - 1]}");
    }

    private static double TokenDouble(string key) => (double)Application.Current.Resources[key];

    private static Brush TokenBrush(string key) => (Brush)Application.Current.Resources[key];

    private static Color TokenColor(string key) => ((SolidColorBrush)Application.Current.Resources[key]).Color;

    private static Color TokenOpaqueColor(string key)
    {
        Color c = TokenColor(key);
        ColorContrast.RequireOpaque(new RgbaColor(c.A, c.R, c.G, c.B), key);
        return c;
    }

    private static Color CompositeOver(Color background, Color overlay)
    {
        RgbaColor result = ColorContrast.CompositeOver(
            new RgbaColor(background.A, background.R, background.G, background.B),
            new RgbaColor(overlay.A, overlay.R, overlay.G, overlay.B));
        return Color.FromArgb(result.A, result.R, result.G, result.B);
    }

    private static Thickness TokenThickness(string key) => (Thickness)Application.Current.Resources[key];

    private void OnNext(object sender, RoutedEventArgs e)
    {
        if (_step >= StepCount) return;
        FocusState focusState = NextButton.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic;
        ShowStep(_step + 1);
        if (_step == StepCount) ContinueButton.Focus(focusState);
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_step <= 1) return;
        FocusState focusState = BackButton.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic;
        ShowStep(_step - 1);
        if (_step == 1) NextButton.Focus(focusState);
    }

    private void OnStepDotClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out int step))
        {
            ShowStep(step);
        }
    }

    private void OnContinue(object sender, RoutedEventArgs e)
    {
        // Keep the dispatcher alive, but remove cancellation controls once consent is given.
        AppWindow.Hide();
        _completion.TrySetResult(true);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnCancelAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Close();
    }

    private void OnBackAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_step <= 1) return;
        args.Handled = true;
        ShowStep(_step - 1);
        if (_step == 1) NextButton.Focus(FocusState.Keyboard);
        else BackButton.Focus(FocusState.Keyboard);
    }
}
