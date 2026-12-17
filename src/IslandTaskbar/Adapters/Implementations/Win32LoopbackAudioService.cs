using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Services;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>
    /// CsWin32 WASAPI loopback audio-level adapter on a dedicated MTA thread (US-023).
    /// Capture runs strictly while active and stops/releases COM objects completely when inactive or disposed.
    /// </summary>
    internal sealed unsafe class Win32LoopbackAudioService : IAudioLevelService
    {
        private const int ErrorNotFoundHResult = unchecked((int)0x80070490);
        private const ushort WaveFormatPcm = 1;
        private const ushort WaveFormatIeeeFloat = 3;
        private const ushort WaveFormatExtensible = 0xFFFE;
        private const long LoopbackBufferDuration100Ns = 1_000_000; // 100 ms
        private static readonly Guid SubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");
        private static readonly Guid SubtypePcm = new("00000001-0000-0010-8000-00aa00389b71");
        private static readonly LoopbackComWrappers ComWrapper = new();

        private readonly object _lifecycleGate = new();
        private readonly object _bandsGate = new();
        private readonly AudioSpectrumAnalyzer _analyzer = new(AudioSpectrumAnalyzer.DefaultBandCount);
        private readonly float[] _publishedBands = new float[AudioSpectrumAnalyzer.DefaultBandCount];

        private ManualResetEventSlim? _stopEvent;
        private Thread? _captureThread;
        private int _rebindRequested;
        private volatile bool _isAvailable;
        private volatile bool _isActive;
        private volatile string? _lastDiagnostic;
        private bool _disposed;

        public int BandCount => _publishedBands.Length;
        public bool IsAvailable => _isAvailable;
        public bool IsActive => _isActive;
        internal string? LastDiagnostic => _lastDiagnostic;
        public event EventHandler? LevelsChanged;

        public void CopyBands(Span<float> destination)
        {
            lock (_bandsGate)
            {
                int count = Math.Min(destination.Length, _publishedBands.Length);
                _publishedBands.AsSpan(0, count).CopyTo(destination);
            }
        }

        public void SetActive(bool active)
        {
            Thread? threadToJoin = null;
            ManualResetEventSlim? stopToDispose = null;

            lock (_lifecycleGate)
            {
                if (_disposed || _isActive == active) return;
                if (active)
                {
                    _isActive = true;
                    Interlocked.Exchange(ref _rebindRequested, 0);
                    var stopEvent = new ManualResetEventSlim(false);
                    _stopEvent = stopEvent;
                    var thread = new Thread(() => CaptureLoop(stopEvent))
                    {
                        IsBackground = true,
                        Name = "IslandTaskbar WASAPI Loopback"
                    };
                    thread.SetApartmentState(ApartmentState.MTA);
                    _captureThread = thread;
                    thread.Start();
                    return;
                }

                _isActive = false;
                stopToDispose = _stopEvent;
                _stopEvent = null;
                threadToJoin = _captureThread;
                _captureThread = null;
                stopToDispose?.Set();
            }

            if (threadToJoin is not null && threadToJoin != Thread.CurrentThread)
            {
                threadToJoin.Join(TimeSpan.FromSeconds(2));
            }
            stopToDispose?.Dispose();

            _analyzer.Reset();
            ClearPublishedBands(notify: true);
        }

        public void Dispose()
        {
            Thread? threadToJoin;
            ManualResetEventSlim? stopToDispose;

            lock (_lifecycleGate)
            {
                if (_disposed) return;
                _disposed = true;
                _isActive = false;
                LevelsChanged = null;
                stopToDispose = _stopEvent;
                _stopEvent = null;
                threadToJoin = _captureThread;
                _captureThread = null;
                stopToDispose?.Set();
            }

            if (threadToJoin is not null && threadToJoin != Thread.CurrentThread)
            {
                threadToJoin.Join(TimeSpan.FromSeconds(2));
            }
            stopToDispose?.Dispose();
            _analyzer.Reset();
            ClearPublishedBands(notify: false);
            _isAvailable = false;
        }

        private void OnDefaultDeviceChanged(EDataFlow flow, ERole role)
        {
            if (flow != EDataFlow.eRender || role != ERole.eConsole) return;
            Interlocked.Exchange(ref _rebindRequested, 1);
        }

        private void CaptureLoop(ManualResetEventSlim stopEvent)
        {
            bool uninitializeCom = PInvoke.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED).Succeeded;
            IMMDeviceEnumerator* enumerator = null;
            IMMNotificationClient* notificationClient = null;
            NotificationClientCallback? notificationCallback = null;
            nint unknown = 0;

            try
            {
                HRESULT hr = MMDeviceEnumerator.CreateInstance(out enumerator);
                if (hr.Failed || enumerator is null)
                {
                    _lastDiagnostic = $"CreateInstance failed: 0x{hr.Value:X8}";
                    _isAvailable = false;
                    return;
                }

                notificationCallback = new NotificationClientCallback(this);
                unknown = ComWrapper.GetOrCreateComInterfaceForObject(notificationCallback, CreateComInterfaceFlags.None);
                Guid mmIid = typeof(IMMNotificationClient).GUID;
                if (Marshal.QueryInterface(unknown, in mmIid, out nint mmPtr) == 0)
                {
                    notificationClient = (IMMNotificationClient*)mmPtr;
                    try { enumerator->RegisterEndpointNotificationCallback(notificationClient); }
                    catch (COMException error)
                    {
                        Debug.WriteLine($"Loopback notification registration failed (0x{error.HResult:X8}).");
                        notificationClient->Release();
                        notificationClient = null;
                    }
                }
                if (unknown != 0)
                {
                    Marshal.Release(unknown);
                    unknown = 0;
                }

                while (!stopEvent.IsSet && _isActive && !_disposed)
                {
                    Interlocked.Exchange(ref _rebindRequested, 0);
                    RunEndpointSession(enumerator, stopEvent);
                    if (!stopEvent.IsSet && _isActive && !_disposed)
                    {
                        stopEvent.Wait(200);
                    }
                }
            }
            catch (Exception error) when (error is COMException or NotSupportedException or InvalidCastException)
            {
                _lastDiagnostic = $"Outer {error.GetType().Name} 0x{error.HResult:X8}: {error.Message}";
                Debug.WriteLine($"WASAPI loopback capture unavailable: {error.GetType().Name} (0x{error.HResult:X8}).");
                _isAvailable = false;
            }
            finally
            {
                if (unknown != 0) Marshal.Release(unknown);
                notificationCallback?.Detach();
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
                if (uninitializeCom) PInvoke.CoUninitialize();
            }
        }

        private void RunEndpointSession(IMMDeviceEnumerator* enumerator, ManualResetEventSlim stopEvent)
        {
            IMMDevice* device = null;
            IAudioClient* audioClient = null;
            IAudioCaptureClient* captureClient = null;
            WAVEFORMATEX* mixFormat = null;
            bool started = false;

            try
            {
                enumerator->GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, &device);
                if (device is null)
                {
                    _isAvailable = false;
                    DecayOnSilence();
                    return;
                }

                Guid audioClientIid = typeof(IAudioClient).GUID;
                void* rawClient = null;
                device->Activate(&audioClientIid, CLSCTX.CLSCTX_INPROC_SERVER, null, &rawClient);
                audioClient = (IAudioClient*)rawClient;
                if (audioClient is null)
                {
                    _isAvailable = false;
                    return;
                }

                audioClient->GetMixFormat(&mixFormat);
                if (mixFormat is null || !TryClassifyFormat(mixFormat, out SampleKind sampleKind, out int channels, out int sampleRate))
                {
                    _lastDiagnostic = mixFormat is null
                        ? "GetMixFormat returned null"
                        : $"Unsupported mix format: tag=0x{mixFormat->wFormatTag:X4}, ch={mixFormat->nChannels}, rate={mixFormat->nSamplesPerSec}, bits={mixFormat->wBitsPerSample}, cbSize={mixFormat->cbSize}";
                    _isAvailable = false;
                    return;
                }

                audioClient->Initialize(
                    AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED,
                    PInvoke.AUDCLNT_STREAMFLAGS_LOOPBACK,
                    LoopbackBufferDuration100Ns,
                    0,
                    mixFormat,
                    null);

                Guid captureIid = typeof(IAudioCaptureClient).GUID;
                void* rawCapture = null;
                audioClient->GetService(&captureIid, &rawCapture);
                captureClient = (IAudioCaptureClient*)rawCapture;
                if (captureClient is null)
                {
                    _isAvailable = false;
                    return;
                }

                audioClient->Start();
                started = true;
                _isAvailable = true;

                while (!stopEvent.IsSet && _isActive && !_disposed && Volatile.Read(ref _rebindRequested) == 0)
                {
                    uint packetFrames = 0;
                    captureClient->GetNextPacketSize(&packetFrames);
                    bool anyPacket = false;
                    bool changed = false;

                    while (packetFrames > 0 && !stopEvent.IsSet && _isActive && !_disposed)
                    {
                        anyPacket = true;
                        byte* data = null;
                        uint framesAvailable = 0;
                        uint flags = 0;
                        ulong devicePosition = 0;
                        ulong qpcPosition = 0;

                        captureClient->GetBuffer(&data, &framesAvailable, &flags, &devicePosition, &qpcPosition);
                        try
                        {
                            bool isSilent = (flags & (uint)_AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_SILENT) != 0 || data is null;
                            if (isSilent || framesAvailable == 0)
                            {
                                changed |= _analyzer.ProcessSilence((int)framesAvailable, sampleRate);
                            }
                            else if (sampleKind == SampleKind.Float32)
                            {
                                int sampleCount = checked((int)framesAvailable * channels);
                                changed |= _analyzer.ProcessFloat32(new ReadOnlySpan<float>(data, sampleCount), channels, sampleRate);
                            }
                            else if (sampleKind == SampleKind.Pcm16)
                            {
                                int sampleCount = checked((int)framesAvailable * channels);
                                changed |= _analyzer.ProcessPcm16(new ReadOnlySpan<short>(data, sampleCount), channels, sampleRate);
                            }
                        }
                        finally
                        {
                            captureClient->ReleaseBuffer(framesAvailable);
                        }

                        captureClient->GetNextPacketSize(&packetFrames);
                    }

                    if (!anyPacket)
                    {
                        changed = _analyzer.StepDecay();
                    }

                    if (changed)
                    {
                        PublishAnalyzerBands();
                    }

                    stopEvent.Wait(16);
                }
            }
            catch (COMException error) when (error.HResult == ErrorNotFoundHResult)
            {
                _lastDiagnostic = "No default render endpoint (E_NOTFOUND)";
                _isAvailable = false;
                DecayOnSilence();
            }
            catch (COMException error)
            {
                _lastDiagnostic = $"COMException 0x{error.HResult:X8}: {error.Message}";
                Debug.WriteLine($"WASAPI loopback stream interrupted (0x{error.HResult:X8}); rebinding.");
                DecayOnSilence();
            }
            finally
            {
                if (started && audioClient is not null)
                {
                    try { audioClient->Stop(); }
                    catch (COMException) { }
                }
                if (captureClient is not null) captureClient->Release();
                if (audioClient is not null) audioClient->Release();
                if (mixFormat is not null) PInvoke.CoTaskMemFree(mixFormat);
                if (device is not null) device->Release();
            }
        }

        private static bool TryClassifyFormat(WAVEFORMATEX* format, out SampleKind kind, out int channels, out int sampleRate)
        {
            kind = SampleKind.Unsupported;
            channels = format->nChannels;
            sampleRate = (int)format->nSamplesPerSec;
            if (channels <= 0 || sampleRate <= 0) return false;

            if (format->wFormatTag == WaveFormatIeeeFloat && format->wBitsPerSample == 32)
            {
                kind = SampleKind.Float32;
                return true;
            }
            if (format->wFormatTag == WaveFormatPcm && format->wBitsPerSample == 16)
            {
                kind = SampleKind.Pcm16;
                return true;
            }
            if (format->wFormatTag == WaveFormatExtensible && format->cbSize >= 22)
            {
                var extensible = (WAVEFORMATEXTENSIBLE*)format;
                if (extensible->SubFormat == SubtypeIeeeFloat && format->wBitsPerSample == 32)
                {
                    kind = SampleKind.Float32;
                    return true;
                }
                if (extensible->SubFormat == SubtypePcm && format->wBitsPerSample == 16)
                {
                    kind = SampleKind.Pcm16;
                    return true;
                }
            }
            return false;
        }

        private void DecayOnSilence()
        {
            if (_analyzer.StepDecay())
            {
                PublishAnalyzerBands();
            }
        }

        private void PublishAnalyzerBands()
        {
            lock (_bandsGate)
            {
                _analyzer.CopyBands(_publishedBands);
            }
            if (!_disposed && _isActive)
            {
                LevelsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private void ClearPublishedBands(bool notify)
        {
            bool hadNonZero = false;
            lock (_bandsGate)
            {
                for (int i = 0; i < _publishedBands.Length; i++)
                {
                    if (_publishedBands[i] != 0f)
                    {
                        _publishedBands[i] = 0f;
                        hadNonZero = true;
                    }
                }
            }
            if (notify && hadNonZero && !_disposed)
            {
                LevelsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private enum SampleKind { Unsupported, Float32, Pcm16 }

        private sealed class NotificationClientCallback : IMMNotificationClient.Interface
        {
            private Win32LoopbackAudioService? _owner;

            public NotificationClientCallback(Win32LoopbackAudioService owner) => _owner = owner;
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

        private sealed class LoopbackComWrappers : ComWrappers
        {
            private static readonly ComInterfaceEntry* NotificationEntries = CreateNotificationEntries();

            private static ComInterfaceEntry* CreateNotificationEntries()
            {
                var entries = (ComInterfaceEntry*)RuntimeHelpers.AllocateTypeAssociatedMemory(
                    typeof(LoopbackComWrappers), sizeof(ComInterfaceEntry));

                var vtbl = (IMMNotificationClient.Vtbl*)RuntimeHelpers.AllocateTypeAssociatedMemory(
                    typeof(LoopbackComWrappers), sizeof(IMMNotificationClient.Vtbl));
                ComHelpers.PopulateIUnknown<IMMNotificationClient>(
                    (Windows.Win32.System.Com.IUnknown.Vtbl*)vtbl);
                IMMNotificationClient.PopulateVTable(vtbl);
                entries[0] = new ComInterfaceEntry
                {
                    IID = typeof(IMMNotificationClient).GUID,
                    Vtable = (nint)vtbl
                };
                return entries;
            }

            protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
            {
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
