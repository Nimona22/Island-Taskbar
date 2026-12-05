using System;
using IslandTaskbar.Adapters.Interfaces;
using Windows.UI.ViewManagement;

namespace IslandTaskbar.Adapters.Implementations
{
    internal sealed class WindowsHighContrastSource : IHighContrastSource
    {
        private readonly AccessibilitySettings _settings = new();
        private bool _disposed;

        internal WindowsHighContrastSource() => _settings.HighContrastChanged += OnChanged;
        public bool IsHighContrast => _settings.HighContrast;
        public event EventHandler? Changed;
        private void OnChanged(AccessibilitySettings sender, object args) => Changed?.Invoke(this, EventArgs.Empty);
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _settings.HighContrastChanged -= OnChanged;
            Changed = null;
        }
    }
}
