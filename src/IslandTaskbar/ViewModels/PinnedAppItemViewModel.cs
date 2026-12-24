using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using IslandTaskbar.Models;

namespace IslandTaskbar.ViewModels
{
    public sealed class PinnedAppItemViewModel : INotifyPropertyChanged
    {
        private PinnedApp _pin;
        private PinnedAppRuntimeState? _runtime;
        private RunningWindow? _runningWindow;
        private ImageSource? _icon;

        internal PinnedAppItemViewModel(PinnedApp pin, PinnedAppRuntimeState? runtime, RunningWindow? runningWindow = null)
        {
            _pin = pin;
            _runtime = runtime;
            _runningWindow = runningWindow;
            SetIcon(runtime?.Resolution?.Application?.Icon);
        }
        internal PinId Id => _pin.Id;
        internal RunningWindowId? PrimaryRunningWindowId => _runningWindow?.Id;
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Title => _pin.DisplayName;
        public string AccessibleName => $"{Title}, pinned application, {Availability}";
        public string Availability => _runtime?.Resolution?.Status switch
        {
            ApplicationResolutionStatus.Available => IsRunning ? "running" : "available",
            ApplicationResolutionStatus.Missing => "unavailable, target missing",
            ApplicationResolutionStatus.Unsupported => "unavailable, unsupported target",
            ApplicationResolutionStatus.AccessDenied => "unavailable, access denied",
            ApplicationResolutionStatus.Failed => "availability unknown, retry available",
            _ => "availability unknown"
        };
        public string AutomationId => $"PinnedApp_{_pin.Id.Value:N}";
        public ImageSource? Icon => _icon;
        public Visibility IconVisibility => _icon is null ? Visibility.Collapsed : Visibility.Visible;
        public Visibility FallbackVisibility => _icon is null ? Visibility.Visible : Visibility.Collapsed;
        public bool IsRunning => _runningWindow is not null || _runtime?.Presence == ApplicationPresence.Running;
        public bool IsActiveWindow => _runningWindow?.IsActive == true;
        public Visibility RunningVisibility => _runningWindow is not null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility IndicatorVisibility => IsRunning ? Visibility.Visible : Visibility.Collapsed;
        public double IndicatorWidth => (double)Application.Current.Resources[IsActiveWindow ? "Taskbar.Indicator.ActiveWidth" : "Space.Micro"];
        public Brush IndicatorBrush => (Brush)Application.Current.Resources[IsActiveWindow ? "Music.Waveform.Fill" : "Music.Text.Secondary"];
        public string StateGlyph => _runtime?.Resolution?.Status != ApplicationResolutionStatus.Available ? "!" : "";
        public bool CanRetry => _runtime?.Resolution?.Status is not null and not ApplicationResolutionStatus.Available;

        internal void Update(PinnedApp pin, PinnedAppRuntimeState? runtime, RunningWindow? runningWindow = null)
        {
            _pin = pin;
            _runtime = runtime;
            _runningWindow = runningWindow;
            SetIcon(runtime?.Resolution?.Application?.Icon);
            foreach (string name in new[] { nameof(Title), nameof(AccessibleName), nameof(Availability), nameof(Icon),
                nameof(IconVisibility), nameof(FallbackVisibility), nameof(IsRunning), nameof(IsActiveWindow),
                nameof(RunningVisibility), nameof(IndicatorVisibility), nameof(IndicatorWidth), nameof(IndicatorBrush),
                nameof(StateGlyph), nameof(CanRetry) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        private void SetIcon(ApplicationIcon? icon)
        {
            _icon = null;
            if (icon is null || icon.Width <= 0 || icon.Height <= 0) return;
            var bitmap = new WriteableBitmap(icon.Width, icon.Height);
            using Stream pixels = bitmap.PixelBuffer.AsStream(); pixels.Write(icon.Pixels.AsSpan()); bitmap.Invalidate(); _icon = bitmap;
        }
    }
}
