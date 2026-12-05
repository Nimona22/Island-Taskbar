using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using IslandTaskbar.Adapters.Interfaces;
using Windows.UI.ViewManagement;

namespace IslandTaskbar.Adapters.Implementations
{
    internal sealed class WindowsHighContrastSource : IHighContrastSource
    {
        private readonly AccessibilitySettings _settings = new();
        private bool _disposed;
        private readonly IDisplayChangeSource? _nativeChanges;
        private readonly bool _winRtSubscribed;

        internal WindowsHighContrastSource(nint windowHandle)
        {
            try
            {
                _settings.HighContrastChanged += OnChanged;
                _winRtSubscribed = true;
            }
            catch (COMException error)
            {
                // Some unpackaged desktops refuse the WinRT event subscription (0x80070490).
                // WM_SETTINGCHANGE on our HWND remains event-driven and requires no polling.
                Trace.TraceWarning($"High Contrast WinRT notification unavailable; using owned-window settings notifications: {error}");
                _nativeChanges = new Win32DisplayChangeSource(windowHandle);
                _nativeChanges.Changed += OnNativeChanged;
            }
        }
        public bool IsHighContrast => _settings.HighContrast;
        public event EventHandler? Changed;
        private void OnChanged(AccessibilitySettings sender, object args) => Changed?.Invoke(this, EventArgs.Empty);
        private void OnNativeChanged(object? sender, EventArgs args) => Changed?.Invoke(this, EventArgs.Empty);
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_winRtSubscribed) _settings.HighContrastChanged -= OnChanged;
            if (_nativeChanges is not null)
            {
                _nativeChanges.Changed -= OnNativeChanged;
                _nativeChanges.Dispose();
            }
            Changed = null;
        }
    }
}
