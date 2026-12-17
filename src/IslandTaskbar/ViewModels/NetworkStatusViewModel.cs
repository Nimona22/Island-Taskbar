using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    /// <summary>UI state for the inline US-016 network status button and Windows settings handoff.</summary>
    internal sealed class NetworkStatusViewModel : INotifyPropertyChanged, IDisposable
    {
        private const string WifiFullGlyph = "\uE701";
        private const string WifiThreeBarsGlyph = "\uE874";
        private const string WifiTwoBarsGlyph = "\uE873";
        private const string WifiOneBarGlyph = "\uE872";
        private const string CellularFiveBarsGlyph = "\uE870";
        private const string CellularFourBarsGlyph = "\uE86F";
        private const string CellularThreeBarsGlyph = "\uE86E";
        private const string CellularTwoBarsGlyph = "\uE86D";
        private const string CellularOneBarGlyph = "\uE86C";
        private const string CellularNoSignalGlyph = "\uE871";
        private const string EthernetGlyph = "\uE839";
        private const string LimitedGlyph = "\uE7BA";
        private const string OfflineGlyph = "\uF384";
        private const string NetworkGlyph = "\uE774";

        private readonly NetworkStatusService _service;
        private readonly Action<Action> _dispatcher;
        private readonly object _gate = new();
        private NetworkSnapshot _snapshot;
        private int _opening;
        private bool _disposed;

        public NetworkStatusViewModel(NetworkStatusService service, Action<Action> dispatcher)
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

        public string Glyph { get { lock (_gate) return ComputeGlyph(_snapshot); } }
        public string AccessibleName { get { lock (_gate) return ComputeAccessibleName(_snapshot); } }
        public string TooltipText { get { lock (_gate) return ComputeTooltip(_snapshot); } }
        public bool IsBusy => Volatile.Read(ref _opening) != 0;
        public bool CanOpenSettings => !Volatile.Read(ref _disposed) && !IsBusy;

        public event PropertyChangedEventHandler? PropertyChanged;

        public async Task<bool> OpenSettingsAsync(CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _disposed)) return false;
            if (Interlocked.CompareExchange(ref _opening, 1, 0) != 0) return false;
            Notify(nameof(IsBusy));
            Notify(nameof(CanOpenSettings));
            try
            {
                bool opened = await _service.OpenSettingsAsync(cancellationToken);
                return opened && !Volatile.Read(ref _disposed);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Network settings open failed: {failure.GetType().Name}.");
                return false;
            }
            finally
            {
                Interlocked.Exchange(ref _opening, 0);
                if (!Volatile.Read(ref _disposed))
                {
                    Notify(nameof(IsBusy));
                    Notify(nameof(CanOpenSettings));
                }
            }
        }

        private void OnChanged(object? sender, EventArgs e)
        {
            if (!Volatile.Read(ref _disposed)) _dispatcher(ApplyCurrent);
        }

        private void ApplyCurrent()
        {
            NetworkSnapshot previous;
            NetworkSnapshot current;
            lock (_gate)
            {
                if (_disposed) return;
                previous = _snapshot;
                current = _service.Current;
                _snapshot = current;
            }
            if (ComputeGlyph(previous) != ComputeGlyph(current)) Notify(nameof(Glyph));
            if (ComputeAccessibleName(previous) != ComputeAccessibleName(current)) Notify(nameof(AccessibleName));
            if (ComputeTooltip(previous) != ComputeTooltip(current)) Notify(nameof(TooltipText));
        }

        private void Notify(string propertyName)
        {
            if (!Volatile.Read(ref _disposed))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private static string ComputeGlyph(NetworkSnapshot snapshot)
        {
            if (!snapshot.IsAvailable || snapshot.Connectivity == NetworkConnectivityKind.Disconnected)
                return OfflineGlyph;
            if (snapshot.Connectivity is NetworkConnectivityKind.LimitedInternet or NetworkConnectivityKind.NoInternet)
                return LimitedGlyph;
            return snapshot.Transport switch
            {
                NetworkTransportKind.Wifi => snapshot.SignalBars switch
                {
                    >= 4 => WifiFullGlyph,
                    3 => WifiThreeBarsGlyph,
                    2 => WifiTwoBarsGlyph,
                    1 => WifiOneBarGlyph,
                    _ => OfflineGlyph
                },
                NetworkTransportKind.Ethernet => EthernetGlyph,
                NetworkTransportKind.Cellular => snapshot.SignalBars switch
                {
                    >= 5 => CellularFiveBarsGlyph,
                    4 => CellularFourBarsGlyph,
                    3 => CellularThreeBarsGlyph,
                    2 => CellularTwoBarsGlyph,
                    1 => CellularOneBarGlyph,
                    0 => CellularNoSignalGlyph,
                    _ => CellularFiveBarsGlyph
                },
                _ => NetworkGlyph
            };
        }

        private static string ComputeAccessibleName(NetworkSnapshot snapshot)
        {
            if (!snapshot.IsAvailable) return "Network status unavailable";
            if (snapshot.Connectivity == NetworkConnectivityKind.Disconnected) return "Not connected";
            string transport = snapshot.Transport switch
            {
                NetworkTransportKind.Wifi => "Wi-Fi",
                NetworkTransportKind.Ethernet => "Ethernet",
                NetworkTransportKind.Cellular => "Cellular",
                _ => "Network"
            };
            string state = snapshot.Connectivity switch
            {
                NetworkConnectivityKind.Internet => "connected",
                NetworkConnectivityKind.LimitedInternet => "limited internet access",
                NetworkConnectivityKind.NoInternet => "connected without internet",
                _ => "not connected"
            };
            string target = snapshot.ProfileName is null ? "" : " to " + snapshot.ProfileName;
            string signal = snapshot.Transport == NetworkTransportKind.Wifi
                ? ", signal " + snapshot.SignalBars.ToString(System.Globalization.CultureInfo.InvariantCulture) + " of 5"
                : "";
            return transport + " " + state + target + signal;
        }

        private static string ComputeTooltip(NetworkSnapshot snapshot) =>
            ComputeAccessibleName(snapshot) + ". Open network settings.";

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                PropertyChanged = null;
            }
            _service.Changed -= OnChanged;
            _service.Dispose();
        }
    }
}
