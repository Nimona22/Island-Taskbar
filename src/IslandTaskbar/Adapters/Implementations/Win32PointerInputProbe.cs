using IslandTaskbar.Adapters.Interfaces;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>CsWin32 pointer-input probe used by outside-click and hover tracking.</summary>
    internal sealed class Win32PointerInputProbe : IPointerInputProbe
    {
        public bool IsAnyMouseButtonDown() =>
            (PInvoke.GetAsyncKeyState(0x01) & 0x8000) != 0
            || (PInvoke.GetAsyncKeyState(0x02) & 0x8000) != 0
            || (PInvoke.GetAsyncKeyState(0x04) & 0x8000) != 0;

        public bool TryGetClientCursorPosition(nint windowHandle, out int clientX, out int clientY)
        {
            if (windowHandle != 0
                && PInvoke.GetCursorPos(out var pt)
                && PInvoke.ScreenToClient((HWND)windowHandle, ref pt))
            {
                clientX = pt.X;
                clientY = pt.Y;
                return true;
            }

            clientX = 0;
            clientY = 0;
            return false;
        }
    }
}
