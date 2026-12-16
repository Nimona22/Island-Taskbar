using System;
using System.Collections.Generic;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

internal static class AudioChecks
{
    internal static void Run(Action<bool, string> check)
    {
        AudioEndpointOwnershipChecks.Run(check);
        var adapter = new FakeAudioService(new AudioSnapshot(true, 0.45f, false));
        var service = new AudioService(adapter);
        var queue = new Queue<Action>();
        var state = new AudioViewModel(service, queue.Enqueue);
        var properties = new List<string?>();
        state.PropertyChanged += (_, e) => properties.Add(e.PropertyName);

        check(state.IsAvailable && !state.IsMuted && state.VolumePercent == 45 &&
            state.VolumeText == "45%" && state.MuteGlyph == "\uE994" &&
            state.AccessibleName == "Volume 45%" && state.MuteAccessibleName == "Mute audio",
            "audio view model exposes initial formatted accessible snapshot");

        // Clamping on SetVolumePercent
        state.SetVolumePercent(-25);
        check(adapter.SetVolumeCalls == 1 && adapter.LastScalar == 0f, "negative volume percent clamps to 0.0");
        Drain(queue);
        check(state.VolumePercent == 0 && state.VolumeText == "0%" && state.MuteGlyph == "\uE992",
            "0% volume updates text and zero-bar glyph");

        state.SetVolumePercent(145);
        check(adapter.SetVolumeCalls == 2 && adapter.LastScalar == 1f, "volume percent above 100 clamps to 1.0");
        Drain(queue);
        check(state.VolumePercent == 100 && state.VolumeText == "100%" && state.MuteGlyph == "\uE995",
            "100% volume updates text and full-bar glyph");

        int beforeNan = adapter.SetVolumeCalls;
        state.SetVolumePercent(double.NaN);
        check(adapter.SetVolumeCalls == beforeNan, "NaN volume percent is ignored");

        // Mute / unmute
        state.SetVolumePercent(45);
        Drain(queue);
        properties.Clear();
        state.ToggleMute();
        check(adapter.ToggleMuteCalls == 1 && queue.Count == 1, "toggle mute forwards to adapter and queues UI update");
        Drain(queue);
        check(state.IsMuted && state.VolumeText == "Muted" && state.MuteGlyph == "\uE74F" &&
            state.AccessibleName == "Volume muted, 45%" && state.MuteAccessibleName == "Unmute audio",
            "muted state preserves percentage in accessible name and shows Muted label");

        state.ToggleMute();
        Drain(queue);
        check(!state.IsMuted && state.VolumeText == "45%" && state.MuteGlyph == "\uE994" &&
            state.MuteAccessibleName == "Mute audio",
            "unmuting restores percentage text and active volume glyph");

        // Loop suppression during OS callback PropertyChanged
        int volumeCallsBeforeEcho = adapter.SetVolumeCalls;
        bool echoAttempted = false;
        void EchoHandler(object? _, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AudioViewModel.VolumePercent))
            {
                echoAttempted = true;
                state.SetVolumePercent(state.VolumePercent);
            }
        }
        state.PropertyChanged += EchoHandler;
        adapter.PushExternal(new AudioSnapshot(true, 0.72f, false));
        Drain(queue);
        state.PropertyChanged -= EchoHandler;
        check(echoAttempted && state.VolumePercent == 72 && adapter.SetVolumeCalls == volumeCallsBeforeEcho,
            "slider ValueChanged echo during OS callback notification does not loop back to adapter");

        state.SetVolumePercent(72);
        check(adapter.SetVolumeCalls == volumeCallsBeforeEcho,
            "redundant SetVolumePercent matching current snapshot is suppressed");

        // Stale queued notification reads newest snapshot without regression
        adapter.PushExternal(new AudioSnapshot(true, 0.25f, false));
        adapter.PushExternal(new AudioSnapshot(true, 0.60f, false));
        queue.Dequeue()();
        check(state.VolumePercent == 60, "oldest queued audio notification reads newest service snapshot");
        Drain(queue);
        check(state.VolumePercent == 60, "remaining queued notifications cannot regress audio state");

        // Clamping on external OS snapshot
        adapter.PushExternal(new AudioSnapshot(true, 1.5f, false));
        Drain(queue);
        check(state.VolumePercent == 100 && state.VolumeText == "100%", "external scalar > 1.0 is clamped to 100%");
        adapter.PushExternal(new AudioSnapshot(true, -0.3f, false));
        Drain(queue);
        check(state.VolumePercent == 0 && state.VolumeText == "0%", "external scalar < 0.0 is clamped to 0%");

        // Unavailable device handling
        adapter.PushExternal(AudioSnapshot.Unavailable);
        Drain(queue);
        check(!state.IsAvailable && !state.IsMuted && state.VolumePercent == 0 &&
            state.VolumeText == "Unavailable" && state.MuteGlyph == "\uE74F" &&
            state.AccessibleName == "Volume unavailable" && state.MuteAccessibleName == "Volume unavailable",
            "missing/disabled audio device transitions cleanly to Unavailable");
        int callsWhileUnavailable = adapter.SetVolumeCalls + adapter.ToggleMuteCalls;
        state.SetVolumePercent(50);
        state.ToggleMute();
        check(adapter.SetVolumeCalls + adapter.ToggleMuteCalls == callsWhileUnavailable,
            "controls do not dispatch to adapter when audio device is unavailable");

        // Recovery when device returns
        adapter.PushExternal(new AudioSnapshot(true, 0.30f, false));
        Drain(queue);
        check(state.IsAvailable && state.VolumePercent == 30 && state.VolumeText == "30%" && state.MuteGlyph == "\uE993",
            "audio view model recovers when a default endpoint becomes available");

        // Disposal
        properties.Clear();
        adapter.PushExternal(new AudioSnapshot(true, 0.50f, false));
        state.Dispose();
        state.Dispose();
        Drain(queue);
        adapter.PushExternal(new AudioSnapshot(true, 0.90f, true));
        state.SetVolumePercent(10);
        state.ToggleMute();
        check(adapter.Disposed && properties.Count == 0 && state.VolumePercent == 30,
            "idempotent disposal disposes adapter and ignores late queued or user calls");

        CheckUnavailableStart(check);
        CheckReentrantDisposal(check);
    }

    private static void CheckUnavailableStart(Action<bool, string> check)
    {
        var adapter = new FakeAudioService(AudioSnapshot.Unavailable);
        using var service = new AudioService(adapter);
        var queue = new Queue<Action>();
        using var state = new AudioViewModel(service, queue.Enqueue);
        check(!state.IsAvailable && state.VolumeText == "Unavailable" && state.VolumePercent == 0,
            "audio view model starts cleanly when no audio endpoint is available");
    }

    private static void CheckReentrantDisposal(Action<bool, string> check)
    {
        var adapter = new FakeAudioService(new AudioSnapshot(true, 0.40f, false));
        var service = new AudioService(adapter);
        var state = new AudioViewModel(service, action => action());
        int notifications = 0;
        state.PropertyChanged += (_, _) =>
        {
            notifications++;
            state.Dispose();
        };
        adapter.PushExternal(new AudioSnapshot(true, 0.80f, true));
        check(notifications == 1 && adapter.Disposed,
            "disposal inside an audio property notification suppresses remaining notifications without deadlock");
    }

    private static void Drain(Queue<Action> queue)
    {
        while (queue.TryDequeue(out var callback)) callback();
    }

    private sealed class FakeAudioService : IAudioService
    {
        private AudioSnapshot _current;

        public FakeAudioService(AudioSnapshot initial)
        {
            _current = initial;
        }

        public AudioSnapshot Current => _current;
        public int SetVolumeCalls { get; private set; }
        public int ToggleMuteCalls { get; private set; }
        public float LastScalar { get; private set; }
        public bool Disposed { get; private set; }

        public event EventHandler? Changed;

        public void SetVolumeScalar(float scalar)
        {
            SetVolumeCalls++;
            LastScalar = scalar;
            _current = _current with { VolumeScalar = scalar };
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void SetMute(bool muted)
        {
            _current = _current with { IsMuted = muted };
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void ToggleMute()
        {
            ToggleMuteCalls++;
            _current = _current with { IsMuted = !_current.IsMuted };
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void PushExternal(AudioSnapshot snapshot)
        {
            _current = snapshot;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            Disposed = true;
            Changed = null;
        }
    }
}
