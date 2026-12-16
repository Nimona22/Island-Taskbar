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
        private readonly AudioEndpointOwner<BoundEndpoint> _endpointOwner;
        private IMMDeviceEnumerator* _enumerator;
        private IMMNotificationClient* _notificationClientPtr;
        private NotificationClientCallback? _notificationCallback;
        private AudioSnapshot _current = AudioSnapshot.Unavailable;
        private bool _publishChanged;
        private bool _disposed;

        public Win32AudioService()
        {
            _endpointOwner = new AudioEndpointOwner<BoundEndpoint>(
                BindDefaultEndpoint,
                static work => ThreadPool.QueueUserWorkItem(static state => ((Action)state!)(), work),
                OnEndpointPublished,
                NotifyAfterPublish);
            Initialize();
        }

        public AudioSnapshot Current => Volatile.Read(ref _current);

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
            IMMNotificationClient* notificationClient = null;
            NotificationClientCallback? notificationCallback = null;
            try
            {
                HRESULT hr = MMDeviceEnumerator.CreateInstance(out enumerator);
                if (hr.Failed || enumerator is null)
                {
                    SetUnavailable();
                    return;
                }

                notificationCallback = new NotificationClientCallback(this);
                unknown = ComWrapper.GetOrCreateComInterfaceForObject(notificationCallback, CreateComInterfaceFlags.None);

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
                        try { enumerator->UnregisterEndpointNotificationCallback(notificationClient); }
                        catch (COMException) { }
                        notificationCallback.Detach();
                        return;
                    }
                    _enumerator = enumerator;
                    _notificationClientPtr = notificationClient;
                    _notificationCallback = notificationCallback;
                    enumerator = null;
                    notificationClient = null;
                }

                _endpointOwner.RequestSynchronously();
            }
            catch (Exception error) when (error is COMException or NotSupportedException or InvalidCastException)
            {
                Trace.TraceWarning($"Core Audio initialization unavailable: {error.GetType().Name} (0x{error.HResult:X8}): {error.Message}");
                SetUnavailable();
            }
            finally
            {
                if (unknown != 0) Marshal.Release(unknown);
                if (notificationClient is not null)
                {
                    notificationCallback?.Detach();
                    notificationClient->Release();
                }
                if (enumerator is not null) enumerator->Release();
            }
        }

        private BoundEndpoint? BindDefaultEndpoint()
        {
            IMMDeviceEnumerator* enumerator = null;
            lock (_gate)
            {
                if (_disposed || _enumerator is null) return null;
                enumerator = _enumerator;
                enumerator->AddRef();
            }

            IMMDevice* device = null;
            IAudioEndpointVolume* nextVolume = null;
            nint unknown = 0;
            IAudioEndpointVolumeCallback* volumeCallbackPtr = null;
            EndpointVolumeCallback? volumeCallback = null;
            bool registered = false;

            try
            {
                enumerator->GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, &device);
                if (device is null) return null;

                Guid iid = typeof(IAudioEndpointVolume).GUID;
                void* rawVolume = null;
                device->Activate(&iid, CLSCTX.CLSCTX_INPROC_SERVER, null, &rawVolume);
                nextVolume = (IAudioEndpointVolume*)rawVolume;
                if (nextVolume is null) return null;

                volumeCallback = new EndpointVolumeCallback(this);
                unknown = ComWrapper.GetOrCreateComInterfaceForObject(volumeCallback, CreateComInterfaceFlags.None);
                Guid volIid = typeof(IAudioEndpointVolumeCallback).GUID;
                if (Marshal.QueryInterface(unknown, in volIid, out nint volPtr) != 0)
                {
                    return null;
                }
                volumeCallbackPtr = (IAudioEndpointVolumeCallback*)volPtr;
                Marshal.Release(unknown);
                unknown = 0;

                nextVolume->RegisterControlChangeNotify(volumeCallbackPtr);
                registered = true;

                float level = 0f;
                nextVolume->GetMasterVolumeLevelScalar(&level);
                BOOL muted = default;
                nextVolume->GetMute(&muted);

                var snapshot = new AudioSnapshot(true, Math.Clamp(level, 0f, 1f), muted != 0);
                var bound = new BoundEndpoint(nextVolume, volumeCallbackPtr, volumeCallback, snapshot);
                volumeCallback.Attach(bound);
                nextVolume = null;
                volumeCallbackPtr = null;
                registered = false;
                return bound;
            }
            catch (COMException error) when (error.HResult == ErrorNotFoundHResult)
            {
                return null;
            }
            catch (COMException error)
            {
                Trace.TraceWarning($"Core Audio endpoint bind failed (0x{error.HResult:X8}): {error.Message}");
                return null;
            }
            finally
            {
                if (unknown != 0) Marshal.Release(unknown);
                if (nextVolume is not null)
                {
                    if (registered && volumeCallbackPtr is not null)
                    {
                        try { nextVolume->UnregisterControlChangeNotify(volumeCallbackPtr); }
                        catch (COMException) { }
                    }
                    nextVolume->Release();
                }
                if (volumeCallbackPtr is not null)
                {
                    volumeCallback?.Detach();
                    volumeCallbackPtr->Release();
                }
                if (device is not null) device->Release();
                enumerator->Release();
            }
        }

        private void OnEndpointPublished(BoundEndpoint? endpoint)
        {
            AudioSnapshot next = endpoint?.InitialSnapshot ?? AudioSnapshot.Unavailable;
            if (Volatile.Read(ref _current) != next)
            {
                Volatile.Write(ref _current, next);
                _publishChanged = true;
            }
            else
            {
                _publishChanged = false;
            }
        }

        private void NotifyAfterPublish()
        {
            if (!_publishChanged) return;
            _publishChanged = false;
            if (!Volatile.Read(ref _disposed))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        private IAudioEndpointVolume* AcquireEndpointVolume()
        {
            IAudioEndpointVolume* volume = null;
            _endpointOwner.UseCurrent(binding => volume = binding.AcquireVolume());
            return volume;
        }

        private void HandleEndpointComFailure(string operation, COMException error)
        {
            Trace.TraceWarning($"Core Audio {operation} failed (0x{error.HResult:X8}): {error.Message}");
            if (!Volatile.Read(ref _disposed))
            {
                _endpointOwner.Request();
            }
        }

        private void SetUnavailable()
        {
            bool changed = false;
            lock (_gate)
            {
                if (_disposed) return;
                if (Volatile.Read(ref _current) != AudioSnapshot.Unavailable)
                {
                    Volatile.Write(ref _current, AudioSnapshot.Unavailable);
                    changed = true;
                }
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        private void OnEndpointVolumeNotify(BoundEndpoint binding, float level, bool muted)
        {
            bool changed = false;
            _endpointOwner.TryUse(binding, () =>
            {
                var next = new AudioSnapshot(true, Math.Clamp(level, 0f, 1f), muted);
                if (Volatile.Read(ref _current) != next)
                {
                    Volatile.Write(ref _current, next);
                    changed = true;
                }
            });
            if (changed && !Volatile.Read(ref _disposed))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        private void OnDefaultDeviceChanged(EDataFlow flow, ERole role)
        {
            if (flow != EDataFlow.eRender || role != ERole.eConsole) return;
            if (!Volatile.Read(ref _disposed))
            {
                _endpointOwner.Request();
            }
        }

        public void Dispose()
        {
            IMMDeviceEnumerator* enumerator;
            IMMNotificationClient* notificationClient;
            NotificationClientCallback? notificationCallback;

            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                Changed = null;
                enumerator = _enumerator;
                _enumerator = null;
                notificationClient = _notificationClientPtr;
                _notificationClientPtr = null;
                notificationCallback = _notificationCallback;
                _notificationCallback = null;
            }

            notificationCallback?.Detach();
            _endpointOwner.Dispose();
            Volatile.Write(ref _current, AudioSnapshot.Unavailable);

            if (enumerator is not null)
            {
                if (notificationClient is not null)
                {
                    try { enumerator->UnregisterEndpointNotificationCallback(notificationClient); }
                    catch (COMException) { }
                }
                enumerator->Release();
            }

            if (notificationClient is not null) notificationClient->Release();
        }

        private sealed class BoundEndpoint : IDisposable
        {
            private IAudioEndpointVolume* _volume;
            private IAudioEndpointVolumeCallback* _callbackPtr;
            private EndpointVolumeCallback? _callback;
            private int _disposed;

            public BoundEndpoint(
                IAudioEndpointVolume* volume,
                IAudioEndpointVolumeCallback* callbackPtr,
                EndpointVolumeCallback callback,
                AudioSnapshot initialSnapshot)
            {
                _volume = volume;
                _callbackPtr = callbackPtr;
                _callback = callback;
                InitialSnapshot = initialSnapshot;
            }

            public AudioSnapshot InitialSnapshot { get; }

            public IAudioEndpointVolume* AcquireVolume()
            {
                if (Volatile.Read(ref _disposed) != 0 || _volume is null) return null;
                _volume->AddRef();
                return _volume;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

                var callback = _callback;
                _callback = null;
                callback?.Detach();

                var volume = _volume;
                _volume = null;
                var callbackPtr = _callbackPtr;
                _callbackPtr = null;

                if (volume is not null)
                {
                    if (callbackPtr is not null)
                    {
                        try { volume->UnregisterControlChangeNotify(callbackPtr); }
                        catch (COMException) { }
                    }
                    volume->Release();
                }

                if (callbackPtr is not null) callbackPtr->Release();
            }
        }

        private sealed class EndpointVolumeCallback : IAudioEndpointVolumeCallback.Interface
        {
            private Win32AudioService? _owner;
            private BoundEndpoint? _binding;

            public EndpointVolumeCallback(Win32AudioService owner)
            {
                _owner = owner;
            }

            public void Attach(BoundEndpoint binding) => Volatile.Write(ref _binding, binding);

            public void Detach()
            {
                Interlocked.Exchange(ref _owner, null);
                Interlocked.Exchange(ref _binding, null);
            }

            public HRESULT OnNotify(AUDIO_VOLUME_NOTIFICATION_DATA* pNotify)
            {
                var owner = Volatile.Read(ref _owner);
                var binding = Volatile.Read(ref _binding);
                if (owner is not null && binding is not null && pNotify is not null)
                {
                    owner.OnEndpointVolumeNotify(binding, pNotify->fMasterVolume, pNotify->bMuted != 0);
                }
                return default;
            }
        }

        private sealed class NotificationClientCallback : IMMNotificationClient.Interface
        {
            private Win32AudioService? _owner;

            public NotificationClientCallback(Win32AudioService owner)
            {
                _owner = owner;
            }

            public void Detach() => Interlocked.Exchange(ref _owner, null);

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
            private static readonly ComInterfaceEntry* VolumeEntries = CreateVolumeEntries();
            private static readonly ComInterfaceEntry* NotificationEntries = CreateNotificationEntries();

            private static ComInterfaceEntry* CreateVolumeEntries()
            {
                var entries = (ComInterfaceEntry*)RuntimeHelpers.AllocateTypeAssociatedMemory(
                    typeof(AudioComWrappers), sizeof(ComInterfaceEntry));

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

                return entries;
            }

            private static ComInterfaceEntry* CreateNotificationEntries()
            {
                var entries = (ComInterfaceEntry*)RuntimeHelpers.AllocateTypeAssociatedMemory(
                    typeof(AudioComWrappers), sizeof(ComInterfaceEntry));

                var notificationVtbl = (IMMNotificationClient.Vtbl*)RuntimeHelpers.AllocateTypeAssociatedMemory(
                    typeof(AudioComWrappers), sizeof(IMMNotificationClient.Vtbl));
                ComHelpers.PopulateIUnknown<IMMNotificationClient>(
                    (Windows.Win32.System.Com.IUnknown.Vtbl*)notificationVtbl);
                IMMNotificationClient.PopulateVTable(notificationVtbl);
                entries[0] = new ComInterfaceEntry
                {
                    IID = typeof(IMMNotificationClient).GUID,
                    Vtable = (nint)notificationVtbl
                };

                return entries;
            }

            protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
            {
                if (obj is EndpointVolumeCallback)
                {
                    count = 1;
                    return VolumeEntries;
                }
                if (obj is NotificationClientCallback)
                {
                    count = 1;
                    return NotificationEntries;
                }
                count = 0;
                return null;
            }

            protected override object? CreateObject(nint externalComObject, CreateObjectFlags flags) => null;
            protected override void ReleaseObjects(System.Collections.IEnumerable objects) { }
        }
    }
}
