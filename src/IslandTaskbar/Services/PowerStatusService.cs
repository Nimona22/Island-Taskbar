using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    /// <summary>Normalizes battery snapshots, coalesces duplicates, and keeps power settings behind the adapter boundary (US-017).</summary>
    internal sealed class PowerStatusService : IDisposable
    {
        private readonly object _gate = new();
        private readonly IPowerStatusService _source;
        private PowerStatusSnapshot _current;
        private bool _disposed;

        public PowerStatusService(IPowerStatusService source)
        {
            ArgumentNullException.ThrowIfNull(source);
            _source = source;
            _source.Changed += OnSourceChanged;
            lock (_gate) _current = Normalize(_source.Current);
        }

        public PowerStatusSnapshot Current { get { lock (_gate) return _current; } }
        public event EventHandler? Changed;

        public async Task<bool> OpenSettingsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed) return false;
            }
            try
            {
                return await _source.OpenPowerSettingsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Power settings request failed: {failure.GetType().Name}.");
                return false;
            }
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

        private static PowerStatusSnapshot Normalize(PowerStatusSnapshot snapshot)
        {
            if (!snapshot.IsAvailable) return PowerStatusSnapshot.Unavailable;
            if (!snapshot.HasBattery)
                return snapshot with { ChargePercent = 0, ChargeState = PowerChargeState.Unknown };
            int percent = Math.Clamp(snapshot.ChargePercent, 0, 100);
            return snapshot with { ChargePercent = percent };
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
