using System;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    /// <summary>
    /// WinUI-free presentation state for the temporary top-edge status surface (US-026).
    /// Seeds baselines from the first meaningful snapshot so startup never causes a false popup,
    /// then emits notices only for genuine post-baseline transitions.
    /// </summary>
    internal sealed class StatusHudViewModel : INotifyPropertyChanged, IDisposable
    {
        internal static readonly TimeSpan NoticeDuration = TimeSpan.FromMilliseconds(1800);

        private const string VolumeMutedGlyph = "\uE74F";
        private const string VolumeZeroGlyph = "\uE992";
        private const string VolumeLowGlyph = "\uE993";
        private const string VolumeMediumGlyph = "\uE994";
        private const string VolumeHighGlyph = "\uE995";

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
        private const string BatteryChargingGlyph = "\uE83E";
        private const string BatteryGlyph = "\uE83F";
        private const string BatteryFullGlyph = "\uEA93";
        private const string BatterySaverGlyph = "\uEA94";
        private const string BrightnessGlyph = "\uE706";

        private readonly object _gate = new();
        private readonly StatusHudService _hud;
        private readonly AudioService _audio;
        private readonly PowerStatusService _power;
        private readonly NetworkStatusService _network;
        private readonly ControlCenterService? _controlCenter;
        private readonly Action<Action> _dispatcher;
        private AudioSnapshot? _audioBaseline;
        private PowerStatusSnapshot? _powerBaseline;
        private NetworkSnapshot? _networkBaseline;
        private int? _brightnessBaseline;
        private bool _disposed;
        private bool _hasNotice;
        private double? _levelFraction;
        private bool _isMutedOrAlert;
        private string _glyph = string.Empty;
        private string _title = string.Empty;
        private string _detail = string.Empty;
        private string _accessibleText = string.Empty;

        public StatusHudViewModel(StatusHudService hud, AudioService audio, PowerStatusService power,
            NetworkStatusService network, Action<Action> dispatcher, ControlCenterService? controlCenter = null)
        {
            _hud = hud ?? throw new ArgumentNullException(nameof(hud));
            _audio = audio ?? throw new ArgumentNullException(nameof(audio));
            _power = power ?? throw new ArgumentNullException(nameof(power));
            _network = network ?? throw new ArgumentNullException(nameof(network));
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _controlCenter = controlCenter;

            SeedIfPresent(_audio.Current, _power.Current, _network.Current, _controlCenter?.Current);
            _hud.Changed += OnHudChanged;
            _audio.Changed += OnAudioChanged;
            _power.Changed += OnPowerChanged;
            _network.Changed += OnNetworkChanged;
            if (_controlCenter is not null) _controlCenter.Changed += OnControlCenterChanged;
            SeedIfPresent(_audio.Current, _power.Current, _network.Current, _controlCenter?.Current);
            SyncFromHud();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool HasNotice { get { lock (_gate) return _hasNotice; } }
        public bool HasLevelBar { get { lock (_gate) return _levelFraction.HasValue; } }
        public double LevelPercent { get { lock (_gate) return _levelFraction.GetValueOrDefault() * 100; } }
        public bool IsMutedOrAlert { get { lock (_gate) return _isMutedOrAlert; } }
        public string Glyph { get { lock (_gate) return _glyph; } }
        public string Title { get { lock (_gate) return _title; } }
        public string Detail { get { lock (_gate) return _detail; } }
        public string AccessibleText { get { lock (_gate) return _accessibleText; } }

        internal void SetEnabled(bool enabled)
        {
            if (!Volatile.Read(ref _disposed)) _hud.SetEnabled(enabled);
        }

        internal void SetHovered(bool hovered)
        {
            if (!Volatile.Read(ref _disposed)) _hud.SetHovered(hovered);
        }

        internal void Dismiss()
        {
            if (!Volatile.Read(ref _disposed)) _hud.Dismiss();
        }

        private void SeedIfPresent(AudioSnapshot audio, PowerStatusSnapshot power, NetworkSnapshot network,
            ControlCenterSnapshot? controlCenter)
        {
            lock (_gate)
            {
                if (_disposed) return;
                if (_audioBaseline is null && audio.IsAvailable) _audioBaseline = audio;
                if (_powerBaseline is null && power.IsAvailable) _powerBaseline = power;
                if (_networkBaseline is null && network.IsAvailable) _networkBaseline = network;
                if (_brightnessBaseline is null && controlCenter?.Brightness is { IsSupported: true } brightness)
                    _brightnessBaseline = Math.Clamp(brightness.Percent, 0, 100);
            }
        }

        private void OnHudChanged(object? sender, EventArgs e)
        {
            if (!Volatile.Read(ref _disposed)) _dispatcher(SyncFromHud);
        }

        private void SyncFromHud()
        {
            TemporaryStatusNotice? notice;
            bool hasLevelChanged, levelChanged, alertChanged;
            bool hasNoticeChanged, glyphChanged, titleChanged, detailChanged, accessibleChanged;
            lock (_gate)
            {
                if (_disposed) return;
                notice = _hud.Current;
                bool hasNotice = notice is not null;
                string glyph = notice?.Glyph ?? string.Empty;
                string title = notice?.Title ?? string.Empty;
                string detail = notice?.Detail ?? string.Empty;
                string accessible = notice?.AccessibleText ?? string.Empty;
                hasNoticeChanged = hasNotice != _hasNotice;
                double? level = notice?.LevelFraction;
                bool alert = notice?.IsMutedOrAlert ?? false;
                hasLevelChanged = level.HasValue != _levelFraction.HasValue;
                levelChanged = level.GetValueOrDefault() != _levelFraction.GetValueOrDefault();
                alertChanged = alert != _isMutedOrAlert;
                _levelFraction = level;
                _isMutedOrAlert = alert;
                glyphChanged = !string.Equals(glyph, _glyph, StringComparison.Ordinal);
                titleChanged = !string.Equals(title, _title, StringComparison.Ordinal);
                detailChanged = !string.Equals(detail, _detail, StringComparison.Ordinal);
                accessibleChanged = !string.Equals(accessible, _accessibleText, StringComparison.Ordinal);
                _hasNotice = hasNotice;
                _glyph = glyph;
                _title = title;
                _detail = detail;
                _accessibleText = accessible;
            }
            if (hasLevelChanged) Notify(nameof(HasLevelBar));
            if (levelChanged) Notify(nameof(LevelPercent));
            if (alertChanged) Notify(nameof(IsMutedOrAlert));
            if (hasNoticeChanged) Notify(nameof(HasNotice));
            if (glyphChanged) Notify(nameof(Glyph));
            if (titleChanged) Notify(nameof(Title));
            if (detailChanged) Notify(nameof(Detail));
            if (accessibleChanged) Notify(nameof(AccessibleText));
        }

        private void OnAudioChanged(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref _disposed)) return;
            AudioSnapshot snapshot = _audio.Current;
            _dispatcher(() => ApplyAudioSnapshot(snapshot));
        }

        private void OnPowerChanged(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref _disposed)) return;
            PowerStatusSnapshot snapshot = _power.Current;
            _dispatcher(() => ApplyPowerSnapshot(snapshot));
        }

        private void OnNetworkChanged(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref _disposed)) return;
            NetworkSnapshot snapshot = _network.Current;
            _dispatcher(() => ApplyNetworkSnapshot(snapshot));
        }

        private void OnControlCenterChanged(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref _disposed) || _controlCenter is null) return;
            BrightnessState brightness = _controlCenter.Current.Brightness;
            _dispatcher(() => ApplyBrightnessSnapshot(brightness));
        }

        private void ApplyBrightnessSnapshot(BrightnessState brightness)
        {
            TemporaryStatusNotice? notice = null;
            lock (_gate)
            {
                if (_disposed) return;
                if (!brightness.IsSupported)
                {
                    _brightnessBaseline = null;
                    return;
                }
                int level = Math.Clamp(brightness.Percent, 0, 100);
                if (_brightnessBaseline is not int previous)
                {
                    _brightnessBaseline = level;
                    return;
                }
                if (previous == level) return;
                _brightnessBaseline = level;
                string percentText = level.ToString(CultureInfo.InvariantCulture) + "%";
                notice = new(TemporaryStatusKind.Display, BrightnessGlyph, "Brightness", percentText,
                    "Brightness " + percentText, NoticeDuration, level / 100.0);
            }
            if (notice is not null) _hud.Show(notice);
        }

        private void ApplyAudioSnapshot(AudioSnapshot snapshot)
        {
            TemporaryStatusNotice? notice = null;
            lock (_gate)
            {
                if (_disposed) return;
                if (!snapshot.IsAvailable)
                {
                    // Re-arm the baseline so a device reconnect is silent rather than a false popup.
                    _audioBaseline = null;
                    return;
                }
                if (_audioBaseline is not { } previous)
                {
                    _audioBaseline = snapshot;
                    return;
                }
                if (previous == snapshot) return;
                _audioBaseline = snapshot;
                if (ComputeAudioPercent(previous) == ComputeAudioPercent(snapshot)
                    && previous.IsMuted == snapshot.IsMuted) return;
                notice = CreateAudioNotice(snapshot);
            }
            if (notice is not null) _hud.Show(notice);
        }

        private void ApplyPowerSnapshot(PowerStatusSnapshot snapshot)
        {
            TemporaryStatusNotice? notice = null;
            lock (_gate)
            {
                if (_disposed) return;
                if (!snapshot.IsAvailable)
                {
                    _powerBaseline = null;
                    return;
                }
                if (_powerBaseline is not { } previous)
                {
                    _powerBaseline = snapshot;
                    return;
                }
                if (previous == snapshot) return;
                _powerBaseline = snapshot;
                if (!snapshot.HasBattery) return;
                notice = CreatePowerNotice(previous, snapshot);
            }
            if (notice is not null) _hud.Show(notice);
        }

        private void ApplyNetworkSnapshot(NetworkSnapshot snapshot)
        {
            TemporaryStatusNotice? notice = null;
            lock (_gate)
            {
                if (_disposed) return;
                if (!snapshot.IsAvailable)
                {
                    _networkBaseline = null;
                    return;
                }
                if (_networkBaseline is not { } previous)
                {
                    _networkBaseline = snapshot;
                    return;
                }
                if (previous == snapshot) return;
                _networkBaseline = snapshot;
                if (!IsSignificantNetworkChange(previous, snapshot)) return;
                notice = CreateNetworkNotice(snapshot);
            }
            if (notice is not null) _hud.Show(notice);
        }

        private static bool IsSignificantNetworkChange(NetworkSnapshot previous, NetworkSnapshot current)
        {
            if (previous.Connectivity != current.Connectivity) return true;
            if (previous.Transport != current.Transport) return true;
            return !string.Equals(previous.ProfileName, current.ProfileName, StringComparison.Ordinal);
        }

        private static int ComputeAudioPercent(AudioSnapshot snapshot)
        {
            if (!snapshot.IsAvailable) return 0;
            return Math.Clamp((int)Math.Round(snapshot.VolumeScalar * 100.0, MidpointRounding.AwayFromZero), 0, 100);
        }

        private static TemporaryStatusNotice CreateAudioNotice(AudioSnapshot snapshot)
        {
            int percent = ComputeAudioPercent(snapshot);
            string glyph = snapshot.IsMuted
                ? VolumeMutedGlyph
                : percent <= 0 ? VolumeZeroGlyph
                : percent <= 33 ? VolumeLowGlyph
                : percent <= 66 ? VolumeMediumGlyph
                : VolumeHighGlyph;
            string percentText = percent.ToString(CultureInfo.InvariantCulture) + "%";
            return new(TemporaryStatusKind.Audio, glyph, "Volume", snapshot.IsMuted ? "Muted" : percentText,
                (snapshot.IsMuted ? "Volume muted, " : "Volume ") + percentText, NoticeDuration,
                Math.Clamp(snapshot.VolumeScalar, 0.0, 1.0), snapshot.IsMuted);
        }

        private static TemporaryStatusNotice? CreatePowerNotice(PowerStatusSnapshot previous, PowerStatusSnapshot current)
        {
            int percent = Math.Clamp(current.ChargePercent, 0, 100);
            string percentText = percent.ToString(CultureInfo.InvariantCulture) + "%";
            if (PowerClass(previous) != PowerClass(current) || previous.IsPluggedIn != current.IsPluggedIn)
            {
                string title;
                if (current.ChargeState == PowerChargeState.Full && previous.ChargeState != PowerChargeState.Full)
                    title = "Battery full";
                else if (current.IsPluggedIn || current.ChargeState == PowerChargeState.Charging)
                    title = "Power connected";
                else
                    title = "On battery";
                string glyph = current.ChargeState switch
                {
                    PowerChargeState.Charging => BatteryChargingGlyph,
                    PowerChargeState.Full => BatteryFullGlyph,
                    _ when current.IsPluggedIn => BatteryChargingGlyph,
                    _ when current.IsEnergySaverOn => BatterySaverGlyph,
                    _ => BatteryGlyph
                };
                return new(TemporaryStatusKind.Power, glyph, title, percentText,
                    title + ", battery " + percentText, NoticeDuration, percent / 100.0);
            }
            if (previous.IsEnergySaverOn != current.IsEnergySaverOn)
            {
                string detail = current.IsEnergySaverOn ? "On" : "Off";
                return new(TemporaryStatusKind.Power,
                    current.IsEnergySaverOn ? BatterySaverGlyph : BatteryGlyph,
                    "Battery saver", detail,
                    "Battery saver " + detail.ToLowerInvariant(), NoticeDuration, percent / 100.0);
            }
            return null;
        }

        private static int PowerClass(PowerStatusSnapshot snapshot) => snapshot.ChargeState switch
        {
            PowerChargeState.Charging => 1,
            PowerChargeState.Discharging => 2,
            PowerChargeState.Full => snapshot.IsPluggedIn ? 3 : 4,
            PowerChargeState.Idle => snapshot.IsPluggedIn ? 5 : 6,
            _ => 0
        };

        private static TemporaryStatusNotice CreateNetworkNotice(NetworkSnapshot snapshot)
        {
            if (snapshot.Connectivity == NetworkConnectivityKind.Disconnected)
                return new(TemporaryStatusKind.Network, OfflineGlyph, "Network", "Disconnected",
                    "Network disconnected", NoticeDuration, IsMutedOrAlert: true);
            if (snapshot.Connectivity == NetworkConnectivityKind.NoInternet)
                return new(TemporaryStatusKind.Network, LimitedGlyph, "Network", "No internet",
                    "Network connected without internet", NoticeDuration, IsMutedOrAlert: true);
            if (snapshot.Connectivity == NetworkConnectivityKind.LimitedInternet)
                return new(TemporaryStatusKind.Network, LimitedGlyph, "Network", "Limited internet",
                    "Network has limited internet access", NoticeDuration, IsMutedOrAlert: true);
            string transport = snapshot.Transport switch
            {
                NetworkTransportKind.Wifi => "Wi-Fi",
                NetworkTransportKind.Ethernet => "Ethernet",
                NetworkTransportKind.Cellular => "Cellular",
                _ => "Network"
            };
            string detail = snapshot.ProfileName ?? "Connected";
            string accessible = transport + " connected" +
                (snapshot.ProfileName is null ? string.Empty : " to " + snapshot.ProfileName);
            return new(TemporaryStatusKind.Network, ComputeNetworkGlyph(snapshot), transport, detail,
                accessible, NoticeDuration);
        }

        private static string ComputeNetworkGlyph(NetworkSnapshot snapshot)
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

        private void Notify(string propertyName)
        {
            if (!Volatile.Read(ref _disposed))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                PropertyChanged = null;
            }
            _hud.Changed -= OnHudChanged;
            _audio.Changed -= OnAudioChanged;
            _power.Changed -= OnPowerChanged;
            _network.Changed -= OnNetworkChanged;
            if (_controlCenter is not null) _controlCenter.Changed -= OnControlCenterChanged;
            _hud.Dispose();
        }
    }
}
