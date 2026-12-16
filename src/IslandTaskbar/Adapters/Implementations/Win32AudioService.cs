using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.Media.Audio.Endpoints;
using Windows.Win32.System.Com;

namespace Windows.Win32
{
    internal static unsafe partial class ComHelpers
    {
        static partial void PopulateIUnknownImpl<TComInterface>(System.Com.IUnknown.Vtbl* vtable)
            where TComInterface : unmanaged
        {
            ComWrappers.GetIUnknownImpl(out nint queryInterface, out nint addRef, out nint release);
            vtable->QueryInterface_1 = (delegate* unmanaged[Stdcall]<System.Com.IUnknown*, Guid*, void**, Foundation.HRESULT>)queryInterface;
            vtable->AddRef_2 = (delegate* unmanaged[Stdcall]<System.Com.IUnknown*, uint>)addRef;
            vtable->Release_3 = (delegate* unmanaged[Stdcall]<System.Com.IUnknown*, uint>)release;
        }
    }
}

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>Event-driven Windows Core Audio adapter for the default render console endpoint (US-015).</summary>
    internal sealed unsafe class Win32AudioService : IAudioService
    {
        private const int ErrorNotFoundHResult = unchecked((int)0x80070490);
        private static readonly Guid EventContext = Guid.NewGuid();
        private static readonly AudioComWrappers ComWrapper = new();

        private readonly object _gate = new();
        private IMMDeviceEnumerator* _enumerator;
        private IAudioEndpointVolume* _endpointVolume;
        private IAudioEndpointVolumeCallback* _volumeCallbackPtr;
        private IMMNotificationClient* _notificationClientPtr;
        private AudioComCallback? _callback;
        private AudioSnapshot _current = AudioSnapshot.Unavailable;
        private bool _disposed;

        public Win32AudioService()
        {
            Initialize();
        }

        public AudioSnapshot Current
        {
            get
            {
                lock (_gate) return _current;
            }
        }

        public event EventHandler? Changed;

        public void SetVolumeScalar(float scalar)
        {
            if (float.IsNaN(scalar)) return;
            float clamped = Math.Clamp(scalar, 0f, 1f);
            IAudioEndpointVolume* volume = AcquireEndpointVolume();
            if (volume is null) return;
            try
            {
                Guid context = EventContext;
                volume->SetMasterVolumeLevelScalar(clamped, &context);
            }
            catch (COMException error)
            {
                HandleEndpointComFailure("SetMasterVolumeLevelScalar", error);
            }
            finally
            {
                volume->Release();
            }
        }

        public void SetMute(bool muted)
        {
            IAudioEndpointVolume* volume = AcquireEndpointVolume();
            if (volume is null) return;
            try
            {
                Guid context = EventContext;
                volume->SetMute(muted ? (BOOL)1 : (BOOL)0, &context);
            }
            catch (COMException error)
            {
                HandleEndpointComFailure("SetMute", error);
            }
            finally
            {
                volume->Release();
            }
        }

        public void ToggleMute()
        {
            IAudioEndpointVolume* volume = AcquireEndpointVolume();
            if (volume is null) return;
            try
            {
                BOOL currentMuted = default;
                volume->GetMute(&currentMuted);
                Guid context = EventContext;
                volume->SetMute(currentMuted != 0 ? (BOOL)0 : (BOOL)1, &context);
            }
            catch (COMException error)
            {
                HandleEndpointComFailure("ToggleMute", error);
            }
            finally
            {
                volume->Release();
            }
        }

        private void Initialize()
        {
            IMMDeviceEnumerator* enumerator = null;
            nint unknown = 0;
            IAudioEndpointVolumeCallback* volumeCallback = null;
            IMMNotificationClient* notificationClient = null;
            try
            {
                HRESULT hr = MMDeviceEnumerator.CreateInstance(out enumerator);
                if (hr.Failed || enumerator is null)
                {
                    SetUnavailable();
                    return;
                }

                var callback = new AudioComCallback(this);
                unknown = ComWrapper.GetOrCreateComInterfaceForObject(callback, CreateComInterfaceFlags.None);

                Guid volIid = typeof(IAudioEndpointVolumeCallback).GUID;
                if (Marshal.QueryInterface(unknown, in volIid, out nint volPtr) != 0)
                {
                    SetUnavailable();
                    return;
                }
                volumeCallback = (IAudioEndpointVolumeCallback*)volPtr;

                Guid mmIid = typeof(IMMNotificationClient).GUID;
                if (Marshal.QueryInterface(unknown, in mmIid, out nint mmPtr) != 0)
                {
                    SetUnavailable();
                    return;
                }
                notificationClient = (IMMNotificationClient*)mmPtr;

                Marshal.Release(unknown);
                unknown = 0;

                enumerator->RegisterEndpointNotificationCallback(notificationClient);

                lock (_gate)
                {
                    if (_disposed)
                    {
                        enumerator->UnregisterEndpointNotificationCallback(notificationClient);
                        return;
                    }
                    _enumerator = enumerator;
                    _volumeCallbackPtr = volumeCallback;
                    _notificationClientPtr = notificationClient;
                    _callback = callback;
                    enumerator = null;
                    volumeCallback = null;
                    notificationClient = null;
                }

                RebindDefaultEndpoint();
            }
            catch (Exception error) when (error is COMException or NotSupportedException or InvalidCastException)
            {
                Trace.TraceWarning($"Core Audio initialization unavailable: {error.GetType().Name} (0x{error.HResult:X8}): {error.Message}");
                SetUnavailable();
            }
            finally
            {
                if (unknown != 0) Marshal.Release(unknown);
                if (volumeCallback is not null) volumeCallback->Release();
                if (notificationClient is not null) notificationClient->Release();
                if (enumerator is not null) enumerator->Release();
            }
        }

        private void RebindDefaultEndpoint()
        {
            IMMDeviceEnumerator* enumerator = null;
            IAudioEndpointVolumeCallback* volumeCallback = null;
            IAudioEndpointVolume* previousVolume = null;

            lock (_gate)
            {
                if (_disposed || _enumerator is null || _volumeCallbackPtr is null) return;
                enumerator = _enumerator;
                enumerator->AddRef();
                volumeCallback = _volumeCallbackPtr;
                volumeCallback->AddRef();
                previousVolume = _endpointVolume;
                _endpointVolume = null;
            }

            if (previousVolume is not null)
            {
                try { previousVolume->UnregisterControlChangeNotify(volumeCallback); }
                catch (COMException) { }
                finally { previousVolume->Release(); }
            }

            IMMDevice* device = null;
            IAudioEndpointVolume* nextVolume = null;
            AudioSnapshot nextSnapshot = AudioSnapshot.Unavailable;

            try
            {
                enumerator->GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, &device);
                if (device is not null)
                {
                    Guid iid = typeof(IAudioEndpointVolume).GUID;
                    void* rawVolume = null;
                    device->Activate(&iid, CLSCTX.CLSCTX_INPROC_SERVER, null, &rawVolume);
                    nextVolume = (IAudioEndpointVolume*)rawVolume;
                    if (nextVolume is not null)
                    {
                        nextVolume->RegisterControlChangeNotify(volumeCallback);
                        float level = 0f;
                        nextVolume->GetMasterVolumeLevelScalar(&level);
                        BOOL muted = default;
                        nextVolume->GetMute(&muted);
                        nextSnapshot = new AudioSnapshot(true, Math.Clamp(level, 0f, 1f), muted != 0);
                    }
                }
            }
            catch (COMException error) when (error.HResult == ErrorNotFoundHResult)
            {
                nextSnapshot = AudioSnapshot.Unavailable;
            }
            catch (COMException error)
            {
                Trace.TraceWarning($"Core Audio endpoint bind failed (0x{error.HResult:X8}): {error.Message}");
                nextSnapshot = AudioSnapshot.Unavailable;
                if (nextVolume is not null)
                {
                    try { nextVolume->UnregisterControlChangeNotify(volumeCallback); }
                    catch (COMException) { }
                    nextVolume->Release();
                    nextVolume = null;
                }
            }
            finally
            {
                if (device is not null) device->Release();
                enumerator->Release();
            }

            bool changed = false;
            lock (_gate)
            {
                if (_disposed)
                {
                    if (nextVolume is not null)
                    {
                        try { nextVolume->UnregisterControlChangeNotify(volumeCallback); }
                        catch (COMException) { }
                        nextVolume->Release();
                    }
                    volumeCallback->Release();
                    return;
                }

                _endpointVolume = nextVolume;
                if (_current != nextSnapshot)
                {
                    _current = nextSnapshot;
                    changed = true;
                }
            }

            volumeCallback->Release();
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        private IAudioEndpointVolume* AcquireEndpointVolume()
        {
            lock (_gate)
            {
                if (_disposed || _endpointVolume is null) return null;
                _endpointVolume->AddRef();
                return _endpointVolume;
            }
        }

        private void HandleEndpointComFailure(string operation, COMException error)
        {
            Trace.TraceWarning($"Core Audio {operation} failed (0x{error.HResult:X8}): {error.Message}");
            if (!Volatile.Read(ref _disposed))
            {
                ThreadPool.QueueUserWorkItem(static state => ((Win32AudioService)state!).RebindDefaultEndpoint(), this);
            }
        }

        private void SetUnavailable()
        {
            bool changed = false;
            lock (_gate)
            {
                if (_disposed) return;
                if (_current != AudioSnapshot.Unavailable)
                {
                    _current = AudioSnapshot.Unavailable;
                    changed = true;
                }
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        private void OnEndpointVolumeNotify(float level, bool muted)
        {
            bool changed = false;
            lock (_gate)
            {
                if (_disposed || _endpointVolume is null) return;
                var next = new AudioSnapshot(true, Math.Clamp(level, 0f, 1f), muted);
                if (_current != next)
                {
                    _current = next;
                    changed = true;
                }
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        private void OnDefaultDeviceChanged(EDataFlow flow, ERole role)
        {
            if (flow != EDataFlow.eRender || role != ERole.eConsole) return;
            if (!Volatile.Read(ref _disposed))
            {
                ThreadPool.QueueUserWorkItem(static state => ((Win32AudioService)state!).RebindDefaultEndpoint(), this);
            }
        }

        public void Dispose()
        {
            IMMDeviceEnumerator* enumerator;
            IAudioEndpointVolume* endpointVolume;
            IAudioEndpointVolumeCallback* volumeCallback;
            IMMNotificationClient* notificationClient;
            AudioComCallback? callback;

            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                Changed = null;
                enumerator = _enumerator;
                _enumerator = null;
                endpointVolume = _endpointVolume;
                _endpointVolume = null;
                volumeCallback = _volumeCallbackPtr;
                _volumeCallbackPtr = null;
                notificationClient = _notificationClientPtr;
                _notificationClientPtr = null;
                callback = _callback;
                _callback = null;
                _current = AudioSnapshot.Unavailable;
            }

            callback?.Detach();

            if (endpointVolume is not null)
            {
                if (volumeCallback is not null)
                {
                    try { endpointVolume->UnregisterControlChangeNotify(volumeCallback); }
                    catch (COMException) { }
                }
                endpointVolume->Release();
            }

            if (enumerator is not null)
            {
                if (notificationClient is not null)
                {
                    try { enumerator->UnregisterEndpointNotificationCallback(notificationClient); }
                    catch (COMException) { }
                }
                enumerator->Release();
            }

            if (volumeCallback is not null) volumeCallback->Release();
            if (notificationClient is not null) notificationClient->Release();
        }

        private sealed class AudioComCallback : IAudioEndpointVolumeCallback.Interface, IMMNotificationClient.Interface
        {
            private Win32AudioService? _owner;

            public AudioComCallback(Win32AudioService owner)
            {
                _owner = owner;
            }

            public void Detach() => Interlocked.Exchange(ref _owner, null);

            public HRESULT OnNotify(AUDIO_VOLUME_NOTIFICATION_DATA* pNotify)
            {
                var owner = Volatile.Read(ref _owner);
                if (owner is not null && pNotify is not null)
                {
                    owner.OnEndpointVolumeNotify(pNotify->fMasterVolume, pNotify->bMuted != 0);
                }
                return default;
            }

            public HRESULT OnDeviceStateChanged(PCWSTR pwstrDeviceId, DEVICE_STATE dwNewState) => default;
            public HRESULT OnDeviceAdded(PCWSTR pwstrDeviceId) => default;
            public HRESULT OnDeviceRemoved(PCWSTR pwstrDeviceId) => default;

            public HRESULT OnDefaultDeviceChanged(EDataFlow flow, ERole role, PCWSTR pwstrDefaultDeviceId)
            {
                Volatile.Read(ref _owner)?.OnDefaultDeviceChanged(flow, role);
                return default;
            }

            public HRESULT OnPropertyValueChanged(PCWSTR pwstrDeviceId, PROPERTYKEY key) => default;
        }

        private sealed class AudioComWrappers : ComWrappers
        {
            private static readonly ComInterfaceEntry* Entries = CreateEntries();

            private static ComInterfaceEntry* CreateEntries()
            {
                var entries = (ComInterfaceEntry*)RuntimeHelpers.AllocateTypeAssociatedMemory(
                    typeof(AudioComWrappers), sizeof(ComInterfaceEntry) * 2);

                var volumeVtbl = (IAudioEndpointVolumeCallback.Vtbl*)RuntimeHelpers.AllocateTypeAssociatedMemory(
                    typeof(AudioComWrappers), sizeof(IAudioEndpointVolumeCallback.Vtbl));
                ComHelpers.PopulateIUnknown<IAudioEndpointVolumeCallback>(
                    (Windows.Win32.System.Com.IUnknown.Vtbl*)volumeVtbl);
                IAudioEndpointVolumeCallback.PopulateVTable(volumeVtbl);
                entries[0] = new ComInterfaceEntry
                {
                    IID = typeof(IAudioEndpointVolumeCallback).GUID,
                    Vtable = (nint)volumeVtbl
                };

                var notificationVtbl = (IMMNotificationClient.Vtbl*)RuntimeHelpers.AllocateTypeAssociatedMemory(
                    typeof(AudioComWrappers), sizeof(IMMNotificationClient.Vtbl));
                ComHelpers.PopulateIUnknown<IMMNotificationClient>(
                    (Windows.Win32.System.Com.IUnknown.Vtbl*)notificationVtbl);
                IMMNotificationClient.PopulateVTable(notificationVtbl);
                entries[1] = new ComInterfaceEntry
                {
                    IID = typeof(IMMNotificationClient).GUID,
                    Vtable = (nint)notificationVtbl
                };

                return entries;
            }

            protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
            {
                if (obj is AudioComCallback)
                {
                    count = 2;
                    return Entries;
                }
                count = 0;
                return null;
            }

            protected override object? CreateObject(nint externalComObject, CreateObjectFlags flags) => null;
            protected override void ReleaseObjects(System.Collections.IEnumerable objects) { }
        }
    }
}
