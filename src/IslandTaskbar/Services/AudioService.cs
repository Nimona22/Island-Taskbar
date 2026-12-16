using System;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    internal sealed class AudioService : IDisposable
    {
        private readonly object _gate = new();
        private readonly IAudioService _source;
        private AudioSnapshot _current;
        private bool _disposed;

        public AudioService(IAudioService source)
        {
            ArgumentNullException.ThrowIfNull(source);
            _source = source;
            _source.Changed += OnSourceChanged;
            lock (_gate) _current = Normalize(_source.Current);
        }

        public AudioSnapshot Current { get { lock (_gate) return _current; } }
        public event EventHandler? Changed;

        public void SetVolumePercent(double percent)
        {
            if (double.IsNaN(percent)) return;
            float scalar = (float)Math.Clamp(percent / 100.0, 0.0, 1.0);
            lock (_gate)
            {
                if (_disposed || !_current.IsAvailable) return;
            }
            _source.SetVolumeScalar(scalar);
        }

        public void SetMute(bool muted)
        {
            lock (_gate)
            {
                if (_disposed || !_current.IsAvailable) return;
            }
            _source.SetMute(muted);
        }

        public void ToggleMute()
        {
            lock (_gate)
            {
                if (_disposed || !_current.IsAvailable) return;
            }
            _source.ToggleMute();
        }

        private void OnSourceChanged(object? sender, EventArgs e)
        {
            var next = Normalize(_source.Current);
            lock (_gate)
            {
                if (_disposed || next == _current) return;
                _current = next;
            }
            // Never invoke presentation handlers under the service lock: a dispatcher can execute inline.
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private static AudioSnapshot Normalize(AudioSnapshot snapshot)
        {
            if (!snapshot.IsAvailable) return AudioSnapshot.Unavailable;
            float clamped = float.IsNaN(snapshot.VolumeScalar) ? 0f : Math.Clamp(snapshot.VolumeScalar, 0f, 1f);
            return snapshot with { VolumeScalar = clamped };
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                Changed = null;
            }
            _source.Changed -= OnSourceChanged;
            _source.Dispose();
        }
    }
}
