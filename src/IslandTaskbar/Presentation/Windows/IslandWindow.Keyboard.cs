using System;
using IslandTaskbar.Models;
using IslandTaskbar.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace IslandTaskbar.Presentation.Windows;

public sealed partial class IslandWindow
{
    private bool _composing;
    private long _focusVersion;
    private (ListViewBase List, string Key, int Index, long Version)? _launcherFocus;

    private void RequestPanelFocus(FocusState state)
    {
        // A panel switch can complete before its newly visible controls are loaded.
        long version = ++_focusVersion;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closing || _isClosed || DialogOpen || version != _focusVersion || !_isExpanded) return;
            WindowRoot.UpdateLayout();
            switch (IslandState.Mode)
            {
                case IslandMode.Taskbar:
                    if (!TryFocusControl(_lastTaskbarReturnTarget, state)) TryFocusControl(StartButton, state);
                    _lastTaskbarReturnTarget = null;
                    break;
                case IslandMode.Launcher:
                    TryFocusControl(LauncherSearchBox, state);
                    break;
                case IslandMode.ControlCenter:
                    TryFocusControl(ControlCenterOpenTaskbarButton, state);
                    break;
                case IslandMode.Notifications:
                    TryFocusControl(NotificationsOpenTaskbarButton, state);
                    break;
                case IslandMode.Music:
                    if (MusicState.CanTogglePlayback && TryFocusControl(PlayPauseButton, state)) break;
                    if (MusicState.HasSession && TryFocusControl(MusicSourceButton, state)) break;
                    TryFocusControl(CollapseButton, state);
                    break;
            }
        });
    }

    private bool TryFocusControl(Control? control, FocusState state) =>
        control is { IsEnabled: true, IsLoaded: true, IsTabStop: true, Visibility: Visibility.Visible } &&
        control.XamlRoot == WindowRoot.XamlRoot && IsDescendantOf(control, IslandSurface) && control.Focus(state);

    private static bool Modified()
    {
        static bool Down(VirtualKey key) =>
            (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
        return Down(VirtualKey.Control) || Down(VirtualKey.Menu) || Down(VirtualKey.Shift) ||
            Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows);
    }

    private async void OnLauncherSearchBoxPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_isClosed || _closing || DialogOpen || IslandState.Mode != IslandMode.Launcher ||
            e.Key is not (VirtualKey.Enter or VirtualKey.Down) || e.OriginalKey != e.Key) return;
        switch (LauncherState.SearchAction(e.Key == VirtualKey.Enter, _composing, Modified(), e.KeyStatus.WasKeyDown))
        {
            case SearchKeyAction.Activate:
                e.Handled = true;
                try { await LauncherState.ActivateOrLaunchAsync(LauncherState.SearchResults[0]); }
                catch (Exception failure) { System.Diagnostics.Debug.WriteLine($"Launcher Enter activation failed: {failure.GetType().Name}."); }
                break;
            case SearchKeyAction.Results:
                e.Handled = FocusRow(LauncherSearchResults, 0);
                break;
            case SearchKeyAction.Apps:
                e.Handled = FocusRow(LauncherAppsGrid, 0);
                break;
        }
    }

    private void OnTaskbarKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement element) return;
        if (element.DataContext is PinnedAppItemViewModel pin)
            Navigate(PinnedAppsListView, TaskbarState.Pins.IndexOf(pin), e);
        else if (element.DataContext is RunningWindowItemViewModel window)
            Navigate(RunningWindowsListView, TaskbarState.Windows.IndexOf(window), e);
    }

    private void OnLauncherAppsGridKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: AppPickerItemViewModel item })
            Navigate(LauncherAppsGrid, LauncherState.FilteredApps.IndexOf(item), e);
    }

    private void OnLauncherSearchResultsKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Left or VirtualKey.Right) return;
        if (e.OriginalSource is FrameworkElement { DataContext: LauncherSearchResultItemViewModel item })
            Navigate(LauncherSearchResults, LauncherState.SearchResults.IndexOf(item), e);
    }

    private void Navigate(ListViewBase list, int index, KeyRoutedEventArgs e)
    {
        if (e.Handled || index < 0 || Modified() || e.Key is not (VirtualKey.Left or VirtualKey.Right or
            VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End)) return;
        int columns = RenderedColumns(list, index);
        if (e.Key == VirtualKey.Up && index < columns && IslandState.Mode == IslandMode.Launcher)
        {
            e.Handled = LauncherSearchBox.Focus(FocusState.Keyboard);
            return;
        }
        GridKey key = e.Key switch
        {
            VirtualKey.Left => GridKey.Left, VirtualKey.Right => GridKey.Right,
            VirtualKey.Up => GridKey.Up, VirtualKey.Down => GridKey.Down,
            VirtualKey.Home => GridKey.Home, _ => GridKey.End
        };
        int next = GridNavigation.Target(index, list.Items.Count, columns, key,
            list.FlowDirection == FlowDirection.RightToLeft, i => Available(list, i));
        // Own the boundary too, otherwise GridView wraps to the following row.
        e.Handled = true;
        if (next != index) FocusRow(list, next);
    }

    private static bool Available(ListViewBase list, int index)
    {
        if (list.ContainerFromIndex(index) is not Control container) return true;
        return container.IsEnabled && container.Visibility == Visibility.Visible &&
            FindChild<Button>(container) is { IsEnabled: true, Visibility: Visibility.Visible };
    }

    private static int RenderedColumns(ListViewBase list, int index)
    {
        if (list.ItemsPanelRoot is not ItemsWrapGrid panel || list.ContainerFromIndex(index) is not FrameworkElement current)
            return 1;
        // ItemsWrapGrid has uniform slots. The same X in the next/previous row gives the
        // actual stride even when the cache begins mid-row or the final row is incomplete.
        var slot = LayoutInformation.GetLayoutSlot(current);
        int limit = Math.Min(list.Items.Count, panel.MaximumRowsOrColumns);
        for (int delta = 1; delta <= limit; delta++)
        {
            if (SameColumn(index + delta) || SameColumn(index - delta)) return delta;
        }
        // A single realized row has no repeated X. Its slot includes margin and rounding.
        return slot.Width > 0 ? Math.Clamp((int)Math.Round(panel.ActualWidth / slot.Width), 1, limit) : 1;

        bool SameColumn(int other)
        {
            if (other < 0 || other >= list.Items.Count || list.ContainerFromIndex(other) is not FrameworkElement item) return false;
            var candidate = LayoutInformation.GetLayoutSlot(item);
            return candidate.X == slot.X && candidate.Y != slot.Y;
        }
    }

    private bool FocusRow(ListViewBase list, int index)
    {
        if (_isClosed || _closing || DialogOpen || index < 0 || index >= list.Items.Count ||
            !list.IsLoaded || list.Visibility != Visibility.Visible) return false;
        long version = ++_focusVersion;
        var item = list.Items[index];
        list.ScrollIntoView(item, ScrollIntoViewAlignment.Default);
        if (list.ContainerFromIndex(index) is not FrameworkElement { IsLoaded: true }) list.UpdateLayout();
        if (TryFocus()) return true;
        // One bounded opportunity after asynchronous realization. A newer input, query,
        // or presentation invalidates it, including closing and reopening the same mode.
        object origin = FocusManager.GetFocusedElement(WindowRoot.XamlRoot);
        return DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (version == _focusVersion && !_isClosed && !_closing && !DialogOpen &&
                FocusManager.GetFocusedElement(WindowRoot.XamlRoot) == origin) TryFocus();
        });

        bool TryFocus() => version == _focusVersion && index < list.Items.Count && list.Items[index] == item &&
            list.ContainerFromIndex(index) is FrameworkElement container &&
            FindChild<Button>(container) is { IsEnabled: true, IsLoaded: true, Visibility: Visibility.Visible } button &&
            button.DataContext == item && button.Focus(FocusState.Keyboard);
    }

    private static string RowKey(object item) => item switch
    {
        LauncherSearchResultItemViewModel result => result.Key,
        AppPickerItemViewModel tile => LauncherViewModel.LaunchKeyOf(tile.Candidate.LaunchReference),
        _ => throw new ArgumentException("Unexpected launcher row.", nameof(item))
    };

    private void CaptureLauncherFocus(object? sender, EventArgs args)
    {
        _launcherFocus = null;
        if (_closing || _isClosed || DialogOpen || IslandState.Mode != IslandMode.Launcher ||
            FocusManager.GetFocusedElement(WindowRoot.XamlRoot) is not Button { FocusState: FocusState.Keyboard } button) return;
        ListViewBase list = IsDescendantOf(button, LauncherPinnedList) ? LauncherPinnedList :
            LauncherState.ShowStartGrid ? LauncherAppsGrid : LauncherSearchResults;
        if (!IsDescendantOf(button, list)) return;
        int index = list.Items.IndexOf(button.DataContext);
        if (index >= 0) _launcherFocus = (list, RowKey(button.DataContext), index, _focusVersion);
    }

    private void RestoreLauncherFocus(object? sender, EventArgs args)
    {
        if (_launcherFocus is not { } target) return;
        _launcherFocus = null;
        if (_closing || _isClosed || DialogOpen || target.Version != _focusVersion) return;
        var list = target.List;
        if (list.Items.Count == 0)
        {
            LauncherSearchBox.Focus(FocusState.Keyboard);
            return;
        }
        int index = Math.Min(target.Index, list.Items.Count - 1);
        bool Matches(int i) => StringComparer.OrdinalIgnoreCase.Equals(RowKey(list.Items[i]), target.Key);
        if (!Matches(index))
            for (int i = 0; i < list.Items.Count; i++)
                if (Matches(i)) { index = i; break; }
        if (FocusManager.GetFocusedElement(WindowRoot.XamlRoot) is Button focused &&
            focused.DataContext == list.Items[index] && IsDescendantOf(focused, list)) return;
        FocusRow(list, index);
    }
}
