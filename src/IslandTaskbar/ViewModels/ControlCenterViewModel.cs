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
    /// <summary>Presentation-agnostic ViewModel for Control Center Mode (US-024).</summary>
    internal sealed class ControlCenterViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly ControlCenterService _service;
        private readonly Action<Action> _dispatcher;
        private readonly object _gate = new();
        private ControlCenterSnapshot _snapshot;
        private string _statusText = string.Empty;
        private int _inFlight;
        private bool _isUpdatingFromService;
        private int? _pendingBrightness;
        private bool _disposed;

        public ControlCenterViewModel(ControlCenterService service, Action<Action> dispatcher)
        {
            ArgumentNullException.ThrowIfNull(service);
            ArgumentNullException.ThrowIfNull(dispatcher);
            _service = service;
            _dispatcher = dispatcher;
            _snapshot = service.Current;
            _service.Changed += OnServiceChanged;
            lock (_gate) _snapshot = service.Current;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool IsProbed { get { lock (_gate) return _snapshot.IsProbed; } }
        public bool IsBusy => Volatile.Read(ref _inFlight) != 0;
        public bool CanInteract => !Volatile.Read(ref _disposed) && !IsBusy;

        public bool HasWifiRadio { get { lock (_gate) return _snapshot.Wifi.IsSupported; } }
        public bool CanToggleWifi { get { lock (_gate) return _snapshot.Wifi.IsSupported && _snapshot.Wifi.CanToggle; } }
        public bool IsWifiOn { get { lock (_gate) return _snapshot.Wifi.IsSupported && _snapshot.Wifi.IsOn; } }
        public string WifiStatusText { get { lock (_gate) return _snapshot.IsProbed ? _snapshot.Wifi.Detail : "Checking…"; } }
        public string WifiActionLabel
        {
            get
            {
                lock (_gate)
                {
                    if (!_snapshot.IsProbed) return "Checking…";
                    if (_snapshot.Wifi.IsSupported && _snapshot.Wifi.CanToggle)
                        return _snapshot.Wifi.IsOn ? "Turn off" : "Turn on";
                    return "Settings";
                }
            }
        }
        public string WifiAccessibleName
        {
            get
            {
                lock (_gate)
                {
                    if (!_snapshot.IsProbed) return "Wi-Fi status checking";
                    if (!_snapshot.Wifi.IsSupported) return "Wi-Fi hardware unavailable. Open Wi-Fi settings.";
                    if (!_snapshot.Wifi.CanToggle) return $"Wi-Fi {_snapshot.Wifi.Detail}. Open Wi-Fi settings.";
                    return _snapshot.Wifi.IsOn ? "Wi-Fi radio on. Select to turn off." : "Wi-Fi radio off. Select to turn on.";
                }
            }
        }

        public bool HasBluetoothRadio { get { lock (_gate) return _snapshot.Bluetooth.IsSupported; } }
        public bool CanToggleBluetooth { get { lock (_gate) return _snapshot.Bluetooth.IsSupported && _snapshot.Bluetooth.CanToggle; } }
        public bool IsBluetoothOn { get { lock (_gate) return _snapshot.Bluetooth.IsSupported && _snapshot.Bluetooth.IsOn; } }
        public string BluetoothStatusText { get { lock (_gate) return _snapshot.IsProbed ? _snapshot.Bluetooth.Detail : "Checking…"; } }
        public string BluetoothActionLabel
        {
            get
            {
                lock (_gate)
                {
                    if (!_snapshot.IsProbed) return "Checking…";
                    if (_snapshot.Bluetooth.IsSupported && _snapshot.Bluetooth.CanToggle)
                        return _snapshot.Bluetooth.IsOn ? "Turn off" : "Turn on";
                    return "Settings";
                }
            }
        }
        public string BluetoothAccessibleName
        {
            get
            {
                lock (_gate)
                {
                    if (!_snapshot.IsProbed) return "Bluetooth status checking";
                    if (!_snapshot.Bluetooth.IsSupported) return "Bluetooth hardware unavailable. Open Bluetooth settings.";
                    if (!_snapshot.Bluetooth.CanToggle) return $"Bluetooth {_snapshot.Bluetooth.Detail}. Open Bluetooth settings.";
                    return _snapshot.Bluetooth.IsOn ? "Bluetooth radio on. Select to turn off." : "Bluetooth radio off. Select to turn on.";
                }
            }
        }

        public bool HasBrightness { get { lock (_gate) return _snapshot.Brightness.IsSupported; } }
        public double BrightnessPercent { get { lock (_gate) return _snapshot.Brightness.IsSupported ? _snapshot.Brightness.Percent : 0; } }
        public string BrightnessText
        {
            get
            {
                lock (_gate)
                {
                    return _snapshot.Brightness.IsSupported
                        ? _snapshot.Brightness.Percent.ToString(CultureInfo.InvariantCulture) + "%"
                        : string.Empty;
                }
            }
        }
        public string BrightnessAccessibleName
        {
            get
            {
                lock (_gate)
                {
                    return _snapshot.Brightness.IsSupported
                        ? "Display brightness " + _snapshot.Brightness.Percent.ToString(CultureInfo.InvariantCulture) + "%"
                        : "Display brightness unavailable";
                }
            }
        }

        public bool IsEnergySaverOn { get { lock (_gate) return _snapshot.IsEnergySaverOn; } }
        public string EnergySaverStatusText { get { lock (_gate) return _snapshot.IsEnergySaverOn ? "On" : "Off"; } }
        public string EnergySaverAccessibleName
        {
            get
            {
                lock (_gate)
                {
                    return _snapshot.IsEnergySaverOn
                        ? "Energy saver on. Open battery saver settings."
                        : "Energy saver off. Open battery saver settings.";
                }
            }
        }

        public string StatusText { get { lock (_gate) return _statusText; } }
        public bool HasStatus { get { lock (_gate) return !string.IsNullOrEmpty(_statusText); } }

        public async Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _disposed)) return;
            try
            {
                await _service.RefreshAsync(cancellationToken);
                ApplyCurrent();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException)
            {
                Debug.WriteLine($"Control Center refresh failed: {failure.GetType().Name}.");
            }
        }

        public async Task<bool> ToggleWifiOrOpenSettingsAsync(CancellationToken cancellationToken = default)
        {
            RadioControlState wifi;
            bool probed;
            lock (_gate)
            {
                if (_disposed) return false;
                probed = _snapshot.IsProbed;
                wifi = _snapshot.Wifi;
            }

            if (probed && wifi.IsSupported && wifi.CanToggle)
                return await SetWifiAsync(!wifi.IsOn, cancellationToken);

            return await OpenSettingsAsync(ControlCenterTarget.WifiSettings, cancellationToken);
        }

        public async Task<bool> ToggleBluetoothOrOpenSettingsAsync(CancellationToken cancellationToken = default)
        {
            RadioControlState bluetooth;
            bool probed;
            lock (_gate)
            {
                if (_disposed) return false;
                probed = _snapshot.IsProbed;
                bluetooth = _snapshot.Bluetooth;
            }

            if (probed && bluetooth.IsSupported && bluetooth.CanToggle)
                return await SetBluetoothAsync(!bluetooth.IsOn, cancellationToken);

            return await OpenSettingsAsync(ControlCenterTarget.BluetoothSettings, cancellationToken);
        }

        public Task<bool> SetWifiAsync(bool enabled, CancellationToken cancellationToken = default) =>
            SetRadioAsync(isWifi: true, enabled, cancellationToken);

        public Task<bool> SetBluetoothAsync(bool enabled, CancellationToken cancellationToken = default) =>
            SetRadioAsync(isWifi: false, enabled, cancellationToken);

        public void SetBrightness(double percent)
        {
            if (double.IsNaN(percent)) return;
            int target = (int)Math.Round(Math.Clamp(percent, 0.0, 100.0));
            lock (_gate)
            {
                if (_disposed || _isUpdatingFromService || !_snapshot.Brightness.IsSupported) return;
                if (target == _snapshot.Brightness.Percent) return;
                if (Volatile.Read(ref _inFlight) != 0)
                {
                    _pendingBrightness = target;
                    return;
                }
            }

            _ = SetBrightnessAsync(target);
        }

        public async Task<bool> SetBrightnessAsync(int percent, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _disposed)) return false;
            lock (_gate)
            {
                if (!_snapshot.Brightness.IsSupported)
                {
                    SetStatusLocked("Direct monitor brightness control is unavailable for this display.");
                    NotifyStatusChanged();
                    return false;
                }
            }

            if (!TryBeginOperation()) return false;
            int nextTarget = Math.Clamp(percent, 0, 100);
            try
            {
                BrightnessState result;
                while (true)
                {
                    result = await _service.SetBrightnessAsync(nextTarget, cancellationToken);
                    ApplyCurrent();
                    lock (_gate)
                    {
                        if (_disposed || _pendingBrightness is not int queued || queued == nextTarget)
                        {
                            _pendingBrightness = null;
                            break;
                        }
                        nextTarget = queued;
                        _pendingBrightness = null;
                    }
                }

                bool ok = result.IsSupported;
                UpdateStatus(ok ? string.Empty : "Direct monitor brightness control is unavailable for this display.");
                return ok && !Volatile.Read(ref _disposed);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException or InvalidOperationException)
            {
                Debug.WriteLine($"Control Center brightness update failed: {failure.GetType().Name}.");
                UpdateStatus("Couldn't change monitor brightness. Use Display settings.");
                return false;
            }
            finally
            {
                EndOperation();
            }
        }

        public async Task<bool> OpenSettingsAsync(ControlCenterTarget target, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _disposed)) return false;
            if (!TryBeginOperation()) return false;
            try
            {
                bool opened = await _service.OpenSettingsAsync(target, cancellationToken);
                UpdateStatus(opened ? string.Empty : "Windows couldn't open that Settings page.");
                return opened && !Volatile.Read(ref _disposed);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Control Center settings open failed: {failure.GetType().Name}.");
                UpdateStatus("Windows couldn't open that Settings page.");
                return false;
            }
            finally
            {
                EndOperation();
            }
        }

        public Task<bool> OpenQuickSettingsAsync(CancellationToken cancellationToken = default) =>
            OpenShellShortcutAsync(
                _service.OpenQuickSettingsAsync,
                "Quick Settings",
                "Windows+A",
                cancellationToken);

        public Task<bool> OpenCastAsync(CancellationToken cancellationToken = default) =>
            OpenShellShortcutAsync(
                _service.OpenCastAsync,
                "Cast",
                "Windows+K",
                cancellationToken);

        public Task<bool> OpenProjectAsync(CancellationToken cancellationToken = default) =>
            OpenShellShortcutAsync(
                _service.OpenProjectAsync,
                "Project",
                "Windows+P",
                cancellationToken);

        private async Task<bool> OpenShellShortcutAsync(
            Func<CancellationToken, Task<ShellExperienceResult>> action,
            string label,
            string shortcut,
            CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _disposed)) return false;
            if (!TryBeginOperation()) return false;
            try
            {
                ShellExperienceResult result = await action(cancellationToken);
                string message = result.Status switch
                {
                    ShellExperienceStatus.Accepted => string.Empty,
                    ShellExperienceStatus.Busy => $"Release held keys and mouse buttons, then select {label} again.",
                    ShellExperienceStatus.OutcomeUnknown => $"Windows may have received part of the shortcut. Press {shortcut} if {label} didn't open.",
                    _ => $"Windows couldn't open {label}. Select the island and retry, or press {shortcut}."
                };
                UpdateStatus(message);
                return !Volatile.Read(ref _disposed) && result.Status == ShellExperienceStatus.Accepted;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or Win32Exception)
            {
                Debug.WriteLine($"{label} launch failed: {failure.GetType().Name}.");
                UpdateStatus($"Windows couldn't open {label}. Press {shortcut}.");
                return false;
            }
            finally
            {
                EndOperation();
            }
        }

        private async Task<bool> SetRadioAsync(bool isWifi, bool enabled, CancellationToken cancellationToken)
        {
            string label = isWifi ? "Wi-Fi" : "Bluetooth";
            if (Volatile.Read(ref _disposed)) return false;
            if (!TryBeginOperation()) return false;
            try
            {
                RadioControlState state = isWifi
                    ? await _service.SetWifiAsync(enabled, cancellationToken)
                    : await _service.SetBluetoothAsync(enabled, cancellationToken);
                ApplyCurrent();

                string message = string.Empty;
                bool succeeded = state.IsSupported && state.CanToggle && state.IsOn == enabled;
                if (!state.IsSupported)
                    message = $"No {label} radio was detected on this PC.";
                else if (state.AccessStatus == RadioCapabilityStatus.AccessDenied)
                    message = $"{label} control requires permission in Windows Settings.";
                else if (!state.CanToggle)
                    message = $"{label} is controlled in Windows Settings ({state.Detail}).";
                else if (!succeeded)
                    message = $"Couldn't update {label} right now.";

                UpdateStatus(message);
                return succeeded && !Volatile.Read(ref _disposed);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException or InvalidOperationException)
            {
                Debug.WriteLine($"Control Center {label} toggle failed: {failure.GetType().Name}.");
                UpdateStatus($"Couldn't update {label}. Use Windows Settings.");
                return false;
            }
            finally
            {
                EndOperation();
            }
        }

        private bool TryBeginOperation()
        {
            if (Volatile.Read(ref _disposed)) return false;
            if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0) return false;
            Notify(nameof(IsBusy));
            Notify(nameof(CanInteract));
            return true;
        }

        private void EndOperation()
        {
            Interlocked.Exchange(ref _inFlight, 0);
            if (!Volatile.Read(ref _disposed))
            {
                Notify(nameof(IsBusy));
                Notify(nameof(CanInteract));
            }
        }

        private void OnServiceChanged(object? sender, EventArgs e)
        {
            if (!Volatile.Read(ref _disposed)) _dispatcher(ApplyCurrent);
        }

        private void ApplyCurrent()
        {
            ControlCenterSnapshot previous;
            ControlCenterSnapshot current;
            lock (_gate)
            {
                if (_disposed) return;
                previous = _snapshot;
                current = _service.Current;
                if (previous == current) return;
                _snapshot = current;
                _isUpdatingFromService = true;
            }

            try
            {
                if (previous.IsProbed != current.IsProbed) Notify(nameof(IsProbed));
                if (previous.Wifi != current.Wifi || previous.IsProbed != current.IsProbed)
                {
                    Notify(nameof(HasWifiRadio));
                    Notify(nameof(CanToggleWifi));
                    Notify(nameof(IsWifiOn));
                    Notify(nameof(WifiStatusText));
                    Notify(nameof(WifiActionLabel));
                    Notify(nameof(WifiAccessibleName));
                }
                if (previous.Bluetooth != current.Bluetooth || previous.IsProbed != current.IsProbed)
                {
                    Notify(nameof(HasBluetoothRadio));
                    Notify(nameof(CanToggleBluetooth));
                    Notify(nameof(IsBluetoothOn));
                    Notify(nameof(BluetoothStatusText));
                    Notify(nameof(BluetoothActionLabel));
                    Notify(nameof(BluetoothAccessibleName));
                }
                if (previous.Brightness != current.Brightness)
                {
                    Notify(nameof(HasBrightness));
                    Notify(nameof(BrightnessPercent));
                    Notify(nameof(BrightnessText));
                    Notify(nameof(BrightnessAccessibleName));
                }
                if (previous.IsEnergySaverOn != current.IsEnergySaverOn)
                {
                    Notify(nameof(IsEnergySaverOn));
                    Notify(nameof(EnergySaverStatusText));
                    Notify(nameof(EnergySaverAccessibleName));
                }
            }
            finally
            {
                lock (_gate) _isUpdatingFromService = false;
            }
        }

        private void UpdateStatus(string message)
        {
            bool changed;
            lock (_gate)
            {
                changed = SetStatusLocked(message);
            }
            if (changed) NotifyStatusChanged();
        }

        private bool SetStatusLocked(string message)
        {
            string normalized = message ?? string.Empty;
            if (string.Equals(_statusText, normalized, StringComparison.Ordinal)) return false;
            _statusText = normalized;
            return true;
        }

        private void NotifyStatusChanged()
        {
            Notify(nameof(StatusText));
            Notify(nameof(HasStatus));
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
            _service.Changed -= OnServiceChanged;
            _service.Dispose();
        }
    }
}
