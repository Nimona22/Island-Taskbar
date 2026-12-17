using System;
using IslandTaskbar.Adapters.Interfaces;

namespace IslandTaskbar.Services
{
    /// <summary>
    /// Coordinates real audio-reactive waveform capture strictly while enabled and Music Mode is visibly active (US-023).
    /// </summary>
    internal sealed class AudioVisualizerService : IDisposable
    {
        private readonly IAudioLevelService _levels;
        private readonly object _gate = new();
        private readonly float[] _bands;
        private bool _isEnabled;
        private bool _isSurfaceActive;
        private bool _isCapturing;
        private bool _disposed;

        internal AudioVisualizerService(IAudioLevelService levels, bool initiallyEnabled = true)
        {
            _levels = levels ?? throw new ArgumentNullException(nameof(levels));
            _bands = new float[Math.Max(1, _levels.BandCount)];
            _isEnabled = initiallyEnabled;
            _levels.LevelsChanged += OnAdapterLevelsChanged;
        }

        internal int BandCount => _bands.Length;
        internal bool IsAvailable => _levels.IsAvailable;
        internal bool IsEnabled { get { lock (_gate) return _isEnabled; } }
        internal bool IsCapturing { get { lock (_gate) return _isCapturing; } }

        internal event EventHandler? LevelsChanged;
        internal event EventHandler? StateChanged;

        internal void CopyLevels(Span<float> destination)
        {
            lock (_gate)
            {
                int count = Math.Min(destination.Length, _bands.Length);
                _bands.AsSpan(0, count).CopyTo(destination);
            }
        }

        internal void SetEnabled(bool enabled)
        {
            bool changed;
            lock (_gate)
            {
                if (_disposed || _isEnabled == enabled) return;
                _isEnabled = enabled;
                changed = true;
            }

            ReconcileCapture();
            if (changed) StateChanged?.Invoke(this, EventArgs.Empty);
        }

        internal void SetSurfaceActive(bool active)
        {
            lock (_gate)
            {
                if (_disposed || _isSurfaceActive == active) return;
                _isSurfaceActive = active;
            }

            ReconcileCapture();
        }

        private void ReconcileCapture()
        {
            bool shouldCapture;
            bool stateChanged = false;
            bool clearedNonZero = false;

            lock (_gate)
            {
                if (_disposed) return;
                shouldCapture = _isEnabled && _isSurfaceActive;
                if (_isCapturing == shouldCapture) return;
                _isCapturing = shouldCapture;
                stateChanged = true;
                if (!shouldCapture)
                {
                    for (int i = 0; i < _bands.Length; i++)
                    {
                        if (_bands[i] != 0f)
                        {
                            _bands[i] = 0f;
                            clearedNonZero = true;
                        }
                    }
                }
            }

            _levels.SetActive(shouldCapture);

            if (clearedNonZero) LevelsChanged?.Invoke(this, EventArgs.Empty);
            if (stateChanged) StateChanged?.Invoke(this, EventArgs.Empty);
        }

        private void OnAdapterLevelsChanged(object? sender, EventArgs e)
        {
            bool publish;
            lock (_gate)
            {
                if (_disposed || !_isCapturing) return;
                _levels.CopyBands(_bands);
                publish = true;
            }

            if (publish) LevelsChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _isSurfaceActive = false;
                _isCapturing = false;
                Array.Clear(_bands);
                LevelsChanged = null;
                StateChanged = null;
            }

            _levels.LevelsChanged -= OnAdapterLevelsChanged;
            _levels.SetActive(false);
            _levels.Dispose();
        }
    }
}
