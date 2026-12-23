using System;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using IslandTaskbar.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>Copies optional shell icons via IShellItemImageFactory first, falling back to SHGetFileInfo (D-014).</summary>
    internal static class ApplicationIconLoader
    {
        private const int IconSize = WindowIconPixels.HighResIconSize;

        internal static ApplicationIcon? Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return LoadOnSta(path);

            ApplicationIcon? result = null;
            Exception? failure = null;
            Thread sta = new(() =>
            {
                try { result = LoadOnSta(path); }
                catch (Exception error) { failure = error; }
            })
            {
                IsBackground = true,
                Name = "IslandTaskbar icon loader"
            };
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            if (failure is not null)
                Debug.WriteLine($"STA application icon load failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
            return result;
        }

        private static unsafe ApplicationIcon? LoadOnSta(string path)
        {
            int comResult = PInvoke.CoInitializeEx(null, COINIT.COINIT_APARTMENTTHREADED).Value;
            try
            {
                ApplicationIcon? primary = TryLoadFromShellItem(path);
                if (primary is not null) return primary;
                return TryLoadFromShellFileInfo(path);
            }
            finally
            {
                // Only balance CoInitializeEx when it returned S_OK (0) or S_FALSE (1), never RPC_E_CHANGED_MODE.
                if (comResult >= 0) PInvoke.CoUninitialize();
            }
        }

        private static unsafe ApplicationIcon? TryLoadFromShellItem(string path)
        {
            IShellItemImageFactory* factory = null;
            HBITMAP hBitmap = default;
            HDC dc = default;
            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                void* rawFactory = null;
                HRESULT hr;
                fixed (char* itemPath = path)
                {
                    hr = PInvoke.SHCreateItemFromParsingName(itemPath, null, &iid, &rawFactory);
                }
                if (hr.Failed || rawFactory == null) return null;
                factory = (IShellItemImageFactory*)rawFactory;

                SIZE size = new() { cx = IconSize, cy = IconSize };
                factory->GetImage(size, SIIGBF.SIIGBF_ICONONLY | SIIGBF.SIIGBF_BIGGERSIZEOK, &hBitmap);
                if (hBitmap == default) return null;

                BITMAP bmp = default;
                if (PInvoke.GetObject((HGDIOBJ)hBitmap, sizeof(BITMAP), &bmp) == 0 || bmp.bmWidth <= 0 || bmp.bmHeight <= 0)
                    return null;

                dc = PInvoke.CreateCompatibleDC(default);
                if (dc == default) return null;

                int width = bmp.bmWidth;
                int height = bmp.bmHeight;
                byte[] pixels = new byte[checked(width * height * 4)];
                BITMAPINFO info = new()
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)sizeof(BITMAPINFOHEADER),
                        biWidth = width,
                        biHeight = -height,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0 // BI_RGB
                    }
                };
                fixed (byte* buffer = pixels)
                {
                    int rows = PInvoke.GetDIBits(dc, hBitmap, 0, (uint)height, buffer, &info, DIB_USAGE.DIB_RGB_COLORS);
                    if (rows == 0) return null;
                }

                WindowIcon? normalized = WindowIconPixels.NormalizeToIcon(IconSize, width, height, pixels);
                if (normalized is null || !IsUsableIconPixels(normalized.Pixels)) return null;
                return new ApplicationIcon(normalized.Width, normalized.Height, ImmutableArray.CreateRange(normalized.Pixels));
            }
            catch (Exception failure) when (failure is COMException or Win32Exception or OverflowException or InvalidOperationException)
            {
                Debug.WriteLine($"IShellItemImageFactory icon lookup failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
                return null;
            }
            finally
            {
                if (dc != default && !PInvoke.DeleteDC(dc)) Debug.WriteLine("Application icon DC cleanup failed.");
                if (hBitmap != default && !PInvoke.DeleteObject((HGDIOBJ)hBitmap)) Debug.WriteLine("Application icon bitmap cleanup failed.");
                if (factory != null) factory->Release();
            }
        }

        private static unsafe ApplicationIcon? TryLoadFromShellFileInfo(string path)
        {
            SHFILEINFOW info = default;
            HDC dc = default;
            HBITMAP bitmap = default;
            HGDIOBJ previous = default;
            try
            {
                if (PInvoke.SHGetFileInfo(path, 0, ref info, SHGFI_FLAGS.SHGFI_ICON | SHGFI_FLAGS.SHGFI_LARGEICON) == 0 || info.hIcon == default)
                    return null;
                dc = PInvoke.CreateCompatibleDC(default);
                if (dc == default) return null;
                BITMAPINFO format = new()
                {
                    bmiHeader = new BITMAPINFOHEADER
                    { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = IconSize, biHeight = -IconSize, biPlanes = 1, biBitCount = 32 }
                };
                void* pixels = null;
                bitmap = PInvoke.CreateDIBSection(dc, &format, DIB_USAGE.DIB_RGB_COLORS, &pixels, default, 0);
                if (bitmap == default || pixels == null) return null;
                previous = PInvoke.SelectObject(dc, (HGDIOBJ)bitmap);
                if (previous == default || (nint)previous == -1) return null;
                Span<byte> surface = new(pixels, IconSize * IconSize * 4);
                surface.Clear();
                if (!PInvoke.DrawIconEx(dc, 0, 0, info.hIcon, IconSize, IconSize, 0, default, DI_FLAGS.DI_NORMAL)) return null;
                byte[] black = surface.ToArray();
                surface.Fill(255);
                if (!PInvoke.DrawIconEx(dc, 0, 0, info.hIcon, IconSize, IconSize, 0, default, DI_FLAGS.DI_NORMAL)) return null;
                for (int index = 0; index < black.Length; index += 4)
                {
                    int transparency = Math.Max(surface[index] - black[index],
                        Math.Max(surface[index + 1] - black[index + 1], surface[index + 2] - black[index + 2]));
                    black[index + 3] = (byte)Math.Clamp(255 - transparency, 0, 255);
                }
                if (!IsUsableIconPixels(black)) return null;
                return new(IconSize, IconSize, ImmutableArray.CreateRange(black));
            }
            finally
            {
                if (previous != default && (nint)previous != -1) PInvoke.SelectObject(dc, previous);
                if (bitmap != default && !PInvoke.DeleteObject((HGDIOBJ)bitmap)) Debug.WriteLine("Application icon bitmap cleanup failed.");
                if (dc != default && !PInvoke.DeleteDC(dc)) Debug.WriteLine("Application icon DC cleanup failed.");
                if (info.hIcon != default && !PInvoke.DestroyIcon(info.hIcon)) Debug.WriteLine("Application icon handle cleanup failed.");
            }
        }

        // Reject completely transparent icons and the Windows 11 SHGetFileInfo solid-black (0,0,0,255) corruption.
        internal static bool IsUsableIconPixels(ReadOnlySpan<byte> bgra)
        {
            if (bgra.Length == 0 || bgra.Length % 4 != 0) return false;
            bool hasAlpha = false;
            bool hasNonBlackColor = false;
            bool hasTransparent = false;
            for (int index = 0; index < bgra.Length; index += 4)
            {
                byte b = bgra[index];
                byte g = bgra[index + 1];
                byte r = bgra[index + 2];
                byte a = bgra[index + 3];
                if (a > 0) hasAlpha = true;
                if (a < 255) hasTransparent = true;
                if (b != 0 || g != 0 || r != 0) hasNonBlackColor = true;
                if (hasAlpha && (hasNonBlackColor || hasTransparent)) return true;
            }
            return false;
        }
    }
}
