using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Windowing;

namespace IslandTaskbar.Presentation.Windows;

/// <summary>Accessible D-006 consent surface. Close and Escape never acknowledge.</summary>
internal sealed partial class FirstRunWindow : Window
{
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal FirstRunWindow(bool canPersist, string? loadWarning)
    {
        InitializeComponent();
        // Standard overlapped, resizable window centered in the primary work area.
        DisplayArea area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        global::Windows.Graphics.RectInt32 work = area.WorkArea;
        int width = Math.Min(900, work.Width - 48);
        int height = Math.Min(820, work.Height - 48);
        AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2, width, height));
        if (!canPersist)
        {
            Warning.Text = (loadWarning ?? "Saved settings could not be read safely.") +
                " Settings are read-only. You can continue for this session, but this explanation will appear again next launch.";
            WarningBanner.Visibility = Visibility.Visible;
        }
        Closed += (_, _) => _completion.TrySetResult(false);
        Root.Loaded += (_, _) => CancelButton.Focus(FocusState.Programmatic);
    }

    internal Task<bool> PromptAsync()
    {
        Activate();
        return _completion.Task;
    }

    internal void DismissAfterStartup() => Close();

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