using System;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    /// <summary>Thread-safe service boundary for real Control Center radio, brightness, and shell handoffs (US-024).</summary>
    internal sealed class ControlCenterService : IDisposable
    {
        private readonly object _gate = new();
        private readonly IControlCenterService _source;
        private ControlCenterSnapshot _current;
        private bool _disposed;

        public ControlCenterService(IControlCenterService source)
        {
            ArgumentNullException.ThrowIfNull(source);
            _source = source;
            _source.Changed += OnSourceChanged;
            lock (_gate) _current = Normalize(_source.Current);
        }

        public ControlCenterSnapshot Current { get { lock (_gate) return _current; } }
        public event EventHandler? Changed;

        public Task RefreshAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed) return Task.CompletedTask;
            }
            return _source.RefreshAsync(cancellationToken);
        }

        public Task<RadioControlState> SetWifiAsync(bool enabled, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed) return Task.FromResult(_current.Wifi);
            }
            return _source.SetWifiAsync(enabled, cancellationToken);
        }

        public Task<RadioControlState> SetBluetoothAsync(bool enabled, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed) return Task.FromResult(_current.Bluetooth);
            }
            return _source.SetBluetoothAsync(enabled, cancellationToken);
        }

        public Task<BrightnessState> SetBrightnessAsync(int percent, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int clamped = Math.Clamp(percent, 0, 100);
            lock (_gate)
            {
                if (_disposed) return Task.FromResult(_current.Brightness);
            }
            return _source.SetBrightnessAsync(clamped, cancellationToken);
        }

        public Task<bool> OpenSettingsAsync(ControlCenterTarget target, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed) return Task.FromResult(false);
            }
            return _source.OpenSettingsAsync(target, cancellationToken);
        }

        public Task<ShellExperienceResult> OpenQuickSettingsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed) return Task.FromResult(new ShellExperienceResult(ShellExperienceStatus.Denied));
            }
            return _source.OpenQuickSettingsAsync(cancellationToken);
        }

        public Task<ShellExperienceResult> OpenCastAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed) return Task.FromResult(new ShellExperienceResult(ShellExperienceStatus.Denied));
            }
            return _source.OpenCastAsync(cancellationToken);
        }

        public Task<ShellExperienceResult> OpenProjectAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed) return Task.FromResult(new ShellExperienceResult(ShellExperienceStatus.Denied));
            }
            return _source.OpenProjectAsync(cancellationToken);
        }

        private void OnSourceChanged(object? sender, EventArgs e)
        {
            var next = Normalize(_source.Current);
            lock (_gate)
            {
                if (_disposed || next == _current) return;
                _current = next;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private static ControlCenterSnapshot Normalize(ControlCenterSnapshot snapshot)
        {
            BrightnessState brightness = snapshot.Brightness.IsSupported
                ? snapshot.Brightness with { Percent = Math.Clamp(snapshot.Brightness.Percent, 0, 100) }
                : BrightnessState.Unsupported;
            return snapshot with { Brightness = brightness };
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
