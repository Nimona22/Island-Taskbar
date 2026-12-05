using System;
using System.Runtime.InteropServices;
using IslandTaskbar.Adapters.Interfaces;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Controls;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>Controls frame translucency on the owned window only; owns no native allocation.</summary>
    internal sealed unsafe class WindowsIslandBackdropEffects : IIslandBackdropEffects
    {
        private readonly HWND _window;
        internal WindowsIslandBackdropEffects(nint window) => _window = (HWND)window;
        public void SetEnabled(bool enabled)
        {
            int extent = enabled ? -1 : 0;
            MARGINS margins = new() { cxLeftWidth = extent, cxRightWidth = extent, cyTopHeight = extent, cyBottomHeight = extent };
            Marshal.ThrowExceptionForHR(PInvoke.DwmExtendFrameIntoClientArea(_window, &margins).Value);
        }
    }
}
