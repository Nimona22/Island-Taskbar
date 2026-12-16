using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Windows.Networking.Connectivity;
using Windows.System;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>Event-driven, read-only Windows connectivity adapter (US-016); no transfer-rate metrics.</summary>
    internal sealed class WinRTNetworkStatusService : INetworkStatusService
    {
        private const uint EthernetIanaType = 6;
        private const uint WifiIanaType = 71;
        private readonly object _gate = new();
        private NetworkSnapshot _current = NetworkSnapshot.Unavailable;
        private long _generation;
        private bool _disposed;

        public WinRTNetworkStatusService()
        {
            NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
            Refresh();
        }

        public NetworkSnapshot Current
        {
            get
            {
                lock (_gate) return _current;
            }
        }

        public event EventHandler? Changed;

        public async Task<bool> OpenNetworkSettingsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool wifi;
            lock (_gate) wifi = !_disposed && _current.Transport == NetworkTransportKind.Wifi;
            if (wifi && await TryLaunchAsync("ms-settings:network-wifi", cancellationToken).ConfigureAwait(false))
                return true;
            return await TryLaunchAsync("ms-settings:network", cancellationToken).ConfigureAwait(false);
        }

        private void OnNetworkStatusChanged(object sender) => Refresh();

        private void Refresh()
        {
            long generation = Interlocked.Increment(ref _generation);
            NetworkSnapshot next;
            try
            {
                next = ReadCurrent();
            }
            catch (Exception failure) when (IsNetworkFailure(failure))
            {
                Debug.WriteLine($"Network status refresh failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
                next = NetworkSnapshot.Unavailable;
            }

            bool changed;
            lock (_gate)
            {
                if (_disposed || generation != _generation) return;
                changed = next != _current;
                if (changed) _current = next;
            }
            // Never invoke presentation handlers under the adapter lock.
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        private static NetworkSnapshot ReadCurrent()
        {
            ConnectionProfile? profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile is null)
                return new NetworkSnapshot(true, NetworkTransportKind.Unknown, NetworkConnectivityKind.Disconnected, 0, null);

            NetworkTransportKind transport = ReadTransport(profile);
            var connectivity = profile.GetNetworkConnectivityLevel() switch
            {
                NetworkConnectivityLevel.InternetAccess => NetworkConnectivityKind.Internet,
                NetworkConnectivityLevel.ConstrainedInternetAccess => NetworkConnectivityKind.LimitedInternet,
                NetworkConnectivityLevel.LocalAccess => NetworkConnectivityKind.NoInternet,
                _ => NetworkConnectivityKind.Disconnected
            };

            int signalBars = 0;
            if (transport == NetworkTransportKind.Wifi)
            {
                try
                {
                    signalBars = Math.Clamp((int)(profile.GetSignalBars() ?? 0), 0, 5);
                }
                catch (Exception failure) when (IsNetworkFailure(failure))
                {
                    // Signal strength is optional detail; connectivity remains a truthful snapshot.
                    Debug.WriteLine($"Network signal read failed: {failure.GetType().Name}.");
                }
            }

            string? profileName = null;
            try
            {
                profileName = profile.ProfileName;
            }
            catch (Exception failure) when (IsNetworkFailure(failure))
            {
                Debug.WriteLine($"Network profile name read failed: {failure.GetType().Name}.");
            }

            return new NetworkSnapshot(true, transport, connectivity, signalBars, profileName);
        }

        private static NetworkTransportKind ReadTransport(ConnectionProfile profile)
        {
            if (profile.IsWlanConnectionProfile) return NetworkTransportKind.Wifi;
            if (profile.IsWwanConnectionProfile) return NetworkTransportKind.Cellular;
            try
            {
                uint iana = profile.NetworkAdapter?.IanaInterfaceType ?? 0;
                if (iana == WifiIanaType) return NetworkTransportKind.Wifi;
                if (iana == EthernetIanaType) return NetworkTransportKind.Ethernet;
            }
            catch (Exception failure) when (IsNetworkFailure(failure))
            {
                Debug.WriteLine($"Network adapter read failed: {failure.GetType().Name}.");
            }
            return NetworkTransportKind.Unknown;
        }

        private static async Task<bool> TryLaunchAsync(string uri, CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return await Launcher.LaunchUriAsync(new Uri(uri)).AsTask(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Network settings launch failed for {uri}: {failure.GetType().Name}.");
                return false;
            }
        }

        private static bool IsNetworkFailure(Exception failure) => failure is COMException
            or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException;

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged;
        }
    }
}
