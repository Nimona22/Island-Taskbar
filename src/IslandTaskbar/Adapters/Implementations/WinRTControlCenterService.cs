using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Windows.Devices.Radios;
using Windows.Foundation;
using Windows.System;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Com;
using Windows.Win32.System.Variant;
using Windows.Win32.System.Wmi;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>
    /// Real Windows Control Center adapter (US-024): WinRT Radio discovery/control,
    /// CsWin32 DDC/CI monitor brightness, Win+A Quick Settings shortcut, and ms-settings:* handoffs.
    /// </summary>
    internal sealed class WinRTControlCenterService : IControlCenterService
    {
        private const int VirtualKeyA = 0x41;
        private const int VirtualKeyK = 0x4B;
        private const int VirtualKeyP = 0x50;
        private const uint McCapsBrightness = 0x00000002;

        private readonly Func<nint> _owner;
        private readonly object _stateGate = new();
        private readonly SemaphoreSlim _operationGate = new(1, 1);
        private readonly CancellationTokenSource _lifetime = new();
        private ControlCenterSnapshot _current = ControlCenterSnapshot.Initial;
        private Radio? _wifiRadio;
        private Radio? _bluetoothRadio;
        private RadioAccessStatus _radioAccess = RadioAccessStatus.Unspecified;
        private int _quickSettingsInFlight;
        private int _refreshCallCount;
        private bool _disposed;

        internal WinRTControlCenterService(Func<nint> owner)
        {
            ArgumentNullException.ThrowIfNull(owner);
            _owner = owner;
        }

        public ControlCenterSnapshot Current { get { lock (_stateGate) return _current; } }
        internal int RefreshCallCount => Volatile.Read(ref _refreshCallCount);
        public event EventHandler? Changed;

        public async Task RefreshAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _disposed)) return;
            Interlocked.Increment(ref _refreshCallCount);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            try
            {
                await _operationGate.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                if (Volatile.Read(ref _disposed)) return;
                await RefreshUnderGateAsync(linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _operationGate.Release();
            }
        }

        public Task<RadioControlState> SetWifiAsync(bool enabled, CancellationToken cancellationToken) =>
            SetRadioAsync(RadioKind.WiFi, enabled, cancellationToken);

        public Task<RadioControlState> SetBluetoothAsync(bool enabled, CancellationToken cancellationToken) =>
            SetRadioAsync(RadioKind.Bluetooth, enabled, cancellationToken);

        public async Task<BrightnessState> SetBrightnessAsync(int percent, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _disposed)) return Current.Brightness;

            int clamped = Math.Clamp(percent, 0, 100);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            try
            {
                await _operationGate.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return Current.Brightness;
            }

            try
            {
                if (Volatile.Read(ref _disposed)) return Current.Brightness;
                nint owner = _owner();
                BrightnessState updated = await Task.Run(() => TrySetBrightness(owner, clamped), linked.Token)
                    .ConfigureAwait(false);
                UpdateSnapshot(snapshot => snapshot with { IsProbed = true, Brightness = updated });
                return updated;
            }
            finally
            {
                _operationGate.Release();
            }
        }

        public async Task<bool> OpenSettingsAsync(ControlCenterTarget target, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _disposed)) return false;

            string uriText = target switch
            {
                ControlCenterTarget.NetworkSettings => "ms-settings:network",
                ControlCenterTarget.WifiSettings => "ms-settings:network-wifi",
                ControlCenterTarget.BluetoothSettings => "ms-settings:bluetooth",
                ControlCenterTarget.DisplaySettings => "ms-settings:display",
                ControlCenterTarget.NightLightSettings => "ms-settings:nightlight",
                ControlCenterTarget.PowerSettings => "ms-settings:powersleep",
                ControlCenterTarget.SoundSettings => "ms-settings:sound",
                ControlCenterTarget.AirplaneModeSettings => "ms-settings:network-airplanemode",
                ControlCenterTarget.BatterySaverSettings => "ms-settings:batterysaver",
                ControlCenterTarget.HotspotSettings => "ms-settings:network-mobilehotspot",
                ControlCenterTarget.FocusSettings => "ms-settings:notifications",
                _ => throw new ArgumentOutOfRangeException(nameof(target))
            };

            try
            {
                return await Launcher.LaunchUriAsync(new Uri(uriText))
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Control Center settings launch failed ({target}): {failure.GetType().Name}.");
                return false;
            }
        }

        public Task<ShellExperienceResult> OpenQuickSettingsAsync(CancellationToken cancellationToken) =>
            DispatchShellShortcutAsync(VirtualKeyA, ShellShortcut.SendQuickSettings, cancellationToken);

        public Task<ShellExperienceResult> OpenCastAsync(CancellationToken cancellationToken) =>
            DispatchShellShortcutAsync(VirtualKeyK, ShellShortcut.SendCast, cancellationToken);

        public Task<ShellExperienceResult> OpenProjectAsync(CancellationToken cancellationToken) =>
            DispatchShellShortcutAsync(VirtualKeyP, ShellShortcut.SendProject, cancellationToken);

        private async Task<ShellExperienceResult> DispatchShellShortcutAsync(
            int virtualKey,
            Func<Func<ShellKeyInput[], uint>, ShellExperienceResult> dispatch,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _disposed)) return new(ShellExperienceStatus.Denied);
            if (Interlocked.CompareExchange(ref _quickSettingsInFlight, 1, 0) != 0)
                return new(ShellExperienceStatus.Busy);
            // Capture the HWND on the caller's UI context. The worker never reads a XAML object.
            try
            {
                nint owner = _owner();
                return await Win32ShellExperienceLauncher.DispatchShortcutAsync(
                    owner, virtualKey, dispatch, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _quickSettingsInFlight, 0);
            }
        }

        private async Task<RadioControlState> SetRadioAsync(RadioKind kind, bool enabled, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _disposed))
                return kind == RadioKind.WiFi ? Current.Wifi : Current.Bluetooth;

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            try
            {
                await _operationGate.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return kind == RadioKind.WiFi ? Current.Wifi : Current.Bluetooth;
            }

            try
            {
                if (Volatile.Read(ref _disposed))
                    return kind == RadioKind.WiFi ? Current.Wifi : Current.Bluetooth;

                await RefreshRadiosUnderGateAsync(linked.Token).ConfigureAwait(false);
                Radio? radio = kind == RadioKind.WiFi ? _wifiRadio : _bluetoothRadio;
                if (radio is null || _radioAccess != RadioAccessStatus.Allowed || radio.State == RadioState.Disabled)
                    return kind == RadioKind.WiFi ? Current.Wifi : Current.Bluetooth;

                RadioState requested = enabled ? RadioState.On : RadioState.Off;
                RadioAccessStatus result = _radioAccess;
                try
                {
                    if (radio.State != requested)
                        result = await radio.SetStateAsync(requested).AsTask(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception failure) when (failure is COMException or UnauthorizedAccessException or InvalidOperationException)
                {
                    Debug.WriteLine($"Radio.SetStateAsync({kind}) failed: {failure.GetType().Name}.");
                    result = RadioAccessStatus.DeniedBySystem;
                }

                if (result != RadioAccessStatus.Allowed)
                    _radioAccess = result;

                RadioControlState updated = BuildRadioState(kind, radio, _radioAccess);
                UpdateSnapshot(snapshot => kind == RadioKind.WiFi
                    ? snapshot with { IsProbed = true, Wifi = updated }
                    : snapshot with { IsProbed = true, Bluetooth = updated });
                return updated;
            }
            finally
            {
                _operationGate.Release();
            }
        }

        private async Task RefreshUnderGateAsync(CancellationToken cancellationToken)
        {
            await RefreshRadiosUnderGateAsync(cancellationToken).ConfigureAwait(false);
            nint owner = _owner();
            BrightnessState brightness = await Task.Run(() => ProbeBrightness(owner), cancellationToken)
                .ConfigureAwait(false);
            bool energySaverOn = ReadEnergySaverOn();
            UpdateSnapshot(_ => new ControlCenterSnapshot(
                true,
                BuildRadioState(RadioKind.WiFi, _wifiRadio, _radioAccess),
                BuildRadioState(RadioKind.Bluetooth, _bluetoothRadio, _radioAccess),
                brightness,
                energySaverOn));
        }

        private static bool ReadEnergySaverOn()
        {
            try
            {
                return Windows.System.Power.PowerManager.EnergySaverStatus == Windows.System.Power.EnergySaverStatus.On;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
            {
                Debug.WriteLine($"EnergySaverStatus read failed: {failure.GetType().Name}.");
                return false;
            }
        }

        private async Task RefreshRadiosUnderGateAsync(CancellationToken cancellationToken)
        {
            RadioAccessStatus access = _radioAccess;
            try
            {
                access = await Radio.RequestAccessAsync().AsTask(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
            {
                Debug.WriteLine($"Radio.RequestAccessAsync failed: {failure.GetType().Name}.");
                access = RadioAccessStatus.DeniedBySystem;
            }

            IReadOnlyList<Radio> radios = Array.Empty<Radio>();
            try
            {
                radios = await Radio.GetRadiosAsync().AsTask(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
            {
                Debug.WriteLine($"Radio.GetRadiosAsync failed: {failure.GetType().Name}.");
            }

            if (Volatile.Read(ref _disposed)) return;

            Radio? nextWifi = null;
            Radio? nextBluetooth = null;
            foreach (Radio candidate in radios)
            {
                try
                {
                    if (candidate.Kind == RadioKind.WiFi && nextWifi is null)
                        nextWifi = candidate;
                    else if (candidate.Kind == RadioKind.Bluetooth && nextBluetooth is null)
                        nextBluetooth = candidate;
                }
                catch (Exception failure) when (failure is COMException or InvalidOperationException)
                {
                    Debug.WriteLine($"Radio inspection skipped: {failure.GetType().Name}.");
                }
            }

            _radioAccess = access;
            ReplaceRadioSubscription(ref _wifiRadio, nextWifi);
            ReplaceRadioSubscription(ref _bluetoothRadio, nextBluetooth);
            UpdateSnapshot(snapshot => snapshot with
            {
                IsProbed = true,
                Wifi = BuildRadioState(RadioKind.WiFi, _wifiRadio, _radioAccess),
                Bluetooth = BuildRadioState(RadioKind.Bluetooth, _bluetoothRadio, _radioAccess)
            });
        }

        private void ReplaceRadioSubscription(ref Radio? slot, Radio? next)
        {
            if (ReferenceEquals(slot, next)) return;
            if (slot is not null) slot.StateChanged -= OnRadioStateChanged;
            slot = next;
            if (slot is not null && !Volatile.Read(ref _disposed))
                slot.StateChanged += OnRadioStateChanged;
        }

        private void OnRadioStateChanged(Radio sender, object args)
        {
            if (Volatile.Read(ref _disposed)) return;
            try
            {
                RadioKind kind = sender.Kind;
                RadioAccessStatus access = _radioAccess;
                RadioControlState updated = BuildRadioState(kind, sender, access);
                UpdateSnapshot(snapshot => kind switch
                {
                    RadioKind.WiFi => snapshot with { IsProbed = true, Wifi = updated },
                    RadioKind.Bluetooth => snapshot with { IsProbed = true, Bluetooth = updated },
                    _ => snapshot
                });
            }
            catch (Exception failure) when (failure is COMException or InvalidOperationException)
            {
                Debug.WriteLine($"Radio state event read failed: {failure.GetType().Name}.");
            }
        }

        private static RadioControlState BuildRadioState(RadioKind kind, Radio? radio, RadioAccessStatus access)
        {
            string missing = kind == RadioKind.WiFi ? "No Wi-Fi adapter detected" : "No Bluetooth radio detected";
            RadioCapabilityStatus capability = access switch
            {
                RadioAccessStatus.Allowed => RadioCapabilityStatus.Available,
                RadioAccessStatus.DeniedByUser or RadioAccessStatus.DeniedBySystem => RadioCapabilityStatus.AccessDenied,
                _ => RadioCapabilityStatus.Unsupported
            };

            if (radio is null)
                return new RadioControlState(false, false, false, RadioCapabilityStatus.Unsupported, missing);

            try
            {
                RadioState state = radio.State;
                bool isOn = state == RadioState.On;
                bool canToggle = access == RadioAccessStatus.Allowed && state != RadioState.Disabled;
                string detail = state switch
                {
                    RadioState.On => access == RadioAccessStatus.Allowed ? "On" : "On (Windows Settings)",
                    RadioState.Off => access == RadioAccessStatus.Allowed ? "Off" : "Off (Windows Settings)",
                    RadioState.Disabled => "Disabled in Windows",
                    _ => access == RadioAccessStatus.Allowed ? "Unavailable" : "Windows Settings"
                };
                return new RadioControlState(true, canToggle, isOn, capability, detail);
            }
            catch (Exception failure) when (failure is COMException or InvalidOperationException)
            {
                Debug.WriteLine($"Radio state read failed: {failure.GetType().Name}.");
                return new RadioControlState(false, false, false, RadioCapabilityStatus.Unsupported, missing);
            }
        }

        private static BrightnessState ProbeBrightness(nint hwnd)
        {
            BrightnessState ddc = ProbeMonitorBrightness((HWND)hwnd);
            return ddc.IsSupported ? ddc : TryReadWmiBrightness();
        }

        private static BrightnessState TrySetBrightness(nint hwnd, int percent)
        {
            BrightnessState ddc = TrySetMonitorBrightness((HWND)hwnd, percent);
            return ddc.IsSupported ? ddc : TrySetWmiBrightness(percent);
        }

        private static BrightnessState ProbeMonitorBrightness(HWND hwnd) =>
            QueryBrightnessMonitor(hwnd, static (physical, min, current, max) =>
            {
                uint clamped = Math.Clamp(current, min, max);
                int percent = (int)Math.Round((clamped - min) * 100.0 / (max - min));
                return new BrightnessState(true, Math.Clamp(percent, 0, 100), min, max);
            }, "probe");

        private static BrightnessState TrySetMonitorBrightness(HWND hwnd, int percent)
        {
            int clampedPercent = Math.Clamp(percent, 0, 100);
            return QueryBrightnessMonitor(hwnd, (physical, min, current, max) =>
            {
                uint raw = min + (uint)Math.Round((max - min) * (clampedPercent / 100.0));
                bool applied = PInvoke.SetMonitorBrightness(physical, raw) != 0;
                uint effective = applied ? raw : Math.Clamp(current, min, max);
                int effectivePercent = (int)Math.Round((effective - min) * 100.0 / (max - min));
                return new BrightnessState(true, Math.Clamp(effectivePercent, 0, 100), min, max);
            }, "write");
        }

        private static unsafe BrightnessState QueryBrightnessMonitor(
            HWND hwnd,
            Func<HANDLE, uint, uint, uint, BrightnessState> handler,
            string operation)
        {
            try
            {
                HMONITOR monitor = PInvoke.MonitorFromWindow(hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
                if (monitor == default) return BrightnessState.Unsupported;

                if (!PInvoke.GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint count) || count == 0)
                    return BrightnessState.Unsupported;

                var physicalMonitors = new PHYSICAL_MONITOR[count];
                if (!PInvoke.GetPhysicalMonitorsFromHMONITOR(monitor, physicalMonitors))
                    return BrightnessState.Unsupported;

                try
                {
                    foreach (PHYSICAL_MONITOR physical in physicalMonitors)
                    {
                        uint caps = 0;
                        uint colorTemps = 0;
                        uint min = 0;
                        uint current = 0;
                        uint max = 0;
                        if (PInvoke.GetMonitorCapabilities(physical.hPhysicalMonitor, &caps, &colorTemps) != 0
                            && (caps & McCapsBrightness) != 0
                            && PInvoke.GetMonitorBrightness(physical.hPhysicalMonitor, &min, &current, &max) != 0
                            && max > min)
                        {
                            return handler(physical.hPhysicalMonitor, min, current, max);
                        }
                    }

                    return BrightnessState.Unsupported;
                }
                finally
                {
                    PInvoke.DestroyPhysicalMonitors(physicalMonitors);
                }
            }
            catch (Exception failure) when (failure is COMException or Win32Exception or InvalidOperationException)
            {
                Debug.WriteLine($"DDC/CI brightness {operation} failed: {failure.GetType().Name}.");
                return BrightnessState.Unsupported;
            }
        }

        // Built-in laptop panel fallback via root\WMI (pure CsWin32 COM, zero extra packages).
        private static readonly Guid WbemLocatorClsid = new("4590F811-1D3A-11D0-891F-00AA004B2E24");
        private const uint RpcCAuthnWinnt = 10;
        private const uint RpcCAuthzNone = 0;
        private const int WbemInfinite = -1;

        private unsafe delegate BrightnessState WmiServicesOperation(IWbemServices* services);

        private sealed class NullBstrHandle : SafeHandle
        {
            internal static readonly NullBstrHandle Instance = new();
            private NullBstrHandle() : base(nint.Zero, ownsHandle: false) { }
            public override bool IsInvalid => false;
            protected override bool ReleaseHandle() => true;
        }

        private static unsafe BrightnessState TryReadWmiBrightness() =>
            WithWmiServices("read", services =>
            {
                using SysFreeStringSafeHandle queryLang = PInvoke.SysAllocString("WQL");
                using SysFreeStringSafeHandle query = PInvoke.SysAllocString("SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active = TRUE");
                IEnumWbemClassObject* enumerator = null;
                IWbemClassObject* instance = null;
                try
                {
                    services->ExecQuery(
                        queryLang,
                        query,
                        WBEM_GENERIC_FLAG_TYPE.WBEM_FLAG_FORWARD_ONLY | WBEM_GENERIC_FLAG_TYPE.WBEM_FLAG_RETURN_IMMEDIATELY,
                        null,
                        &enumerator);
                    if (enumerator is null) return BrightnessState.Unsupported;

                    uint returned = 0;
                    var batch = new IWbemClassObject*[1];
                    fixed (IWbemClassObject** pBatch = batch)
                    {
                        enumerator->Next(WbemInfinite, 1, pBatch, out returned);
                    }
                    if (returned == 0 || batch[0] is null) return BrightnessState.Unsupported;
                    instance = batch[0];

                    VARIANT value = default;
                    try
                    {
                        fixed (char* pName = "CurrentBrightness")
                        {
                            instance->Get(pName, 0, &value, null, null);
                        }
                        int percent = ExtractWmiByteOrInt(value);
                        if (percent < 0) return BrightnessState.Unsupported;
                        return new BrightnessState(true, Math.Clamp(percent, 0, 100), 0, 100);
                    }
                    finally
                    {
                        PInvoke.VariantClear(ref value);
                    }
                }
                finally
                {
                    if (instance is not null) instance->Release();
                    if (enumerator is not null) enumerator->Release();
                }
            });

        private static unsafe BrightnessState TrySetWmiBrightness(int percent)
        {
            int clamped = Math.Clamp(percent, 0, 100);
            return WithWmiServices("write", services =>
            {
                using SysFreeStringSafeHandle queryLang = PInvoke.SysAllocString("WQL");
                using SysFreeStringSafeHandle query = PInvoke.SysAllocString("SELECT __RELPATH FROM WmiMonitorBrightnessMethods WHERE Active = TRUE");
                using SysFreeStringSafeHandle classNameHandle = PInvoke.SysAllocString("WmiMonitorBrightnessMethods");
                using SysFreeStringSafeHandle methodNameHandle = PInvoke.SysAllocString("WmiSetBrightness");
                SysFreeStringSafeHandle? relPathHandle = null;
                IEnumWbemClassObject* enumerator = null;
                IWbemClassObject* instance = null;
                IWbemClassObject* classObj = null;
                IWbemClassObject* inParamsDef = null;
                IWbemClassObject* inParams = null;
                try
                {
                    services->ExecQuery(
                        queryLang,
                        query,
                        WBEM_GENERIC_FLAG_TYPE.WBEM_FLAG_FORWARD_ONLY | WBEM_GENERIC_FLAG_TYPE.WBEM_FLAG_RETURN_IMMEDIATELY,
                        null,
                        &enumerator);
                    if (enumerator is null) return BrightnessState.Unsupported;

                    uint returned = 0;
                    var batch = new IWbemClassObject*[1];
                    fixed (IWbemClassObject** pBatch = batch)
                    {
                        enumerator->Next(WbemInfinite, 1, pBatch, out returned);
                    }
                    if (returned == 0 || batch[0] is null) return BrightnessState.Unsupported;
                    instance = batch[0];

                    VARIANT pathVar = default;
                    try
                    {
                        fixed (char* pRelPath = "__RELPATH")
                        {
                            instance->Get(pRelPath, 0, &pathVar, null, null);
                        }
                        if (pathVar.Anonymous.Anonymous.vt != VARENUM.VT_BSTR || pathVar.Anonymous.Anonymous.Anonymous.bstrVal.Value is null)
                            return BrightnessState.Unsupported;
                        relPathHandle = PInvoke.SysAllocString(pathVar.Anonymous.Anonymous.Anonymous.bstrVal.ToString());
                    }
                    finally
                    {
                        PInvoke.VariantClear(ref pathVar);
                    }

                    BSTR className = new((char*)classNameHandle.DangerousGetHandle());
                    BSTR methodName = new((char*)methodNameHandle.DangerousGetHandle());
                    BSTR relPathBstr = new((char*)relPathHandle.DangerousGetHandle());

                    services->GetObject(className, 0, null, &classObj, null);
                    if (classObj is null) return BrightnessState.Unsupported;
                    classObj->GetMethod("WmiSetBrightness", 0, &inParamsDef, null);
                    if (inParamsDef is null) return BrightnessState.Unsupported;
                    inParamsDef->SpawnInstance(0, &inParams);
                    if (inParams is null) return BrightnessState.Unsupported;

                    VARIANT timeoutVar = default;
                    timeoutVar.Anonymous.Anonymous.vt = VARENUM.VT_I4;
                    timeoutVar.Anonymous.Anonymous.Anonymous.lVal = 0;
                    fixed (char* pTimeout = "Timeout")
                    {
                        inParams->Put(pTimeout, 0, &timeoutVar, (int)CIMTYPE_ENUMERATION.CIM_UINT32);
                    }

                    VARIANT brightnessVar = default;
                    brightnessVar.Anonymous.Anonymous.vt = VARENUM.VT_UI1;
                    brightnessVar.Anonymous.Anonymous.Anonymous.bVal = (byte)clamped;
                    fixed (char* pBrightness = "Brightness")
                    {
                        inParams->Put(pBrightness, 0, &brightnessVar, (int)CIMTYPE_ENUMERATION.CIM_UINT8);
                    }

                    services->ExecMethod(relPathBstr, methodName, 0, null, inParams, null, null);
                    return new BrightnessState(true, clamped, 0, 100);
                }
                finally
                {
                    if (inParams is not null) inParams->Release();
                    if (inParamsDef is not null) inParamsDef->Release();
                    if (classObj is not null) classObj->Release();
                    if (instance is not null) instance->Release();
                    if (enumerator is not null) enumerator->Release();
                    relPathHandle?.Dispose();
                }
            });
        }

        private static unsafe BrightnessState WithWmiServices(string operation, WmiServicesOperation action)
        {
            int comResult = PInvoke.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED).Value;
            try
            {
                IWbemLocator* locator = null;
                IWbemServices* services = null;
                using SysFreeStringSafeHandle namespaceHandle = PInvoke.SysAllocString(@"root\WMI");
                try
                {
                    Guid clsid = WbemLocatorClsid;
                    Guid iidLocator = typeof(IWbemLocator).GUID;
                    void* rawLocator = null;
                    PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iidLocator, &rawLocator)
                        .ThrowOnFailure();
                    locator = (IWbemLocator*)rawLocator;

                    locator->ConnectServer(
                        namespaceHandle,
                        NullBstrHandle.Instance,
                        NullBstrHandle.Instance,
                        NullBstrHandle.Instance,
                        0,
                        NullBstrHandle.Instance,
                        null,
                        &services);
                    if (services is null) return BrightnessState.Unsupported;

                    PInvoke.CoSetProxyBlanket(
                        (IUnknown*)services,
                        RpcCAuthnWinnt,
                        RpcCAuthzNone,
                        default,
                        RPC_C_AUTHN_LEVEL.RPC_C_AUTHN_LEVEL_CALL,
                        RPC_C_IMP_LEVEL.RPC_C_IMP_LEVEL_IMPERSONATE,
                        null,
                        EOLE_AUTHENTICATION_CAPABILITIES.EOAC_NONE).ThrowOnFailure();

                    return action(services);
                }
                finally
                {
                    if (services is not null) services->Release();
                    if (locator is not null) locator->Release();
                }
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or Win32Exception or InvalidOperationException or NotSupportedException)
            {
                Debug.WriteLine($"WMI brightness {operation} failed: {failure.GetType().Name} (0x{failure.HResult:X8}).");
                return BrightnessState.Unsupported;
            }
            finally
            {
                if (comResult >= 0) PInvoke.CoUninitialize();
            }
        }

        private static int ExtractWmiByteOrInt(VARIANT value) => value.Anonymous.Anonymous.vt switch
        {
            VARENUM.VT_UI1 => value.Anonymous.Anonymous.Anonymous.bVal,
            VARENUM.VT_I1 => value.Anonymous.Anonymous.Anonymous.cVal,
            VARENUM.VT_I2 => value.Anonymous.Anonymous.Anonymous.iVal,
            VARENUM.VT_UI2 => value.Anonymous.Anonymous.Anonymous.uiVal,
            VARENUM.VT_I4 => value.Anonymous.Anonymous.Anonymous.lVal,
            VARENUM.VT_UI4 => (int)Math.Min(value.Anonymous.Anonymous.Anonymous.ulVal, int.MaxValue),
            _ => -1
        };

        private void UpdateSnapshot(Func<ControlCenterSnapshot, ControlCenterSnapshot> transform)
        {
            bool changed;
            lock (_stateGate)
            {
                if (_disposed) return;
                ControlCenterSnapshot next = transform(_current);
                changed = next != _current;
                _current = next;
            }

            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            Radio? wifi;
            Radio? bluetooth;
            lock (_stateGate)
            {
                if (_disposed) return;
                _disposed = true;
                Changed = null;
                wifi = _wifiRadio;
                bluetooth = _bluetoothRadio;
                _wifiRadio = null;
                _bluetoothRadio = null;
            }

            if (wifi is not null) wifi.StateChanged -= OnRadioStateChanged;
            if (bluetooth is not null) bluetooth.StateChanged -= OnRadioStateChanged;
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
    }
}
