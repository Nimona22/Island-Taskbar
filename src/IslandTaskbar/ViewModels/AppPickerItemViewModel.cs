using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using IslandTaskbar.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace IslandTaskbar.ViewModels
{
    public sealed class AppPickerItemViewModel
    {
        private WriteableBitmap? _icon;
        private bool _iconLoaded;

        internal AppPickerItemViewModel(InstalledAppCandidate candidate) => Candidate = candidate;
        internal InstalledAppCandidate Candidate { get; }
        public string DisplayName => Candidate.DisplayName;
        public Visibility FallbackVisibility => Candidate.Icon is not { Width: > 0, Height: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        public WriteableBitmap? Icon => AppIconCache.GetOrCreate(Candidate.Icon, CreateBitmap, ref _iconLoaded, ref _icon);

        private static WriteableBitmap CreateBitmap(ApplicationIcon icon)
        {
            var bitmap = new WriteableBitmap(icon.Width, icon.Height);
            using Stream pixels = bitmap.PixelBuffer.AsStream();
            pixels.Write(icon.Pixels.AsSpan());
            bitmap.Invalidate();
            return bitmap;
        }
    }
}
