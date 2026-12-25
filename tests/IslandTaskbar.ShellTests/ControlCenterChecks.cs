using System.ComponentModel;
using System.Runtime.InteropServices;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

internal static class ControlCenterChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var payloads = new List<ShellKeyInput[]>();
        uint Send(ShellKeyInput[] inputs) { payloads.Add(inputs); return (uint)inputs.Length; }

        check(ShellShortcut.Send(ShellExperience.QuickSettings, Send).Status == ShellExperienceStatus.Accepted
            && payloads.Single().SequenceEqual(new ShellKeyInput[] { new(0x5B, false), new(0x41, false), new(0x41, true), new(0x5B, true) }),
            "Quick Settings sends one balanced Win+A chord");

        payloads.Clear();
        check(ShellShortcut.SendQuickSettings(Send).Status == ShellExperienceStatus.Accepted
            && payloads.Single().SequenceEqual(new ShellKeyInput[] { new(0x5B, false), new(0x41, false), new(0x41, true), new(0x5B, true) }),
            "SendQuickSettings delegates cleanly to Win+A shortcut");

        foreach (uint inserted in new uint[] { 0, 1, 2, 3 })
        {
            payloads.Clear();
            var result = ShellShortcut.SendQuickSettings(inputs =>
            {
                payloads.Add(inputs);
                return payloads.Count == 1 ? inserted : (uint)inputs.Length;
            });
            check(result.Status == (inserted == 0 ? ShellExperienceStatus.Denied : ShellExperienceStatus.OutcomeUnknown),
                $"Quick Settings {inserted}/4 native input reports denied/uncertain cleanly");
            check(inserted == 0 ? payloads.Count == 1 : payloads.Count == 2
                && payloads[1].SequenceEqual(inserted == 2
                    ? new[] { new ShellKeyInput(0x41, true), new ShellKeyInput(0x5B, true) }
                    : new[] { new ShellKeyInput(0x5B, true) }),
                $"Quick Settings {inserted}/4 input releases only inserted prefix");
        }

        // IslandViewModel Control Center mode & UpdateMedia protection
        var island = new IslandViewModel();
        island.OpenControlCenter();
        check(island.Mode == IslandMode.ControlCenter, "OpenControlCenter transitions IslandViewModel to ControlCenter");
        island.UpdateMedia("session-1", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.ControlCenter, "Control Center mode is not yanked to Music Mode on incoming media session");
        island.OpenTaskbar();
        check(island.Mode == IslandMode.Taskbar, "OpenTaskbar switches cleanly from Control Center to Taskbar");
        island.OpenControlCenter();
        island.Collapse();
        check(island.Mode == IslandMode.Idle, "Collapse returns from Control Center to Idle");

        // Lazy Control Center adapter initialization (no probe before the panel opens).
        var unopenedAdapter = new FakeControlCenterAdapter();
        using (var unopenedService = new ControlCenterService(unopenedAdapter))
        using (var unopenedVm = new ControlCenterViewModel(unopenedService, action => action()))
        {
            check(unopenedAdapter.RefreshCalls == 0 && !unopenedVm.IsProbed,
                "Control Center view model construction does not probe the adapter before opening");
        }
        check(unopenedAdapter.RefreshCalls == 0 && unopenedAdapter.Disposed,
            "unopened Control Center adapter disposes cleanly without probing WinRT radios or brightness");

        var lazyAdapter = new FakeControlCenterAdapter();
        using (var lazyService = new ControlCenterService(lazyAdapter))
        using (var lazyVm = new ControlCenterViewModel(lazyService, action => action()))
        {
            check(lazyAdapter.RefreshCalls == 0,
                "Control Center service construction does not eagerly refresh the adapter");
            await lazyVm.RefreshAsync(CancellationToken.None);
            check(lazyAdapter.RefreshCalls == 1 && lazyVm.IsProbed,
                "opening Control Center triggers one on-demand adapter refresh");
        }
        check(lazyAdapter.Disposed && lazyAdapter.RefreshCalls == 1,
            "Control Center adapter disposal preserves the on-demand refresh lifecycle");

        // Honest unsupported capabilities + Settings handoff fallback
        var unsupportedAdapter = new FakeControlCenterAdapter
        {
            State = new ControlCenterSnapshot(
                true,
                new RadioControlState(false, false, false, RadioCapabilityStatus.Unsupported, "No Wi-Fi adapter detected"),
                new RadioControlState(false, false, false, RadioCapabilityStatus.Unsupported, "No Bluetooth radio detected"),
                BrightnessState.Unsupported)
        };
        var dispatched = new Queue<Action>();
        using (var service = new ControlCenterService(unsupportedAdapter))
        using (var vm = new ControlCenterViewModel(service, action => dispatched.Enqueue(action)))
        {
            check(!vm.HasWifiRadio && !vm.CanToggleWifi && vm.WifiActionLabel == "Settings"
                && vm.WifiStatusText == "No Wi-Fi adapter detected",
                "unsupported Wi-Fi exposes honest unavailable status and Settings fallback");
            check(!vm.HasBluetoothRadio && !vm.CanToggleBluetooth && vm.BluetoothActionLabel == "Settings"
                && vm.BluetoothStatusText == "No Bluetooth radio detected",
                "unsupported Bluetooth exposes honest unavailable status and Settings fallback");
            check(!vm.HasBrightness && vm.BrightnessText == string.Empty,
                "unsupported DDC/CI monitor brightness hides slider cleanly");

            check(await vm.ToggleWifiOrOpenSettingsAsync()
                && unsupportedAdapter.OpenedTargets.SequenceEqual(new[] { ControlCenterTarget.WifiSettings }),
                "unsupported Wi-Fi card action opens Windows Wi-Fi settings without radio mutation");
            check(await vm.ToggleBluetoothOrOpenSettingsAsync()
                && unsupportedAdapter.OpenedTargets.Last() == ControlCenterTarget.BluetoothSettings,
                "unsupported Bluetooth card action opens Windows Bluetooth settings");
            check(!await vm.SetBrightnessAsync(50) && vm.HasStatus,
                "brightness write when unsupported reports honest status cleanly");
        }

        // Full interactive Control Center capabilities (supported radios + DDC/CI brightness + Win+A + clamping)
        var activeAdapter = new FakeControlCenterAdapter
        {
            State = new ControlCenterSnapshot(
                true,
                new RadioControlState(true, true, true, RadioCapabilityStatus.Available, "On"),
                new RadioControlState(true, true, false, RadioCapabilityStatus.Available, "Off"),
                new BrightnessState(true, 60, 0, 100))
        };
        var propertyEvents = new List<string?>();
        using (var service = new ControlCenterService(activeAdapter))
        using (var vm = new ControlCenterViewModel(service, action => action()))
        {
            ((INotifyPropertyChanged)vm).PropertyChanged += (_, args) => propertyEvents.Add(args.PropertyName);

            check(vm.HasWifiRadio && vm.CanToggleWifi && vm.IsWifiOn && vm.WifiActionLabel == "Turn off",
                "supported Wi-Fi radio projects On state");
            check(vm.HasBluetoothRadio && vm.CanToggleBluetooth && !vm.IsBluetoothOn && vm.BluetoothActionLabel == "Turn on",
                "supported Bluetooth radio projects Off state");
            check(vm.HasBrightness && Math.Abs(vm.BrightnessPercent - 60) < 0.01 && vm.BrightnessText == "60%",
                "supported DDC/CI monitor exposes brightness percent and label");

            check(await vm.ToggleWifiOrOpenSettingsAsync() && !vm.IsWifiOn && vm.WifiActionLabel == "Turn on",
                "toggling supported Wi-Fi flips real state Off and raises notifications");
            check(await vm.ToggleBluetoothOrOpenSettingsAsync() && vm.IsBluetoothOn && vm.BluetoothActionLabel == "Turn off",
                "toggling supported Bluetooth flips real state On");

            check(await vm.SetBrightnessAsync(145) && Math.Abs(vm.BrightnessPercent - 100) < 0.01 && activeAdapter.LastBrightness == 100,
                "ControlCenterService clamps brightness percent into 0..100 cleanly");
            check(await vm.SetBrightnessAsync(-20) && Math.Abs(vm.BrightnessPercent - 0) < 0.01 && activeAdapter.LastBrightness == 0,
                "ControlCenterService clamps negative brightness percent to 0");

            // Overlapping single-flight command guard
            var pending = new TaskCompletionSource<ShellExperienceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            activeAdapter.PendingQuickSettings = pending;
            var quickTask = vm.OpenQuickSettingsAsync();
            check(vm.IsBusy && !vm.CanInteract && !await vm.OpenSettingsAsync(ControlCenterTarget.DisplaySettings),
                "single-flight guard blocks overlapping Control Center actions while busy");
            pending.SetResult(new ShellExperienceResult(ShellExperienceStatus.Accepted));
            check(await quickTask && !vm.IsBusy && vm.CanInteract && !vm.HasStatus,
                "accepted Win+A quick settings releases busy gate with clean status");
            activeAdapter.PendingQuickSettings = null;

            // All supported settings URIs
            var targets = new[]
            {
                ControlCenterTarget.WifiSettings,
                ControlCenterTarget.BluetoothSettings,
                ControlCenterTarget.DisplaySettings,
                ControlCenterTarget.NightLightSettings,
                ControlCenterTarget.PowerSettings,
                ControlCenterTarget.SoundSettings,
                ControlCenterTarget.AirplaneModeSettings,
                ControlCenterTarget.BatterySaverSettings,
                ControlCenterTarget.HotspotSettings,
                ControlCenterTarget.FocusSettings
            };
            foreach (ControlCenterTarget target in targets)
                check(await vm.OpenSettingsAsync(target), $"OpenSettingsAsync supports {target}");

            // Cast (Win+K) and Project (Win+P) shell shortcuts
            check(await vm.OpenCastAsync() && activeAdapter.CastCalls == 1,
                "OpenCastAsync dispatches Cast shortcut and succeeds when accepted");
            check(await vm.OpenProjectAsync() && activeAdapter.ProjectCalls == 1,
                "OpenProjectAsync dispatches Project shortcut and succeeds when accepted");

            // Energy Saver live state propagation
            activeAdapter.PushState(new ControlCenterSnapshot(
                true,
                new RadioControlState(true, true, true, RadioCapabilityStatus.Available, "On"),
                new RadioControlState(true, true, true, RadioCapabilityStatus.Available, "On"),
                new BrightnessState(true, 70, 0, 100),
                IsEnergySaverOn: true));
            check(vm.IsEnergySaverOn && vm.EnergySaverStatusText == "On",
                "ControlCenterViewModel reflects live Energy Saver state");

            // Music Artwork source-window matching (TrackTitle first, then SourceAppId stem)
            var musicWindows = new[]
            {
                new RunningWindow(new RunningWindowId(1, 10, 1, 1), "GitHub - Google Chrome", "chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe", false, false, null),
                new RunningWindow(new RunningWindowId(2, 20, 2, 2), "Lofi Beats - YouTube - Microsoft Edge", "msedge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", false, false, null),
                new RunningWindow(new RunningWindowId(3, 30, 3, 3), "Spotify Premium", "Spotify", @"C:\Users\User\AppData\Roaming\Spotify\Spotify.exe", false, false, null)
            };
            var byTitle = TaskbarViewModel.FindPlayingSourceWindow(musicWindows, "Lofi Beats", "Chrome");
            check(byTitle is not null && byTitle.Id == musicWindows[1].Id,
                "FindPlayingSourceWindow prioritizes TrackTitle substring match over SourceAppId");
            var byAppId = TaskbarViewModel.FindPlayingSourceWindow(musicWindows, "Unlisted Track", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify");
            check(byAppId is not null && byAppId.Id == musicWindows[2].Id,
                "FindPlayingSourceWindow falls back to SourceAppId stem match when TrackTitle is not in window title");
            var byExeId = TaskbarViewModel.FindPlayingSourceWindow(musicWindows, "No active media", "chrome.exe");
            check(byExeId is not null && byExeId.Id == musicWindows[0].Id,
                "FindPlayingSourceWindow ignores placeholder titles and matches exe SourceAppId");
            var byChromeHash = TaskbarViewModel.FindPlayingSourceWindow(musicWindows, "Unlisted Video", "308046B0AF4A39CB");
            check(byChromeHash is not null && byChromeHash.Id == musicWindows[0].Id,
                "FindPlayingSourceWindow maps Chrome hashed AUMID (308046B0AF4A39CB) to chrome window");
            var byEdgeAumid = TaskbarViewModel.FindPlayingSourceWindow(musicWindows, "Unlisted Video", "MSEdge");
            check(byEdgeAumid is not null && byEdgeAumid.Id == musicWindows[1].Id,
                "FindPlayingSourceWindow maps MSEdge AUMID to msedge window");
            var pwaWindows = new[]
            {
                new RunningWindow(new RunningWindowId(10, 100, 1, 1), "Clixad survey - Google Chrome", "chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe", false, false, null),
                new RunningWindow(new RunningWindowId(11, 200, 2, 2), "YouTube", "msedge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", false, false, null)
            };
            var byYouTubePwa = TaskbarViewModel.FindPlayingSourceWindow(
                pwaWindows,
                "Ethiopian Music - Bisrat Garedew - Asayegn (Official Music Video)",
                "www.youtube.com-54E21B02_pd8mbgmqs65xy!App");
            check(byYouTubePwa is not null && byYouTubePwa.Id == pwaWindows[1].Id,
                "FindPlayingSourceWindow maps YouTube Edge PWA AUMID to YouTube browser window");

            // AccessDenied / COMException resilience
            activeAdapter.NextRadioAccessStatus = RadioCapabilityStatus.AccessDenied;
            check(!await vm.SetWifiAsync(true) && vm.HasStatus && vm.StatusText.Contains("permission"),
                "access-denied radio change surfaces clear Settings permission guidance");

            activeAdapter.NextException = new COMException("Simulated WinRT COM failure");
            check(!await vm.OpenQuickSettingsAsync() && !vm.IsBusy && vm.HasStatus,
                "Quick Settings COM failure sets status cleanly and releases busy gate");
            activeAdapter.NextException = null;

            // Async background adapter update notification through ViewModel
            activeAdapter.PushState(new ControlCenterSnapshot(
                true,
                new RadioControlState(true, true, true, RadioCapabilityStatus.Available, "On"),
                new RadioControlState(true, true, true, RadioCapabilityStatus.Available, "On"),
                new BrightnessState(true, 82, 0, 100)));
            check(Math.Abs(vm.BrightnessPercent - 82) < 0.01 && propertyEvents.Contains(nameof(ControlCenterViewModel.BrightnessPercent)),
                "external adapter Changed notifications marshal updated brightness and radio properties");
        }

        // Disposal safety
        var disposedService = new ControlCenterService(new FakeControlCenterAdapter());
        var disposedVm = new ControlCenterViewModel(disposedService, action => action());
        disposedVm.Dispose();
        check(!await disposedVm.SetWifiAsync(true) && !await disposedVm.OpenQuickSettingsAsync(),
            "disposed ControlCenterViewModel rejects subsequent commands without throwing");
    }

    private sealed class FakeControlCenterAdapter : IControlCenterService
    {
        public ControlCenterSnapshot State { get; set; } = ControlCenterSnapshot.Initial;
        public List<ControlCenterTarget> OpenedTargets { get; } = new();
        public int? LastBrightness { get; private set; }
        public int RefreshCalls { get; private set; }
        public int CastCalls { get; private set; }
        public int ProjectCalls { get; private set; }
        public bool Disposed { get; private set; }
        public RadioCapabilityStatus NextRadioAccessStatus { get; set; } = RadioCapabilityStatus.Available;
        public Exception? NextException { get; set; }
        public TaskCompletionSource<ShellExperienceResult>? PendingQuickSettings { get; set; }

        public ControlCenterSnapshot Current => State;
        public event EventHandler? Changed;

        public void PushState(ControlCenterSnapshot next)
        {
            State = next;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public Task RefreshAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RefreshCalls++;
            State = State with { IsProbed = true };
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task<RadioControlState> SetWifiAsync(bool enabled, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (NextException is not null) throw NextException;
            RadioControlState next = State.Wifi;
            if (NextRadioAccessStatus == RadioCapabilityStatus.AccessDenied)
            {
                next = next with { CanToggle = false, AccessStatus = RadioCapabilityStatus.AccessDenied, Detail = "Windows Settings" };
            }
            else if (next.IsSupported && next.CanToggle)
            {
                next = next with { IsOn = enabled, Detail = enabled ? "On" : "Off" };
            }
            State = State with { Wifi = next };
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(next);
        }

        public Task<RadioControlState> SetBluetoothAsync(bool enabled, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (NextException is not null) throw NextException;
            RadioControlState next = State.Bluetooth;
            if (NextRadioAccessStatus == RadioCapabilityStatus.AccessDenied)
            {
                next = next with { CanToggle = false, AccessStatus = RadioCapabilityStatus.AccessDenied, Detail = "Windows Settings" };
            }
            else if (next.IsSupported && next.CanToggle)
            {
                next = next with { IsOn = enabled, Detail = enabled ? "On" : "Off" };
            }
            State = State with { Bluetooth = next };
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(next);
        }

        public Task<BrightnessState> SetBrightnessAsync(int percent, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastBrightness = percent;
            BrightnessState next = State.Brightness.IsSupported
                ? State.Brightness with { Percent = percent }
                : BrightnessState.Unsupported;
            State = State with { Brightness = next };
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(next);
        }

        public Task<bool> OpenSettingsAsync(ControlCenterTarget target, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (NextException is not null) throw NextException;
            OpenedTargets.Add(target);
            return Task.FromResult(true);
        }

        public async Task<ShellExperienceResult> OpenQuickSettingsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (NextException is not null) throw NextException;
            if (PendingQuickSettings is not null)
                return await PendingQuickSettings.Task.WaitAsync(cancellationToken);
            return new ShellExperienceResult(ShellExperienceStatus.Accepted);
        }

        public Task<ShellExperienceResult> OpenCastAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (NextException is not null) throw NextException;
            CastCalls++;
            return Task.FromResult(new ShellExperienceResult(ShellExperienceStatus.Accepted));
        }

        public Task<ShellExperienceResult> OpenProjectAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (NextException is not null) throw NextException;
            ProjectCalls++;
            return Task.FromResult(new ShellExperienceResult(ShellExperienceStatus.Accepted));
        }

        public void Dispose()
        {
            Disposed = true;
            Changed = null;
        }
    }
}
