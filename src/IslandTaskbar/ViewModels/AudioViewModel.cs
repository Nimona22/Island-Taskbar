using System;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    internal sealed class AudioViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly AudioService _service;
        private readonly Action<Action> _dispatcher;
        private readonly object _gate = new();
        private AudioSnapshot _snapshot;
        private bool _isUpdatingFromService;
        private bool _disposed;

        public AudioViewModel(AudioService service, Action<Action> dispatcher)
        {
            ArgumentNullException.ThrowIfNull(service);
            ArgumentNullException.ThrowIfNull(dispatcher);
            _service = service;
            _dispatcher = dispatcher;
            _snapshot = service.Current;
            _service.Changed += OnChanged;
            // Close the read/subscribe gap if the supplied service updated during construction.
            lock (_gate) _snapshot = service.Current;
        }

        public double VolumePercent
        {
            get
            {
                lock (_gate) return ComputePercent(_snapshot);
            }
        }

        public string VolumeText
        {
            get
            {
                lock (_gate) return ComputeVolumeText(_snapshot);
            }
        }

        public bool IsMuted
        {
            get
            {
                lock (_gate) return _snapshot.IsAvailable && _snapshot.IsMuted;
            }
        }

        public bool IsAvailable
        {
            get
            {
                lock (_gate) return _snapshot.IsAvailable;
            }
        }

        public string MuteGlyph
        {
            get
            {
                lock (_gate) return ComputeMuteGlyph(_snapshot);
            }
        }

        public string AccessibleName
        {
            get
            {
                lock (_gate) return ComputeAccessibleName(_snapshot);
            }
        }

        public string MuteAccessibleName
        {
            get
            {
                lock (_gate)
                {
                    if (!_snapshot.IsAvailable) return "Volume unavailable";
                    return _snapshot.IsMuted ? "Unmute audio" : "Mute audio";
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetVolumePercent(double percent)
        {
            if (double.IsNaN(percent)) return;
            double clamped = Math.Clamp(percent, 0.0, 100.0);
            lock (_gate)
            {
                if (_disposed || _isUpdatingFromService || !_snapshot.IsAvailable) return;
                if (Math.Abs(clamped - (_snapshot.VolumeScalar * 100.0)) < 0.01) return;
            }
            _service.SetVolumePercent(clamped);
        }

        public void ToggleMute()
        {
            if (Volatile.Read(ref _disposed)) return;
            _service.ToggleMute();
        }

        private void OnChanged(object? sender, EventArgs e)
        {
            if (!Volatile.Read(ref _disposed)) _dispatcher(ApplyCurrent);
        }

        private void ApplyCurrent()
        {
            AudioSnapshot previous;
            AudioSnapshot current;
            lock (_gate)
            {
                if (_disposed) return;
                previous = _snapshot;
                current = _service.Current;
                _snapshot = current;
                _isUpdatingFromService = true;
            }
            try
            {
                double prevPercent = ComputePercent(previous);
                double nextPercent = ComputePercent(current);
                if (prevPercent != nextPercent) Notify(nameof(VolumePercent));
                if (ComputeVolumeText(previous) != ComputeVolumeText(current)) Notify(nameof(VolumeText));
                if ((previous.IsAvailable && previous.IsMuted) != (current.IsAvailable && current.IsMuted)) Notify(nameof(IsMuted));
                if (previous.IsAvailable != current.IsAvailable) Notify(nameof(IsAvailable));
                if (ComputeMuteGlyph(previous) != ComputeMuteGlyph(current)) Notify(nameof(MuteGlyph));
                if (ComputeAccessibleName(previous) != ComputeAccessibleName(current)) Notify(nameof(AccessibleName));
                if (previous.IsAvailable != current.IsAvailable || previous.IsMuted != current.IsMuted) Notify(nameof(MuteAccessibleName));
            }
            finally
            {
                lock (_gate) _isUpdatingFromService = false;
            }
        }

        private void Notify(string propertyName)
        {
            if (!Volatile.Read(ref _disposed))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private static double ComputePercent(AudioSnapshot snapshot)
        {
            if (!snapshot.IsAvailable) return 0;
            return Math.Clamp(Math.Round(snapshot.VolumeScalar * 100.0, MidpointRounding.AwayFromZero), 0.0, 100.0);
        }

        private static string ComputeVolumeText(AudioSnapshot snapshot)
        {
            if (!snapshot.IsAvailable) return "Unavailable";
            if (snapshot.IsMuted) return "Muted";
            return $"{((int)ComputePercent(snapshot)).ToString(CultureInfo.InvariantCulture)}%";
        }

        private static string ComputeMuteGlyph(AudioSnapshot snapshot)
        {
            if (!snapshot.IsAvailable || snapshot.IsMuted) return "\uE74F";
            double percent = ComputePercent(snapshot);
            if (percent <= 0) return "\uE992";
            if (percent <= 33) return "\uE993";
            if (percent <= 66) return "\uE994";
            return "\uE995";
        }

        private static string ComputeAccessibleName(AudioSnapshot snapshot)
        {
            if (!snapshot.IsAvailable) return "Volume unavailable";
            int percent = (int)ComputePercent(snapshot);
            return snapshot.IsMuted
                ? $"Volume muted, {percent.ToString(CultureInfo.InvariantCulture)}%"
                : $"Volume {percent.ToString(CultureInfo.InvariantCulture)}%";
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            _service.Changed -= OnChanged;
            _service.Dispose();
        }
    }
}
