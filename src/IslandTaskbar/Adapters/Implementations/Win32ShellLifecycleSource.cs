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
    /// <summary>
    /// Subclasses the owned HWND for TaskbarCreated, WTS session unlock, and WM_QUERYENDSESSION/WM_ENDSESSION (US-021).
    /// </summary>
    internal sealed unsafe class Win32ShellLifecycleSource : IShellLifecycleSource
    {
        private readonly nuint _subclassIdentity;
        private readonly int _ownerThread = Environment.CurrentManagedThreadId;
        private readonly uint _taskbarCreatedMessage;
        private HWND _window;
        private GCHandle _self;
        private bool _wtsRegistered;

        internal Win32ShellLifecycleSource(nint windowHandle)
        {
            if (windowHandle == 0) throw new ArgumentException("A live window is required.", nameof(windowHandle));

            _taskbarCreatedMessage = PInvoke.RegisterWindowMessage("TaskbarCreated");
            if (_taskbarCreatedMessage == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not register TaskbarCreated window message.");
            }

            _window = (HWND)windowHandle;
            _self = GCHandle.Alloc(this);
            _subclassIdentity = (nuint)GCHandle.ToIntPtr(_self);
            if (!PInvoke.SetWindowSubclass(_window, &OnWindowMessage, _subclassIdentity, _subclassIdentity))
            {
                _self.Free();
                _window = default;
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not observe Windows shell lifecycle notifications.");
            }

            if (PInvoke.WTSRegisterSessionNotification(_window, PInvoke.NOTIFY_FOR_THIS_SESSION))
            {
                _wtsRegistered = true;
            }
            else
            {
                // Tolerate unavailable WTS cleanly in restricted or non-interactive sessions.
                Debug.WriteLine($"WTSRegisterSessionNotification unavailable ({Marshal.GetLastWin32Error()}).");
            }
        }

        internal uint TaskbarCreatedMessage => _taskbarCreatedMessage;

        public event EventHandler? ExplorerRestarted;
        public event EventHandler? SessionUnlocked;
        public event EventHandler? SessionEnding;

        public void Dispose()
        {
            if (_window == default) return;
            if (Environment.CurrentManagedThreadId != _ownerThread)
                throw new InvalidOperationException("Shell lifecycle notifications must be detached on the window thread.");

            if (_wtsRegistered)
            {
                if (!PInvoke.WTSUnRegisterSessionNotification(_window))
                    Debug.WriteLine($"WTSUnRegisterSessionNotification failed ({Marshal.GetLastWin32Error()}).");
                _wtsRegistered = false;
            }

            if (!PInvoke.RemoveWindowSubclass(_window, &OnWindowMessage, _subclassIdentity))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not detach Windows shell lifecycle notifications.");
            Release();
        }

        private void Release()
        {
            _window = default;
            _wtsRegistered = false;
            ExplorerRestarted = null;
            SessionUnlocked = null;
            SessionEnding = null;
            if (_self.IsAllocated) _self.Free();
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static LRESULT OnWindowMessage(HWND window, uint message, WPARAM wParam, LPARAM lParam,
            nuint subclassId, nuint reference)
        {
            // Native callbacks cannot propagate managed exceptions through the window procedure.
            try
            {
                if (GCHandle.FromIntPtr((nint)reference).Target is Win32ShellLifecycleSource source)
                {
                    if (message == PInvoke.WM_NCDESTROY)
                    {
                        if (source._wtsRegistered)
                        {
                            PInvoke.WTSUnRegisterSessionNotification(window);
                            source._wtsRegistered = false;
                        }
                        PInvoke.RemoveWindowSubclass(window, &OnWindowMessage, subclassId);
                        source.Release();
                    }
                    else if (message == source._taskbarCreatedMessage && source._taskbarCreatedMessage != 0)
                    {
                        source.ExplorerRestarted?.Invoke(source, EventArgs.Empty);
                    }
                    else if (message == PInvoke.WM_WTSSESSION_CHANGE
                        && (wParam.Value == PInvoke.WTS_SESSION_UNLOCK || wParam.Value == PInvoke.WTS_CONSOLE_CONNECT))
                    {
                        source.SessionUnlocked?.Invoke(source, EventArgs.Empty);
                    }
                    else if (message == PInvoke.WM_QUERYENDSESSION)
                    {
                        return new LRESULT(1);
                    }
                    else if (message == PInvoke.WM_ENDSESSION && wParam.Value != 0)
                    {
                        source.SessionEnding?.Invoke(source, EventArgs.Empty);
                    }
                }
            }
            catch (Exception error)
            {
                Debug.WriteLine($"Windows shell lifecycle notification failed: {error}");
            }
            return PInvoke.DefSubclassProc(window, message, wParam, lParam);
        }
    }
}
