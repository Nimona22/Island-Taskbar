using System;
using System.Threading;
using IslandTaskbar.Adapters.Interfaces;

namespace IslandTaskbar.Services
{
    /// <summary>Serializes appearance changes on the window dispatcher, never on a WinRT event thread.</summary>
    internal sealed class HighContrastCoordinator : IDisposable
    {
        private readonly IHighContrastSource _source;
        private readonly IIslandAppearance _appearance;
        private readonly Func<Action, bool> _enqueue;
        private readonly Action<Exception> _report;
        private int _pending;
        private volatile bool _disposed;
        private bool _started;
        private bool? _applied;

        internal HighContrastCoordinator(IHighContrastSource source, IIslandAppearance appearance,
            Func<Action, bool> enqueue, Action<Exception> report)
        {
            _source = source;
            _appearance = appearance;
            _enqueue = enqueue;
            _report = report;
        }

        // Start and Dispose are called on the UI thread. Subscribe before reading initial state.
        internal void Start()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) throw new InvalidOperationException("Appearance monitoring already started.");
            _started = true;
            _source.Changed += OnChanged;
            Refresh();
        }

        private void OnChanged(object? sender, EventArgs e)
        {
            if (_disposed || Interlocked.Exchange(ref _pending, 1) != 0) return;
            if (!_enqueue(() =>
            {
                Interlocked.Exchange(ref _pending, 0);
                if (!_disposed) Refresh();
            }))
            {
                Interlocked.Exchange(ref _pending, 0);
                _report(new InvalidOperationException("High Contrast refresh rejected by the shutting-down dispatcher."));
            }
        }

        private void Refresh()
        {
            try
            {
                bool highContrast = _source.IsHighContrast;
                // Same-mode events can change the selected contrast palette; refresh its system colors.
                if (_applied == highContrast && !highContrast) return;
                if (highContrast) _appearance.ApplyHighContrast();
                else _appearance.ApplyNormal();
                _applied = highContrast;
            }
            catch (Exception error) { BackdropFailed(error); }
        }

        internal void BackdropFailed(Exception error)
        {
            if (_disposed) return;
            _applied = null; // Fallback is a different appearance even if the last normal apply succeeded.
            _report(error);
            try { _appearance.UseOpaqueFallback(); }
            catch (Exception fallbackError) { _report(fallbackError); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _source.Changed -= OnChanged;
            try { _source.Dispose(); }
            catch (Exception error) { _report(error); }
            try { _appearance.Dispose(); }
            catch (Exception error) { _report(error); }
        }
    }
}
