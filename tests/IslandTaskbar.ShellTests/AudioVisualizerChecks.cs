using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Persistence;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

static class AudioVisualizerChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        // 1. AudioSpectrumAnalyzer FFT accuracy, quiet-signal responsiveness, PCM16 support, NaN safety, and silence decay.
        var analyzer = new AudioSpectrumAnalyzer();
        float[] bands = new float[analyzer.BandCount];
        check(analyzer.BandCount == 11, "spectrum analyzer exposes 11 bands");

        analyzer.ProcessSilence(512, 48000);
        analyzer.CopyBands(bands);
        check(bands.All(v => v == 0f), "silence produces zero levels across all 11 bands");

        // Low-frequency 220 Hz stereo float32 sine wave.
        float[] lowTone = GenerateStereoFloatSine(220f, 48000, 1024, 0.5f);
        bool lowChanged = analyzer.ProcessFloat32(lowTone, 2, 48000);
        analyzer.CopyBands(bands);
        float lowBandEnergy = bands.Take(4).Max();
        float highBandLeak = bands.Skip(8).Max();
        check(lowChanged && lowBandEnergy > 0.4f && lowBandEnergy > highBandLeak + 0.25f,
            "220 Hz float32 tone concentrates energy in lower bands");

        // High-frequency 4000 Hz stereo float32 sine wave.
        analyzer.Reset();
        float[] highTone = GenerateStereoFloatSine(4000f, 48000, 1024, 0.5f);
        analyzer.ProcessFloat32(highTone, 2, 48000);
        analyzer.CopyBands(bands);
        float highBandEnergy = bands.Skip(7).Max();
        float lowBandLeak = bands.Take(3).Max();
        check(highBandEnergy > 0.4f && highBandEnergy > lowBandLeak + 0.25f,
            "4000 Hz float32 tone concentrates energy in upper bands");

        // 16-bit PCM 880 Hz mid-band sine wave.
        analyzer.Reset();
        short[] pcmMid = GenerateStereoPcm16Sine(880f, 48000, 1024, 16000);
        analyzer.ProcessPcm16(pcmMid, 2, 48000);
        analyzer.CopyBands(bands);
        check(bands.Skip(3).Take(5).Max() > 0.35f,
            "16-bit PCM 880 Hz tone drives mid-frequency bands");

        // Quiet playback (~ -50 dBFS, matching BrowserFixture 0.04 volume).
        analyzer.Reset();
        float[] quietTone = GenerateStereoFloatSine(440f, 48000, 1024, 0.003f);
        analyzer.ProcessFloat32(quietTone, 2, 48000);
        analyzer.CopyBands(bands);
        check(bands.Max() > 0.05f,
            "quiet -50 dBFS playback remains visibly responsive within -62..0 dBFS range");

        // NaN / Infinity safety.
        float[] corrupt = new float[1024];
        corrupt[0] = float.NaN;
        corrupt[1] = float.PositiveInfinity;
        corrupt[2] = float.NegativeInfinity;
        analyzer.ProcessFloat32(corrupt, 2, 48000);
        analyzer.CopyBands(bands);
        check(bands.All(v => float.IsFinite(v) && v >= 0f && v <= 1f),
            "non-finite audio samples are sanitized without NaN band outputs");

        // Monotonic silence decay back to exact 0.0 idle rest.
        analyzer.Reset();
        analyzer.ProcessFloat32(lowTone, 2, 48000);
        analyzer.CopyBands(bands);
        float peakBeforeSilence = bands.Max();
        float prevPeak = peakBeforeSilence;
        bool monotonic = true;
        for (int step = 0; step < 30; step++)
        {
            analyzer.ProcessSilence(512, 48000);
            analyzer.CopyBands(bands);
            float currentPeak = bands.Max();
            if (currentPeak > prevPeak + 1e-6f) monotonic = false;
            prevPeak = currentPeak;
        }
        check(monotonic && bands.All(v => v == 0f),
            "silence packets decay bands monotonically to exact 0.0 idle rest");

        // 2. AudioVisualizerService privacy & lifecycle gating.
        var adapter = new FakeAudioLevelService();
        int levelEvents = 0, stateEvents = 0;
        using (var visualizer = new AudioVisualizerService(adapter, initiallyEnabled: true))
        {
            visualizer.LevelsChanged += (_, _) => levelEvents++;
            visualizer.StateChanged += (_, _) => stateEvents++;

            check(!visualizer.IsCapturing && !adapter.IsActive && adapter.StartCalls == 0,
                "visualizer never starts loopback capture while Music Mode is inactive");

            visualizer.SetSurfaceActive(true);
            check(visualizer.IsCapturing && adapter.IsActive && adapter.StartCalls == 1,
                "visualizer activates loopback capture when enabled and Music Mode is visible");

            adapter.Publish(new float[] { 0.8f, 0.5f, 0.3f, 0.1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f });
            visualizer.CopyLevels(bands);
            check(levelEvents == 1 && MathF.Abs(bands[0] - 0.8f) < 1e-5f,
                "visualizer propagates real-time adapter band levels while capturing");

            visualizer.SetSurfaceActive(false);
            visualizer.CopyLevels(bands);
            check(!visualizer.IsCapturing && !adapter.IsActive && adapter.StopCalls == 1 && bands.All(v => v == 0f),
                "collapsing Music Mode stops loopback capture immediately and resets bands to idle");

            int eventsWhileInactive = levelEvents;
            adapter.Publish(new float[] { 0.9f, 0.9f, 0.9f, 0.9f, 0f, 0f, 0f, 0f, 0f, 0f, 0f });
            visualizer.CopyLevels(bands);
            check(levelEvents == eventsWhileInactive && bands.All(v => v == 0f),
                "stale adapter updates are ignored while capture is inactive");

            visualizer.SetSurfaceActive(true);
            visualizer.SetEnabled(false);
            check(!visualizer.IsCapturing && !adapter.IsActive && !visualizer.IsEnabled && adapter.StopCalls == 2,
                "disabling audio-reactive waveform stops loopback capture even while Music Mode is open");

            visualizer.SetEnabled(true);
            check(visualizer.IsCapturing && adapter.IsActive && adapter.StartCalls == 3,
                "re-enabling audio-reactive waveform resumes loopback capture when Music Mode is visible");
        }
        check(adapter.Disposed && !adapter.IsActive,
            "disposing AudioVisualizerService stops capture and disposes the loopback adapter");

        // 3. Settings persistence for optional visualization.audioReactiveWaveform.
        string root = Path.Combine(Path.GetTempPath(), "IslandTaskbar.VisualizerSettingsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new SettingsFileService(root);
            string path = Path.Combine(root, "settings.json");

            await File.WriteAllTextAsync(path, "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":true},\"firstRun\":{\"completed\":true}}");
            var legacy = store.Load();
            check(legacy.CanWrite && legacy.Settings.AudioReactiveWaveform && legacy.Settings.LaunchOnLogin && legacy.Settings.FirstRunCompleted,
                "legacy v1 settings without visualization object default audioReactiveWaveform to true");

            var startup = new FakeStartup();
            var vm = new SettingsViewModel(new SettingsService(store, startup));
            await vm.InitializeAsync();
            check(vm.AudioReactiveWaveform && vm.CanChangeWaveform,
                "SettingsViewModel loads default-enabled audioReactiveWaveform");

            await vm.SetAudioReactiveWaveformAsync(false);
            check(!vm.AudioReactiveWaveform, "disabling waveform updates SettingsViewModel");
            var reloaded = store.Load();
            check(!reloaded.Settings.AudioReactiveWaveform && reloaded.Settings.FirstRunCompleted,
                "saving waveform preference persists false and preserves firstRun.completed");

            string[] invalidVis =
            {
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"visualization\":{\"audioReactiveWaveform\":\"yes\"}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"visualization\":{\"audioReactiveWaveform\":true,\"extra\":1}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"visualization\":{}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"visualization\":null}"
            };
            foreach (string bad in invalidVis)
            {
                await File.WriteAllTextAsync(path, bad);
                var loadedBad = store.Load();
                check(!loadedBad.CanWrite && await File.ReadAllTextAsync(path) == bad,
                    "invalid visualization settings stay read-only and byte-preserved: " + Array.IndexOf(invalidVis, bad));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static float[] GenerateStereoFloatSine(float freqHz, int sampleRate, int frames, float amplitude)
    {
        float[] samples = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float s = amplitude * MathF.Sin(2f * MathF.PI * freqHz * i / sampleRate);
            samples[i * 2] = s;
            samples[i * 2 + 1] = s;
        }
        return samples;
    }

    private static short[] GenerateStereoPcm16Sine(float freqHz, int sampleRate, int frames, short amplitude)
    {
        short[] samples = new short[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            short s = (short)Math.Round(amplitude * Math.Sin(2.0 * Math.PI * freqHz * i / sampleRate));
            samples[i * 2] = s;
            samples[i * 2 + 1] = s;
        }
        return samples;
    }

    private sealed class FakeAudioLevelService : IAudioLevelService
    {
        private readonly float[] _bands = new float[AudioSpectrumAnalyzer.DefaultBandCount];
        public int BandCount => _bands.Length;
        public bool IsAvailable => true;
        public bool IsActive { get; private set; }
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public bool Disposed { get; private set; }
        public event EventHandler? LevelsChanged;

        public void CopyBands(Span<float> destination) => _bands.AsSpan(0, Math.Min(destination.Length, _bands.Length)).CopyTo(destination);

        public void SetActive(bool active)
        {
            if (IsActive == active) return;
            IsActive = active;
            if (active) StartCalls++; else StopCalls++;
        }

        internal void Publish(float[] levels)
        {
            levels.AsSpan(0, Math.Min(levels.Length, _bands.Length)).CopyTo(_bands);
            LevelsChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            Disposed = true;
            IsActive = false;
        }
    }

    private sealed class FakeStartup : IStartupRegistration
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) { }
    }
}
