using System;
using IslandTaskbar.Adapters.Interfaces;

namespace IslandTaskbar.Services
{
    /// <summary>US-014: one pending UI refresh; read current display state only when dispatched.</summary>
    internal sealed class DisplayRefreshCoordinator : IDisposable
    {
        private readonly IDisplayChangeSource _source;
        private readonly Func<Action, bool> _enqueue;
        private readonly Action _refresh;
        private bool _pending;
        private bool _disposed;

        // Source and dispatcher callbacks are confined to the owned HWND's thread.
        internal DisplayRefreshCoordinator(IDisplayChangeSource source, Func<Action, bool> enqueue, Action refresh)
        {
            _source = source;
            _enqueue = enqueue;
            _refresh = refresh;
            source.Changed += OnChanged;
        }

        private void OnChanged(object? sender, EventArgs e)
        {
            if (_disposed || _pending) return;
            _pending = true;
            if (!_enqueue(() =>
            {
                _pending = false;
                if (!_disposed) _refresh();
            }))
            {
                _pending = false;
                System.Diagnostics.Debug.WriteLine("Display refresh rejected by the shutting-down dispatcher.");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _source.Changed -= OnChanged;
            _source.Dispose();
        }
    }
}
