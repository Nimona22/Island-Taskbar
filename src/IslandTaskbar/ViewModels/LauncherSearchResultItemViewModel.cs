using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using IslandTaskbar.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace IslandTaskbar.ViewModels
{
    internal enum LauncherSearchResultKind
    {
        OpenWindow,
        RecentOpened,
        MostUsed,
        PinnedApp,
        InstalledApp
    }

    public sealed class LauncherSearchResultItemViewModel
    {
        private readonly WindowIcon? _windowIcon;
        private readonly ApplicationIcon? _appIcon;
        private WriteableBitmap? _bitmap;
        private bool _iconLoaded;

        internal LauncherSearchResultItemViewModel(RunningWindow window)
        {
            Key = $"window:{window.Id}";
            Kind = LauncherSearchResultKind.OpenWindow;
            Window = window;
            DisplayName = string.IsNullOrWhiteSpace(window.Title) ? window.ProcessName : window.Title;
            _windowIcon = window.Icon;
        }

        internal LauncherSearchResultItemViewModel(PinnedApp pin, ApplicationIcon? icon, RunningWindow? runningWindow,
            LauncherSearchResultKind kind = LauncherSearchResultKind.PinnedApp)
        {
            Kind = kind;
            Key = LauncherViewModel.LaunchKeyOf(pin.LaunchReference);
            PinId = pin.Id;
            Window = runningWindow;
            DisplayName = pin.DisplayName;
            _appIcon = icon;
            _windowIcon = runningWindow?.Icon;
        }

        internal LauncherSearchResultItemViewModel(InstalledAppCandidate candidate,
            LauncherSearchResultKind kind = LauncherSearchResultKind.InstalledApp)
        {
            Kind = kind;
            Key = LauncherViewModel.LaunchKeyOf(candidate.LaunchReference);
            Candidate = candidate;
            DisplayName = candidate.DisplayName;
            _appIcon = candidate.Icon;
        }

        internal string Key { get; }
        internal bool Matches(LauncherSearchResultItemViewModel other) =>
            Kind == other.Kind && PinId == other.PinId && Window == other.Window && Candidate == other.Candidate &&
            DisplayName == other.DisplayName && _appIcon == other._appIcon;

        internal LauncherSearchResultKind Kind { get; }
        internal RunningWindow? Window { get; }
        internal PinId? PinId { get; }
        internal InstalledAppCandidate? Candidate { get; }

        public string DisplayName { get; }
        public string BadgeText => Kind switch
        {
            LauncherSearchResultKind.OpenWindow => "Open window",
            LauncherSearchResultKind.RecentOpened => "Recent",
            LauncherSearchResultKind.MostUsed => "Most used",
            LauncherSearchResultKind.PinnedApp => "Pinned",
            _ => "App"
        };
        public string AccessibleName => $"{DisplayName}, {BadgeText}";

        public WriteableBitmap? Icon
        {
            get
            {
                if (_iconLoaded) return _bitmap;
                _iconLoaded = true;
                if (_appIcon is { Width: > 0, Height: > 0 } appIcon)
                    _bitmap = CreateBitmap(appIcon.Width, appIcon.Height, appIcon.Pixels.AsSpan());
                else if (_windowIcon is { Width: > 0, Height: > 0 } windowIcon)
                    _bitmap = CreateBitmap(windowIcon.Width, windowIcon.Height, windowIcon.Pixels);
                return _bitmap;
            }
        }

        public Visibility IconVisibility =>
            (_appIcon is { Width: > 0, Height: > 0 } || _windowIcon is { Width: > 0, Height: > 0 })
                ? Visibility.Visible
                : Visibility.Collapsed;

        public Visibility FallbackVisibility =>
            (_appIcon is { Width: > 0, Height: > 0 } || _windowIcon is { Width: > 0, Height: > 0 })
                ? Visibility.Collapsed
                : Visibility.Visible;

        private static WriteableBitmap CreateBitmap(int width, int height, ReadOnlySpan<byte> source)
        {
            var bitmap = new WriteableBitmap(width, height);
            using Stream pixels = bitmap.PixelBuffer.AsStream();
            pixels.Write(source);
            bitmap.Invalidate();
            return bitmap;
        }
    }
}
