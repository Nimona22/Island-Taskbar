using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    /// <summary>Normalizes network snapshots and keeps the settings launch behind the adapter boundary.</summary>
    internal sealed class NetworkStatusService : IDisposable
    {
        private readonly object _gate = new();
        private readonly INetworkStatusService _source;
        private NetworkSnapshot _current;
        private bool _disposed;

        public NetworkStatusService(INetworkStatusService source)
        {
            ArgumentNullException.ThrowIfNull(source);
            _source = source;
            _source.Changed += OnSourceChanged;
            lock (_gate) _current = Normalize(_source.Current);
        }

        public NetworkSnapshot Current { get { lock (_gate) return _current; } }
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
                return await _source.OpenNetworkSettingsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Network settings request failed: {failure.GetType().Name}.");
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

        private static NetworkSnapshot Normalize(NetworkSnapshot snapshot)
        {
            if (!snapshot.IsAvailable) return NetworkSnapshot.Unavailable;
            string? profileName = string.IsNullOrWhiteSpace(snapshot.ProfileName) ? null : snapshot.ProfileName.Trim();
            return snapshot with { SignalBars = Math.Clamp(snapshot.SignalBars, 0, 5), ProfileName = profileName };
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
