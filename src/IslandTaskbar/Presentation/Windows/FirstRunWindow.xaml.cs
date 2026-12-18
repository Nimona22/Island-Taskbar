using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;

namespace IslandTaskbar.Presentation.Windows;

/// <summary>Accessible D-006 / US-029 consent surface. Close and Escape never acknowledge.</summary>
internal sealed partial class FirstRunWindow : Window
{
    private const int StepCount = 3;
    private static readonly string[] StepTitles =
    {
        "Meet Your Top-Edge Island",
        "Control Center, Media & Live Stats",
        "Native Taskbar, Safe Exit & Recovery",
    };

    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _step = 1;

    internal FirstRunWindow(bool canPersist, string? loadWarning)
    {
        InitializeComponent();
        // Standard overlapped, resizable window centered in the primary work area.
        DisplayArea area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        global::Windows.Graphics.RectInt32 work = area.WorkArea;
        int width = Math.Min(620, work.Width - 48);
        int height = Math.Min(560, work.Height - 48);
        AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2, width, height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = true;
        }
        if (!canPersist)
        {
            Warning.Text = (loadWarning ?? "Saved settings could not be read safely.") +
                " Settings are read-only. You can continue for this session, but this explanation will appear again next launch.";
            WarningBanner.Visibility = Visibility.Visible;
        }
        Closed += (_, _) => _completion.TrySetResult(false);
        ShowStep(1);
        Root.Loaded += (_, _) => CancelButton.Focus(FocusState.Programmatic);
    }

    internal Task<bool> PromptAsync()
    {
        Activate();
        return _completion.Task;
    }

    internal void DismissAfterStartup() => Close();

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
        shape.Background = TokenBrush(active ? "Music.Waveform.Fill" : "Border.Subtle");
        shape.BorderBrush = TokenBrush(active ? "Text.Primary" : "Border.Subtle");
        shape.BorderThickness = TokenThickness(active ? "FirstRun.StepDot.ActiveBorderThickness" : "FirstRun.StepDot.BorderThickness");
        AutomationProperties.SetName(dot, active
            ? $"Step {step} of {StepCount}, current: {StepTitles[step - 1]}"
            : $"Go to step {step}: {StepTitles[step - 1]}");
    }

    private static double TokenDouble(string key) => (double)Application.Current.Resources[key];

    private static Brush TokenBrush(string key) => (Brush)Application.Current.Resources[key];

    private static Thickness TokenThickness(string key) => (Thickness)Application.Current.Resources[key];

    private void OnNext(object sender, RoutedEventArgs e)
    {
        if (_step >= StepCount) return;
        ShowStep(_step + 1);
        if (_step == StepCount) ContinueButton.Focus(FocusState.Programmatic);
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_step <= 1) return;
        ShowStep(_step - 1);
        if (_step == 1) NextButton.Focus(FocusState.Programmatic);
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
}
