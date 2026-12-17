using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    /// <summary>UI state for the inline US-017 battery status button and Windows power settings handoff.</summary>
    internal sealed class PowerStatusViewModel : INotifyPropertyChanged, IDisposable
    {
        // Verified against Microsoft Learn Segoe Fluent Icons table and installed SegoeIcons.ttf:
        // Battery0..Battery9 (E850..E859), Battery10 (E83F).
        private static readonly string[] DischargingGlyphs =
        {
            "\uE850", "\uE851", "\uE852", "\uE853", "\uE854",
            "\uE855", "\uE856", "\uE857", "\uE858", "\uE859", "\uE83F"
        };

        // BatteryCharging0..BatteryCharging8 (E85A..E862), BatteryCharging9 (E83E), BatteryCharging10 (EA93).
        private static readonly string[] ChargingGlyphs =
        {
            "\uE85A", "\uE85B", "\uE85C", "\uE85D", "\uE85E",
            "\uE85F", "\uE860", "\uE861", "\uE862", "\uE83E", "\uEA93"
        };

        // BatterySaver0..BatterySaver8 (E863..E86B), BatterySaver9 (EA94), BatterySaver10 (EA95).
        private static readonly string[] SaverGlyphs =
        {
            "\uE863", "\uE864", "\uE865", "\uE866", "\uE867",
            "\uE868", "\uE869", "\uE86A", "\uE86B", "\uEA94", "\uEA95"
        };

        private const string UnknownGlyph = "\uE996";

        private readonly PowerStatusService _service;
        private readonly Action<Action> _dispatcher;
        private readonly object _gate = new();
        private PowerStatusSnapshot _snapshot;
        private int _opening;
        private bool _disposed;

        public PowerStatusViewModel(PowerStatusService service, Action<Action> dispatcher)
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

        public bool HasBattery { get { lock (_gate) return ComputeHasBattery(_snapshot); } }
        public int ChargePercent { get { lock (_gate) return ComputeChargePercent(_snapshot); } }
        public string PercentText { get { lock (_gate) return ComputePercentText(_snapshot); } }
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
                Debug.WriteLine($"Power settings open failed: {failure.GetType().Name}.");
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
            PowerStatusSnapshot previous;
            PowerStatusSnapshot current;
            lock (_gate)
            {
                if (_disposed) return;
                previous = _snapshot;
                current = _service.Current;
                _snapshot = current;
            }
            if (ComputeHasBattery(previous) != ComputeHasBattery(current)) Notify(nameof(HasBattery));
            if (ComputeChargePercent(previous) != ComputeChargePercent(current)) Notify(nameof(ChargePercent));
            if (ComputePercentText(previous) != ComputePercentText(current)) Notify(nameof(PercentText));
            if (ComputeGlyph(previous) != ComputeGlyph(current)) Notify(nameof(Glyph));
            if (ComputeAccessibleName(previous) != ComputeAccessibleName(current)) Notify(nameof(AccessibleName));
            if (ComputeTooltip(previous) != ComputeTooltip(current)) Notify(nameof(TooltipText));
        }

        private void Notify(string propertyName)
        {
            if (!Volatile.Read(ref _disposed))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private static bool ComputeHasBattery(PowerStatusSnapshot snapshot) =>
            snapshot.IsAvailable && snapshot.HasBattery;

        private static int ComputeChargePercent(PowerStatusSnapshot snapshot) =>
            ComputeHasBattery(snapshot) ? Math.Clamp(snapshot.ChargePercent, 0, 100) : 0;

        private static string ComputePercentText(PowerStatusSnapshot snapshot)
        {
            if (!ComputeHasBattery(snapshot) || snapshot.ChargeState == PowerChargeState.Unknown)
                return string.Empty;
            return ComputeChargePercent(snapshot).ToString(CultureInfo.InvariantCulture) + "%";
        }

        private static string ComputeGlyph(PowerStatusSnapshot snapshot)
        {
            if (!ComputeHasBattery(snapshot) || snapshot.ChargeState == PowerChargeState.Unknown)
                return UnknownGlyph;

            int decile = ComputeChargePercent(snapshot) / 10;
            return snapshot.ChargeState switch
            {
                PowerChargeState.Charging => ChargingGlyphs[decile],
                PowerChargeState.Full => snapshot.IsPluggedIn ? ChargingGlyphs[10] : DischargingGlyphs[10],
                PowerChargeState.Idle => snapshot.IsPluggedIn ? ChargingGlyphs[decile] : DischargingGlyphs[decile],
                PowerChargeState.Discharging => snapshot.IsEnergySaverOn ? SaverGlyphs[decile] : DischargingGlyphs[decile],
                _ => UnknownGlyph
            };
        }

        private static string ComputeAccessibleName(PowerStatusSnapshot snapshot)
        {
            if (!snapshot.IsAvailable) return "Battery status unavailable";
            if (!snapshot.HasBattery) return "No battery present";
            if (snapshot.ChargeState == PowerChargeState.Unknown) return "Battery status unknown";

            string percent = ComputeChargePercent(snapshot).ToString(CultureInfo.InvariantCulture) + "%";
            return snapshot.ChargeState switch
            {
                PowerChargeState.Charging => "Battery " + percent + ", charging",
                PowerChargeState.Full => snapshot.IsPluggedIn
                    ? "Battery " + percent + ", fully charged, plugged in"
                    : "Battery " + percent + ", fully charged",
                PowerChargeState.Idle => snapshot.IsPluggedIn
                    ? "Battery " + percent + ", plugged in, not charging"
                    : "Battery " + percent,
                PowerChargeState.Discharging => snapshot.IsEnergySaverOn
                    ? "Battery " + percent + ", discharging, battery saver on"
                    : "Battery " + percent + ", discharging",
                _ => "Battery status unknown"
            };
        }

        private static string ComputeTooltip(PowerStatusSnapshot snapshot) =>
            ComputeAccessibleName(snapshot) + ". Open power and battery settings.";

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
