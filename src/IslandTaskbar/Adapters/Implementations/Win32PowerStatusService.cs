using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Microsoft.Windows.System.Power;
using Windows.System;
using Windows.Win32;
using Windows.Win32.System.Power;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>Event-driven, read-only Windows battery and power supply adapter (US-017).</summary>
    internal sealed class Win32PowerStatusService : IPowerStatusService
    {
        private const byte AcLineOffline = 0;
        private const byte AcLineOnline = 1;
        private const byte ChargingBatteryFlag = 8;
        private const byte NoSystemBatteryFlag = 128;
        private const byte UnknownByte = 255;

        private readonly object _gate = new();
        private PowerStatusSnapshot _current = PowerStatusSnapshot.Unavailable;
        private long _generation;
        private bool _powerManagerSubscribed;
        private bool _disposed;

        public Win32PowerStatusService()
        {
            SubscribePowerManager();
            Refresh();
        }

        public PowerStatusSnapshot Current
        {
            get
            {
                lock (_gate) return _current;
            }
        }

        public event EventHandler? Changed;

        public async Task<bool> OpenPowerSettingsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed) return false;
            }
            try
            {
                return await Launcher.LaunchUriAsync(new Uri("ms-settings:powersleep"))
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception failure) when (IsPowerFailure(failure))
            {
                Debug.WriteLine($"Power settings launch failed: {failure.GetType().Name}.");
                return false;
            }
        }

        private void OnPowerChanged(object? sender, object e) => Refresh();

        private void SubscribePowerManager()
        {
            try
            {
                PowerManager.RemainingChargePercentChanged += OnPowerChanged;
                PowerManager.BatteryStatusChanged += OnPowerChanged;
                PowerManager.PowerSupplyStatusChanged += OnPowerChanged;
                PowerManager.EnergySaverStatusChanged += OnPowerChanged;
                lock (_gate) _powerManagerSubscribed = true;
            }
            catch (Exception failure) when (IsPowerFailure(failure))
            {
                Debug.WriteLine($"PowerManager event subscription unavailable: {failure.GetType().Name}.");
                UnsubscribePowerManager();
            }
        }

        private void UnsubscribePowerManager()
        {
            try { PowerManager.RemainingChargePercentChanged -= OnPowerChanged; }
            catch (Exception failure) when (IsPowerFailure(failure)) { }
            try { PowerManager.BatteryStatusChanged -= OnPowerChanged; }
            catch (Exception failure) when (IsPowerFailure(failure)) { }
            try { PowerManager.PowerSupplyStatusChanged -= OnPowerChanged; }
            catch (Exception failure) when (IsPowerFailure(failure)) { }
            try { PowerManager.EnergySaverStatusChanged -= OnPowerChanged; }
            catch (Exception failure) when (IsPowerFailure(failure)) { }
        }

        private void Refresh()
        {
            long generation = Interlocked.Increment(ref _generation);
            PowerStatusSnapshot next;
            try
            {
                next = ReadCurrent();
            }
            catch (Exception failure) when (IsPowerFailure(failure))
            {
                Debug.WriteLine($"Power status refresh failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
                next = PowerStatusSnapshot.Unavailable;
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

        private static PowerStatusSnapshot ReadCurrent()
        {
            bool hasWin32 = PInvoke.GetSystemPowerStatus(out SYSTEM_POWER_STATUS win32);
            bool hasPowerManager = TryReadPowerManager(
                out BatteryStatus batteryStatus,
                out int pmPercent,
                out PowerSupplyStatus supplyStatus,
                out EnergySaverStatus energySaverStatus);

            if (!hasWin32 && !hasPowerManager)
                return PowerStatusSnapshot.Unavailable;

            bool noBattery = (hasWin32 && win32.BatteryFlag != UnknownByte && (win32.BatteryFlag & NoSystemBatteryFlag) != 0)
                || (hasPowerManager && batteryStatus == BatteryStatus.NotPresent
                    && (!hasWin32 || win32.BatteryLifePercent == UnknownByte))
                || (!hasWin32 && hasPowerManager && batteryStatus == BatteryStatus.NotPresent);

            bool isPluggedIn = hasWin32 && win32.ACLineStatus != UnknownByte
                ? win32.ACLineStatus == AcLineOnline
                : hasPowerManager && supplyStatus is PowerSupplyStatus.Adequate or PowerSupplyStatus.Inadequate;

            bool isEnergySaverOn = (hasPowerManager && energySaverStatus == EnergySaverStatus.On)
                || (hasWin32 && win32.SystemStatusFlag == 1);

            if (noBattery)
                return new PowerStatusSnapshot(true, false, 0, PowerChargeState.Unknown, isPluggedIn, isEnergySaverOn);

            bool hasWin32Percent = hasWin32 && win32.BatteryLifePercent <= 100;
            bool hasPmPercent = hasPowerManager && pmPercent is >= 0 and <= 100;
            if (!hasWin32Percent && !hasPmPercent)
                return new PowerStatusSnapshot(true, true, 0, PowerChargeState.Unknown, isPluggedIn, isEnergySaverOn);

            int percent = hasWin32Percent ? win32.BatteryLifePercent : pmPercent;
            bool win32Charging = hasWin32 && win32.BatteryFlag != UnknownByte && (win32.BatteryFlag & ChargingBatteryFlag) != 0;
            bool pmCharging = hasPowerManager && batteryStatus == BatteryStatus.Charging;
            bool pmIdle = hasPowerManager && batteryStatus == BatteryStatus.Idle;
            bool pmDischarging = hasPowerManager && batteryStatus == BatteryStatus.Discharging;

            PowerChargeState chargeState;
            if (isPluggedIn && percent >= 100 && !win32Charging && !pmCharging)
                chargeState = PowerChargeState.Full;
            else if (pmCharging || win32Charging)
                chargeState = PowerChargeState.Charging;
            else if (isPluggedIn && percent >= 100)
                chargeState = PowerChargeState.Full;
            else if (pmIdle && isPluggedIn)
                chargeState = PowerChargeState.Idle;
            else if (pmDischarging || (hasWin32 && win32.ACLineStatus == AcLineOffline))
                chargeState = PowerChargeState.Discharging;
            else if (isPluggedIn)
                chargeState = PowerChargeState.Idle;
            else
                chargeState = PowerChargeState.Unknown;

            return new PowerStatusSnapshot(true, true, percent, chargeState, isPluggedIn, isEnergySaverOn);
        }

        private static bool TryReadPowerManager(
            out BatteryStatus batteryStatus,
            out int remainingChargePercent,
            out PowerSupplyStatus powerSupplyStatus,
            out EnergySaverStatus energySaverStatus)
        {
            try
            {
                batteryStatus = PowerManager.BatteryStatus;
                remainingChargePercent = PowerManager.RemainingChargePercent;
                powerSupplyStatus = PowerManager.PowerSupplyStatus;
                energySaverStatus = PowerManager.EnergySaverStatus;
                return true;
            }
            catch (Exception failure) when (IsPowerFailure(failure))
            {
                Debug.WriteLine($"PowerManager read fallback to Win32: {failure.GetType().Name}.");
                batteryStatus = BatteryStatus.NotPresent;
                remainingChargePercent = -1;
                powerSupplyStatus = PowerSupplyStatus.NotPresent;
                energySaverStatus = EnergySaverStatus.Uninitialized;
                return false;
            }
        }

        private static bool IsPowerFailure(Exception failure) => failure is COMException
            or UnauthorizedAccessException or InvalidOperationException or NotSupportedException
            or ArgumentException or TypeInitializationException or DllNotFoundException;

        public void Dispose()
        {
            bool unsubscribe;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                unsubscribe = _powerManagerSubscribed;
                _powerManagerSubscribed = false;
                Changed = null;
            }
            if (unsubscribe) UnsubscribePowerManager();
        }
    }
}
