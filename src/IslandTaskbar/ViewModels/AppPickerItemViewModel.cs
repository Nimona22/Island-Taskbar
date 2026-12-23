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
        internal AppPickerItemViewModel(InstalledAppCandidate candidate) => Candidate = candidate;
        internal InstalledAppCandidate Candidate { get; }
        public string DisplayName => Candidate.DisplayName;
        public Visibility FallbackVisibility => Candidate.Icon is null ? Visibility.Visible : Visibility.Collapsed;
        public WriteableBitmap? Icon
        {
            get
            {
                if (Candidate.Icon is not { } icon) return null;
                var bitmap = new WriteableBitmap(icon.Width, icon.Height);
                using Stream pixels = bitmap.PixelBuffer.AsStream();
                pixels.Write(icon.Pixels.AsSpan());
                bitmap.Invalidate();
                return bitmap;
            }
        }
    }
}
