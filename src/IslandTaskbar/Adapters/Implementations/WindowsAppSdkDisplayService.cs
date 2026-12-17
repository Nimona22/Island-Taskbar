using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using IslandTaskbar.Adapters.Interfaces;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>
    /// Reads the primary monitor bounds in physical pixels via Win32 monitor enumeration (D-019, US-020).
    /// </summary>
    internal sealed unsafe class WindowsAppSdkDisplayService : IDisplayService
    {
        private const uint MonitorInfoPrimaryFlag = 1;

        public (int X, int Y, int Width, int Height) GetPrimaryDisplayBounds()
        {
            var state = new MonitorEnumerationState();
            GCHandle handle = GCHandle.Alloc(state);
            BOOL enumerated;
            try
            {
                enumerated = PInvoke.EnumDisplayMonitors(
                    default(HDC),
                    null,
                    &OnMonitorEnumerated,
                    (LPARAM)GCHandle.ToIntPtr(handle));
            }
            finally
            {
                if (handle.IsAllocated)
                {
                    handle.Free();
                }
            }

            if (state.Failure is not null)
            {
                throw new InvalidOperationException("Failed to enumerate display monitors.", state.Failure);
            }

            if (state.PrimaryBounds is { } primary)
            {
                return primary;
            }

            if (state.FirstValidBounds is { } fallback)
            {
                Debug.WriteLine("No monitor reported MONITORINFOF_PRIMARY; falling back to the first valid display monitor.");
                return fallback;
            }

            if (!enumerated)
            {
                throw new InvalidOperationException("Win32 EnumDisplayMonitors failed while resolving the primary display.");
            }

            // Diagnostic-only probe before failing cleanly when Win32 returns zero valid monitors.
            try
            {
                var diagnostic = DisplayArea.Primary;
                Debug.WriteLine($"EnumDisplayMonitors returned zero valid monitors; DisplayArea.Primary={(diagnostic is null ? "null" : diagnostic.OuterBounds.ToString())}.");
            }
            catch (Exception error)
            {
                Debug.WriteLine($"EnumDisplayMonitors returned zero valid monitors; DisplayArea.Primary probe failed: {error.Message}");
            }

            throw new InvalidOperationException("The primary display is unavailable.");
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static BOOL OnMonitorEnumerated(HMONITOR monitor, HDC hdc, RECT* clipRect, LPARAM data)
        {
            try
            {
                if (GCHandle.FromIntPtr(data.Value).Target is not MonitorEnumerationState state)
                {
                    return false;
                }

                MONITORINFO info = new() { cbSize = (uint)sizeof(MONITORINFO) };
                if (!PInvoke.GetMonitorInfo(monitor, &info))
                {
                    return true;
                }

                int width = checked(info.rcMonitor.right - info.rcMonitor.left);
                int height = checked(info.rcMonitor.bottom - info.rcMonitor.top);
                if (width <= 0 || height <= 0)
                {
                    return true;
                }

                var bounds = (info.rcMonitor.left, info.rcMonitor.top, width, height);
                state.FirstValidBounds ??= bounds;
                if ((info.dwFlags & MonitorInfoPrimaryFlag) != 0)
                {
                    state.PrimaryBounds ??= bounds;
                }
            }
            catch (Exception failure)
            {
                try
                {
                    if (GCHandle.FromIntPtr(data.Value).Target is MonitorEnumerationState state)
                    {
                        state.Failure ??= failure;
                    }
                }
                catch
                {
                    // Never allow managed exceptions to escape a native callback frame.
                }

                return false;
            }

            return true;
        }

        private sealed class MonitorEnumerationState
        {
            internal (int X, int Y, int Width, int Height)? PrimaryBounds;
            internal (int X, int Y, int Width, int Height)? FirstValidBounds;
            internal Exception? Failure;
        }
    }
}
