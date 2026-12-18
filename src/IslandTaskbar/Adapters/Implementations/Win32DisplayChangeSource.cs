using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IslandTaskbar.Adapters.Interfaces;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>Observes the owned HWND; never changes the display, Windows preferences or window ordering.</summary>
    internal sealed unsafe class Win32DisplayChangeSource : IDisplayChangeSource
    {
        private readonly nuint _subclassIdentity;
        private readonly int _ownerThread = Environment.CurrentManagedThreadId;
        private HWND _window;
        private GCHandle _self;

        internal Win32DisplayChangeSource(nint windowHandle)
        {
            if (windowHandle == 0) throw new ArgumentException("A live window is required.", nameof(windowHandle));
            _window = (HWND)windowHandle;
            _self = GCHandle.Alloc(this);
            // The callback/ID pair must be unique per observer, even when observers share an HWND.
            // The live GCHandle is unique until this observer detaches and releases it.
            _subclassIdentity = (nuint)GCHandle.ToIntPtr(_self);
            if (!PInvoke.SetWindowSubclass(_window, &OnWindowMessage, _subclassIdentity, _subclassIdentity))
            {
                _self.Free();
                _window = default;
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not observe Windows display notifications.");
            }
        }

        public event EventHandler? Changed;

        public void Dispose()
        {
            if (_window == default) return;
            if (Environment.CurrentManagedThreadId != _ownerThread)
                throw new InvalidOperationException("Display notifications must be detached on the window thread.");
            if (!PInvoke.RemoveWindowSubclass(_window, &OnWindowMessage, _subclassIdentity))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not detach Windows display notifications.");
            Release();
        }

        private void Release()
        {
            _window = default;
            Changed = null;
            if (_self.IsAllocated) _self.Free();
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static LRESULT OnWindowMessage(HWND window, uint message, WPARAM wParam, LPARAM lParam,
            nuint subclassId, nuint reference)
        {
            // Native callbacks cannot propagate managed exceptions through the window procedure.
            try
            {
                if (GCHandle.FromIntPtr((nint)reference).Target is Win32DisplayChangeSource source)
                {
                    if (message == PInvoke.WM_NCDESTROY)
                    {
                        PInvoke.RemoveWindowSubclass(window, &OnWindowMessage, subclassId);
                        source.Release();
                    }
                    else if (message == PInvoke.WM_DISPLAYCHANGE || message == PInvoke.WM_DPICHANGED || message == PInvoke.WM_SETTINGCHANGE)
                    {
                        source.Changed?.Invoke(source, EventArgs.Empty);
                    }
                }
            }
            catch (Exception error)
            {
                Debug.WriteLine($"Windows display notification failed: {error.GetType().Name} (0x{error.HResult:X8}).");
            }
            return PInvoke.DefSubclassProc(window, message, wParam, lParam);
        }
    }
}

