using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Persistence;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

internal static class StatusHudChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        CheckService(check);
        CheckViewModelBaselinesAndTransitions(check);
        CheckStartupNeverFalsePopup(check);
        CheckModePrecedence(check);
        await CheckSettingsAndDisableAsync(check);
        CheckBrightnessStatusHudAndDisposal(check);
        CheckFloatingStatusPillOutline(check);
        CheckDisposal(check);
    }

    private static void CheckService(Action<bool, string> check)
    {
        var gate = new DelayGate();
        var service = new StatusHudService(gate.WaitAsync);
        try
        {
            check(service.IsEnabled && !service.IsHovered && service.Current is null,
                "status HUD service starts enabled, unhovered and empty");

            var first = Notice("Volume", "40%", TimeSpan.Zero);
            service.Show(first);
            var wait1 = gate.ExpectWait();
            check(service.Current == first && wait1.Delay == TimeSpan.FromMilliseconds(1800),
                "showing a notice publishes it immediately with the 1800ms default duration");

            int changes = 0;
            service.Changed += (_, _) => changes++;
            var second = Notice("Volume", "55%", TimeSpan.FromMilliseconds(1800));
            service.Show(second);
            var wait2 = gate.ExpectWait();
            check(service.Current == second && changes == 1 && wait1.Cancellation.IsCancellationRequested
                && wait2.Delay == TimeSpan.FromMilliseconds(1800) && gate.Count == 0,
                "rapid updates coalesce in place, raise one change and reset the dismissal timer");

            int beforeRelease = changes;
            wait2.Release();
            check(service.Current is null && changes == beforeRelease + 1,
                "released dismissal timer clears the notice and notifies once");

            var hovered = Notice("Volume", "70%", TimeSpan.FromMilliseconds(900), TemporaryStatusKind.Audio);
            service.Show(hovered);
            var hoverWait = gate.ExpectWait();
            service.SetHovered(true);
            check(service.IsHovered && service.Current == hovered && hoverWait.Cancellation.IsCancellationRequested
                && gate.Count == 0,
                "hover pauses dismissal by cancelling the pending timer");

            var hoveredUpdate = Notice("Volume", "75%", TimeSpan.FromMilliseconds(1200), TemporaryStatusKind.Audio);
            service.Show(hoveredUpdate);
            check(service.Current == hoveredUpdate && gate.Count == 0,
                "updates while hovered replace in place without scheduling dismissal");

            service.SetHovered(false);
            var resumed = gate.ExpectWait();
            check(!service.IsHovered && resumed.Delay == TimeSpan.FromMilliseconds(1200),
                "leaving hover resumes dismissal using the active notice duration");
            resumed.Release();
            check(service.Current is null, "resumed timer dismisses the hovered notice");

            var manual = Notice("Volume", "80%", TimeSpan.FromMilliseconds(1800));
            service.Show(manual);
            var manualWait = gate.ExpectWait();
            service.Dismiss();
            check(service.Current is null && manualWait.Cancellation.IsCancellationRequested,
                "Dismiss clears the notice and cancels its timer immediately");

            var disabled = Notice("Volume", "85%", TimeSpan.FromMilliseconds(1800));
            service.Show(disabled);
            var disabledWait = gate.ExpectWait();
            service.SetEnabled(false);
            check(!service.IsEnabled && service.Current is null && disabledWait.Cancellation.IsCancellationRequested,
                "disabling status popups dismisses the active notice immediately");

            service.Show(Notice("Volume", "90%", TimeSpan.FromMilliseconds(1800)));
            check(service.Current is null && gate.Count == 0,
                "disabled status popups suppress new notices without scheduling timers");

            service.SetEnabled(true);
            check(service.Current is null && gate.Count == 0,
                "re-enabling status popups does not resurrect a suppressed notice");

            var reenabled = Notice("Network", "Connected", TimeSpan.FromMilliseconds(1800), TemporaryStatusKind.Network);
            service.Show(reenabled);
            var reenabledWait = gate.ExpectWait();
            check(service.Current == reenabled && reenabledWait.Delay == TimeSpan.FromMilliseconds(1800),
                "re-enabled status popups show the next genuine notice");
            service.Dispose();
            check(service.Current is null && reenabledWait.Cancellation.IsCancellationRequested,
                "disposing the status HUD service cancels its pending timer and clears state");
            service.Show(Notice("Volume", "99%", TimeSpan.FromMilliseconds(1800)));
            check(service.Current is null && gate.Count == 0,
                "disposed status HUD service ignores late notices");
            service.Dispose();
        }
        finally
        {
            service.Dispose();
        }
    }

    private static void CheckViewModelBaselinesAndTransitions(Action<bool, string> check)
    {
        var audioAdapter = new FakeAudio(new AudioSnapshot(true, 0.30f, false));
        var powerAdapter = new FakePower(new PowerStatusSnapshot(true, true, 80, PowerChargeState.Charging, true, false));
        var networkAdapter = new FakeNetwork(new NetworkSnapshot(true, NetworkTransportKind.Wifi,
            NetworkConnectivityKind.Internet, 5, "Home"));
        var audioService = new AudioService(audioAdapter);
        var powerService = new PowerStatusService(powerAdapter);
        var networkService = new NetworkStatusService(networkAdapter);
        var gate = new DelayGate();
        var hud = new StatusHudService(gate.WaitAsync);
        var vm = new StatusHudViewModel(hud, audioService, powerService, networkService, action => action());
        try
        {
            check(hud.Current is null && gate.Count == 0 && !vm.HasNotice && vm.Title == string.Empty,
                "available startup snapshots seed baselines silently with no popup");
            audioAdapter.Push(new AudioSnapshot(true, 0.30f, false));
            check(hud.Current is null && gate.Count == 0,
                "duplicate baseline audio snapshots never produce a notice");

            var changes = new System.Collections.Generic.HashSet<string?>();
            vm.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
            audioAdapter.Push(new AudioSnapshot(true, 0.45f, false));
            var audioWait = gate.ExpectWait();
            check(vm.HasLevelBar && Math.Abs(vm.LevelPercent - 45) < 0.001 && !vm.IsMutedOrAlert
                && changes.Contains(nameof(vm.HasLevelBar)) && changes.Contains(nameof(vm.LevelPercent)),
                "volume shows and announces the current level");
            check(hud.Current is { Kind: TemporaryStatusKind.Audio } notice
                && notice.Title == "Volume" && notice.Detail == "45%" && notice.Glyph == "\uE994"
                && notice.AccessibleText == "Volume 45%"
                && vm.HasNotice && vm.Title == "Volume" && vm.Detail == "45%" && vm.AccessibleText == "Volume 45%"
                && audioWait.Delay == TimeSpan.FromMilliseconds(1800),
                "genuine post-baseline audio change projects a temporary volume notice");

            audioAdapter.Push(new AudioSnapshot(true, 0.60f, false));
            var waitB = gate.ExpectWait();
            audioAdapter.Push(new AudioSnapshot(true, 0.75f, false));
            var waitC = gate.ExpectWait();
            check(audioWait.Cancellation.IsCancellationRequested && waitB.Cancellation.IsCancellationRequested
                && gate.Count == 0 && hud.Current is { Detail: "75%" } && vm.Detail == "75%"
                && vm.HasLevelBar && vm.LevelPercent == 75 && !vm.IsMutedOrAlert,
                "rapid volume steps coalesce in place and reset the single timer");

            audioAdapter.Push(new AudioSnapshot(true, 0.75f, true));
            var muteWait = gate.ExpectWait();
            check(waitC.Cancellation.IsCancellationRequested && hud.Current is { Detail: "Muted" } muted
                && muted.Glyph == "\uE74F" && muted.AccessibleText == "Volume muted, 75%"
                && vm.Detail == "Muted" && vm.HasLevelBar && vm.LevelPercent == 75 && vm.IsMutedOrAlert
                && changes.Contains(nameof(vm.IsMutedOrAlert)),
                "mute toggle updates the notice in place with muted glyph and accessible text");

            muteWait.Release();
            check(!vm.HasLevelBar && vm.LevelPercent == 0 && !vm.IsMutedOrAlert, "dismiss clears level and mute");
            check(hud.Current is null && !vm.HasNotice && vm.Title == string.Empty && vm.Detail == string.Empty,
                "auto-dismiss clears both service and view model state");

            powerAdapter.Push(new PowerStatusSnapshot(true, true, 80, PowerChargeState.Discharging, false, false));
            var powerWait = gate.ExpectWait();
            check(hud.Current is { Kind: TemporaryStatusKind.Power } power && power.Title == "On battery"
                && power.Detail == "80%" && power.AccessibleText == "On battery, battery 80%"
                && vm.Title == "On battery" && vm.HasLevelBar && vm.LevelPercent == 80 && !vm.IsMutedOrAlert,
                "unplugging transitions from the power baseline to an on-battery notice");
            powerWait.Release();
            check(hud.Current is null, "power notice auto-dismisses cleanly");

            powerAdapter.Push(new PowerStatusSnapshot(true, true, 79, PowerChargeState.Discharging, false, false));
            check(hud.Current is null && gate.Count == 0,
                "ordinary discharging percentage drift does not spam power popups");
            powerAdapter.Push(new PowerStatusSnapshot(true, true, 79, PowerChargeState.Discharging, false, true));
            var saverWait = gate.ExpectWait();
            check(vm.HasLevelBar && vm.LevelPercent == 79, "saver keeps the current battery level");
            check(hud.Current is { Title: "Battery saver", Detail: "On" } saver && saver.Glyph == "\uEA94",
                "battery saver toggle produces a genuine power notice");
            saverWait.Release();

            networkAdapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Wifi,
                NetworkConnectivityKind.Internet, 3, "Home"));
            check(hud.Current is null && gate.Count == 0,
                "signal-bar drift on the same profile does not produce a network popup");
            networkAdapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Unknown,
                NetworkConnectivityKind.Disconnected, 0, null));
            var disconnectWait = gate.ExpectWait();
            check(!vm.HasLevelBar && vm.LevelPercent == 0 && vm.IsMutedOrAlert, "offline is a text-only alert");
            check(hud.Current is { Kind: TemporaryStatusKind.Network, Title: "Network", Detail: "Disconnected" } offline
                && offline.Glyph == "\uF384" && offline.AccessibleText == "Network disconnected",
                "network disconnect produces an honest disconnected notice");
            disconnectWait.Release();
            networkAdapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Wifi,
                NetworkConnectivityKind.Internet, 5, "Home"));
            var connectWait = gate.ExpectWait();
            check(!vm.HasLevelBar && vm.LevelPercent == 0 && !vm.IsMutedOrAlert, "reconnect clears the alert without a bar");
            check(hud.Current is { Title: "Wi-Fi", Detail: "Home" } online && online.Glyph == "\uE701"
                && online.AccessibleText == "Wi-Fi connected to Home",
                "reconnect produces a readable connected notice with profile name");
            audioAdapter.Push(new AudioSnapshot(true, -0.1f, false));
            var silentWait = gate.ExpectWait();
            check(connectWait.Cancellation.IsCancellationRequested && vm.HasLevelBar && vm.LevelPercent == 0,
                "zero volume replaces text-only network status with an empty track");
            audioAdapter.Push(new AudioSnapshot(true, 1.1f, false));
            var loudWait = gate.ExpectWait();
            check(silentWait.Cancellation.IsCancellationRequested && vm.LevelPercent == 100,
                "volume level clamps at full scale");
            powerAdapter.Push(new PowerStatusSnapshot(true, true, -1, PowerChargeState.Charging, true, false));
            var chargingWait = gate.ExpectWait();
            check(loudWait.Cancellation.IsCancellationRequested && vm.HasLevelBar && vm.LevelPercent == 0,
                "charging replaces volume and clamps negative battery levels");
            powerAdapter.Push(new PowerStatusSnapshot(true, true, 101, PowerChargeState.Full, true, false));
            var fullWait = gate.ExpectWait();
            check(chargingWait.Cancellation.IsCancellationRequested && vm.HasLevelBar && vm.LevelPercent == 100,
                "battery level clamps at full scale");
            fullWait.Release();
        }
        finally
        {
            vm.Dispose();
            audioService.Dispose();
            powerService.Dispose();
            networkService.Dispose();
        }
    }

    private static void CheckStartupNeverFalsePopup(Action<bool, string> check)
    {
        var audioAdapter = new FakeAudio(AudioSnapshot.Unavailable);
        var powerAdapter = new FakePower(PowerStatusSnapshot.Unavailable);
        var networkAdapter = new FakeNetwork(NetworkSnapshot.Unavailable);
        var audioService = new AudioService(audioAdapter);
        var powerService = new PowerStatusService(powerAdapter);
        var networkService = new NetworkStatusService(networkAdapter);
        var gate = new DelayGate();
        var hud = new StatusHudService(gate.WaitAsync);
        var vm = new StatusHudViewModel(hud, audioService, powerService, networkService, action => action());
        try
        {
            check(hud.Current is null && gate.Count == 0 && !vm.HasNotice,
                "unavailable startup snapshots wait for baseline seeding without a popup");

            audioAdapter.Push(new AudioSnapshot(true, 0.50f, false));
            powerAdapter.Push(new PowerStatusSnapshot(true, true, 64, PowerChargeState.Discharging, false, false));
            networkAdapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Ethernet, NetworkConnectivityKind.Internet, 0, "Corp"));
            check(hud.Current is null && gate.Count == 0 && !vm.HasNotice,
                "first non-default audio, power and network snapshots seed silently at startup");

            audioAdapter.Push(new AudioSnapshot(true, 0.20f, false));
            var wait = gate.ExpectWait();
            check(hud.Current is { Kind: TemporaryStatusKind.Audio, Detail: "20%" },
                "only post-baseline transitions emit notices after startup seeding");
            wait.Release();
        }
        finally
        {
            vm.Dispose();
            audioService.Dispose();
            powerService.Dispose();
            networkService.Dispose();
        }
    }

    private static void CheckModePrecedence(Action<bool, string> check)
    {
        var island = new IslandViewModel();
        island.ShowStatus();
        check(island.Mode == IslandMode.Status, "ShowStatus expands Idle into the temporary Status mode");

        int changes = 0;
        island.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IslandViewModel.Mode)) changes++; };
        island.ShowStatus();
        check(island.Mode == IslandMode.Status && changes == 0, "ShowStatus is a no-op when already expanded");

        island.UpdateMedia(null, playing: false, hasSession: false, dismissalPending: false);
        check(island.Mode == IslandMode.Status,
            "benign no-session media sync does not cut the temporary status pill short");

        island.DismissStatus();
        check(island.Mode == IslandMode.Idle, "DismissStatus collapses Status back to Idle");
        island.DismissStatus();
        check(island.Mode == IslandMode.Idle, "DismissStatus never affects Idle");

        island.OpenTaskbar();
        island.ShowStatus();
        check(island.Mode == IslandMode.Taskbar, "ShowStatus never interrupts Taskbar Mode");
        island.UpdateMedia("taskbar-session", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Taskbar, "Taskbar Mode still wins over incoming media");
        island.Collapse();

        island.OpenControlCenter();
        island.ShowStatus();
        check(island.Mode == IslandMode.ControlCenter, "ShowStatus never interrupts Control Center Mode");
        island.DismissStatus();
        check(island.Mode == IslandMode.ControlCenter, "DismissStatus never closes Control Center");
        island.Collapse();

        island.OpenMusic(true);
        island.ShowStatus();
        check(island.Mode == IslandMode.Music, "ShowStatus never interrupts Music Mode");
        island.Collapse();

        island.ShowStatus();
        island.OpenTaskbar();
        check(island.Mode == IslandMode.Taskbar, "OpenTaskbar smoothly supersedes Status");
        island.Collapse();

        island.ShowStatus();
        island.OpenControlCenter();
        check(island.Mode == IslandMode.ControlCenter, "OpenControlCenter smoothly supersedes Status");
        island.Collapse();

        island.ShowStatus();
        island.OpenMusic(true);
        check(island.Mode == IslandMode.Music, "OpenMusic(true) smoothly supersedes Status");
        island.Collapse();

        island.ShowStatus();
        island.UpdateMedia("new-session", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Music, "a genuine new media session supersedes Status into Music");

        island.Collapse();
        island.ShowStatus();
        island.UpdateMedia("new-session", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Status, "unchanged media state does not fight the Status surface");
        island.DismissStatus();

        island.OpenMusic(false);
        check(island.Mode == IslandMode.Idle, "OpenMusic(false) does not open Music from Idle");
    }

    private static async Task CheckSettingsAndDisableAsync(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "IslandTaskbar.StatusHudTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new SettingsFileService(root);
            string path = Path.Combine(root, "settings.json");
            SettingsLoadResult missing = store.Load();
            check(missing.CanWrite && missing.Settings.StatusPopups && !File.Exists(path),
                "missing settings default statusPopups to true without creating a file");

            string legacy = "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":true},\"firstRun\":{\"completed\":true},\"visualization\":{\"audioReactiveWaveform\":false}}";
            await File.WriteAllTextAsync(path, legacy, new UTF8Encoding(false));
            SettingsLoadResult legacyLoad = store.Load();
            check(legacyLoad.CanWrite && legacyLoad.Settings.StatusPopups && !legacyLoad.Settings.AudioReactiveWaveform
                && legacyLoad.Settings.LaunchOnLogin && legacyLoad.Settings.FirstRunCompleted,
                "legacy v1 settings without notifications default statusPopups to true");

            string savedRevision = store.Save(true, legacyLoad.Revision, firstRunCompleted: null,
                audioReactiveWaveform: false, statusPopups: false);
            string json = await File.ReadAllTextAsync(path);
            SettingsLoadResult saved = store.Load();
            check(saved.Revision == savedRevision && !saved.Settings.StatusPopups && !saved.Settings.AudioReactiveWaveform
                && saved.Settings.LaunchOnLogin && saved.Settings.FirstRunCompleted
                && json.Contains("\"notifications\":{\"statusPopups\":false}", StringComparison.Ordinal),
                "statusPopups false persists under existing lock/revision protocol and preserves other preferences");

            store.Save(true, saved.Revision, firstRunCompleted: null, audioReactiveWaveform: true);
            SettingsLoadResult preserved = store.Load();
            check(!preserved.Settings.StatusPopups && preserved.Settings.AudioReactiveWaveform,
                "saving waveform preference without statusPopups preserves the committed statusPopups value");
            store.Save(true, preserved.Revision, firstRunCompleted: null, audioReactiveWaveform: true, statusPopups: true);
            check(store.Load().Settings.StatusPopups, "statusPopups round-trips back to true");

            string[] invalid =
            {
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"notifications\":{\"statusPopups\":\"true\"}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"notifications\":{\"statusPopups\":1}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"notifications\":{\"statusPopups\":true,\"extra\":false}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"notifications\":{}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"notifications\":null}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"notifications\":true}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"notifications\":{\"statusPopups\":true,\"statusPopups\":false}}"
            };
            for (int index = 0; index < invalid.Length; index++)
            {
                await File.WriteAllTextAsync(path, invalid[index], new UTF8Encoding(false));
                SettingsLoadResult bad = store.Load();
                bool rejectedSave = false;
                try { store.Save(false, bad.Revision); }
                catch (InvalidDataException) { rejectedSave = true; }
                check(!bad.CanWrite && rejectedSave && await File.ReadAllTextAsync(path) == invalid[index],
                    "invalid notifications settings remain read-only and byte-preserved: " + index);
            }
            check(Directory.GetFiles(root, "*.tmp").Length == 0,
                "status notification settings saves leave no temporary files");

            string serviceRoot = Path.Combine(root, "service");
            var startup = new FakeStartup();
            var state = new SettingsViewModel(new SettingsService(new SettingsFileService(serviceRoot), startup));
            await state.InitializeAsync();
            check(state.StatusPopups && state.CanChangeStatusPopups,
                "settings view model exposes status popups enabled by default");
            await state.SetStatusPopupsAsync(false);
            check(!state.StatusPopups && state.CanChangeStatusPopups
                && !new SettingsFileService(serviceRoot).Load().Settings.StatusPopups
                && !startup.Enabled,
                "setting status popups off persists without disturbing startup registration");
            await state.SetStatusPopupsAsync(true);
            check(state.StatusPopups && new SettingsFileService(serviceRoot).Load().Settings.StatusPopups,
                "settings view model round-trips status popups on");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        // Disable suppression through the view model + live service toggle.
        var audioAdapter = new FakeAudio(new AudioSnapshot(true, 0.30f, false));
        var powerAdapter = new FakePower(new PowerStatusSnapshot(true, true, 80, PowerChargeState.Discharging, false, false));
        var networkAdapter = new FakeNetwork(new NetworkSnapshot(true, NetworkTransportKind.Wifi,
            NetworkConnectivityKind.Internet, 5, "Home"));
        var audioService = new AudioService(audioAdapter);
        var powerService = new PowerStatusService(powerAdapter);
        var networkService = new NetworkStatusService(networkAdapter);
        var gate = new DelayGate();
        var hud = new StatusHudService(gate.WaitAsync, enabled: false);
        var vm = new StatusHudViewModel(hud, audioService, powerService, networkService, action => action());
        try
        {
            audioAdapter.Push(new AudioSnapshot(true, 0.40f, false));
            check(hud.Current is null && gate.Count == 0 && !vm.HasNotice,
                "disabled status popups suppress genuine transitions while baselines still update");

            vm.SetEnabled(true);
            audioAdapter.Push(new AudioSnapshot(true, 0.55f, false));
            var wait = gate.ExpectWait();
            check(hud.Current is { Detail: "55%" } && vm.HasNotice,
                "enabling status popups allows the next genuine notice");
            vm.SetEnabled(false);
            check(hud.Current is null && !vm.HasNotice && wait.Cancellation.IsCancellationRequested,
                "disabling status popups at runtime dismisses an active notice immediately");
            audioAdapter.Push(new AudioSnapshot(true, 0.65f, false));
            check(hud.Current is null && gate.Count == 0,
                "runtime-disabled status popups suppress subsequent notices");
        }
        finally
        {
            vm.Dispose();
            audioService.Dispose();
            powerService.Dispose();
            networkService.Dispose();
        }
    }

    private static void CheckBrightnessStatusHudAndDisposal(Action<bool, string> check)
    {
        var audioAdapter = new FakeAudio(AudioSnapshot.Unavailable);
        var powerAdapter = new FakePower(PowerStatusSnapshot.Unavailable);
        var networkAdapter = new FakeNetwork(NetworkSnapshot.Unavailable);
        var ccAdapter = new FakeControlCenter(new ControlCenterSnapshot(
            true,
            RadioControlState.Unavailable,
            RadioControlState.Unavailable,
            new BrightnessState(true, 65, 0, 100)));
        var audioService = new AudioService(audioAdapter);
        var powerService = new PowerStatusService(powerAdapter);
        var networkService = new NetworkStatusService(networkAdapter);
        var ccService = new ControlCenterService(ccAdapter);
        var gate = new DelayGate();
        var hud = new StatusHudService(gate.WaitAsync);
        var vm = new StatusHudViewModel(hud, audioService, powerService, networkService, action => action(), ccService);
        try
        {
            check(hud.Current is null && gate.Count == 0 && !vm.HasNotice,
                "supported brightness snapshot seeds baseline silently at startup");

            ccAdapter.Push(ccAdapter.Current with { Brightness = new BrightnessState(true, 65, 0, 100) });
            check(hud.Current is null && gate.Count == 0,
                "unchanged brightness snapshot does not emit a status notice");

            ccAdapter.Push(ccAdapter.Current with { Brightness = new BrightnessState(true, 40, 0, 100) });
            var wait1 = gate.ExpectWait();
            check(hud.Current is { Kind: TemporaryStatusKind.Display, Glyph: "\uE706", Title: "Brightness", Detail: "40%" } notice
                && notice.AccessibleText == "Brightness 40%"
                && notice.LevelFraction is double fraction && Math.Abs(fraction - 0.40) < 0.001
                && vm.HasNotice && vm.HasLevelBar && Math.Abs(vm.LevelPercent - 40) < 0.001 && !vm.IsMutedOrAlert,
                "brightness change emits Display status pill with glyph, percent, and LevelFraction");

            ccAdapter.Push(ccAdapter.Current with { Brightness = BrightnessState.Unsupported });
            wait1.Release();
            ccAdapter.Push(ccAdapter.Current with { Brightness = new BrightnessState(true, 80, 0, 100) });
            check(hud.Current is null && gate.Count == 0,
                "re-acquiring brightness after unsupported state re-seeds silently without a false popup");

            ccAdapter.Push(ccAdapter.Current with { Brightness = new BrightnessState(true, 100, 0, 100) });
            var wait2 = gate.ExpectWait();
            check(hud.Current is { Kind: TemporaryStatusKind.Display, Detail: "100%" } && Math.Abs(vm.LevelPercent - 100) < 0.001,
                "post-reseed brightness transition emits a full-scale Display status notice");

            vm.Dispose();
            check(wait2.Cancellation.IsCancellationRequested && !ccAdapter.Disposed,
                "disposing status HUD view model does not dispose the shared ControlCenterService");
            ccAdapter.Push(ccAdapter.Current with { Brightness = new BrightnessState(true, 20, 0, 100) });
            check(gate.Count == 0 && hud.Current is null,
                "late brightness updates after disposal are ignored");
        }
        finally
        {
            vm.Dispose();
            ccService.Dispose();
            audioService.Dispose();
            powerService.Dispose();
            networkService.Dispose();
        }
    }

    private static void CheckFloatingStatusPillOutline(Action<bool, string> check)
    {
        const double width = IslandPrototypeGeometry.StatusWidth;
        const double height = IslandPrototypeGeometry.StatusHeight;
        const double radius = 23;
        var pill = IslandSurfaceOutline.CreatePill(width, height, radius);
        check(pill.Count >= 64, "floating status pill generates a smooth closed rounded-rectangle outline");
        check(Math.Abs(pill[0].X - radius) < 0.001 && Math.Abs(pill[0].Y) < 0.001
            && Math.Abs(pill[pill.Count - 1].X - pill[0].X) < 0.001 && Math.Abs(pill[pill.Count - 1].Y - pill[0].Y) < 0.001,
            "floating status pill starts and closes cleanly at the top tangent with zero shoulder inset");
        check(IslandSurfaceOutline.Contains(pill, width / 2, height / 2)
            && IslandSurfaceOutline.Contains(pill, width / 2, 0.5)
            && IslandSurfaceOutline.Contains(pill, width / 2, height - 0.5)
            && IslandSurfaceOutline.Contains(pill, 0.5, height / 2)
            && IslandSurfaceOutline.Contains(pill, width - 0.5, height / 2),
            "floating status pill contains center and all four edge midpoints");
        check(!IslandSurfaceOutline.Contains(pill, 1, 1)
            && !IslandSurfaceOutline.Contains(pill, width - 1, 1)
            && !IslandSurfaceOutline.Contains(pill, 1, height - 1)
            && !IslandSurfaceOutline.Contains(pill, width - 1, height - 1),
            "floating status pill rounds all four corners symmetrically (upper and lower radii equal)");
    }

    private static void CheckDisposal(Action<bool, string> check)
    {
        var audioAdapter = new FakeAudio(new AudioSnapshot(true, 0.30f, false));
        var powerAdapter = new FakePower(new PowerStatusSnapshot(true, true, 80, PowerChargeState.Discharging, false, false));
        var networkAdapter = new FakeNetwork(new NetworkSnapshot(true, NetworkTransportKind.Wifi,
            NetworkConnectivityKind.Internet, 5, "Home"));
        var audioService = new AudioService(audioAdapter);
        var powerService = new PowerStatusService(powerAdapter);
        var networkService = new NetworkStatusService(networkAdapter);
        var gate = new DelayGate();
        var hud = new StatusHudService(gate.WaitAsync);
        var vm = new StatusHudViewModel(hud, audioService, powerService, networkService, action => action());
        audioAdapter.Push(new AudioSnapshot(true, 0.50f, false));
        var wait = gate.ExpectWait();
        check(hud.Current is not null && vm.HasNotice, "notice active before disposal");
        int notifications = 0;
        vm.PropertyChanged += (_, _) => notifications++;
        vm.Dispose();
        vm.Dispose();
        check(wait.Cancellation.IsCancellationRequested && !audioAdapter.Disposed
            && !powerAdapter.Disposed && !networkAdapter.Disposed,
            "disposing status HUD view model cancels its timer without disposing shared status services");
        audioAdapter.Push(new AudioSnapshot(true, 0.90f, false));
        powerAdapter.Push(new PowerStatusSnapshot(true, true, 50, PowerChargeState.Charging, true, false));
        networkAdapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Unknown,
            NetworkConnectivityKind.Disconnected, 0, null));
        check(gate.Count == 0 && notifications == 0 && hud.Current is null,
            "late source changes after disposal are ignored without notifying or rescheduling");

        audioService.Dispose();
        powerService.Dispose();
        networkService.Dispose();
        check(audioAdapter.Disposed && powerAdapter.Disposed && networkAdapter.Disposed,
            "shared status services dispose their adapters exactly once through their owners");
    }

    private static TemporaryStatusNotice Notice(string title, string detail, TimeSpan duration,
        TemporaryStatusKind kind = TemporaryStatusKind.Audio) =>
        new(kind, "\uE995", title, detail, title + " " + detail, duration);

    private sealed class PendingWait
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.None);
        internal PendingWait(TimeSpan delay, CancellationToken token)
        {
            Delay = delay;
            Cancellation = token;
            token.Register(() => _completion.TrySetCanceled(token));
        }
        internal TimeSpan Delay { get; }
        internal CancellationToken Cancellation { get; }
        internal Task CompletionTask => _completion.Task;
        internal void Release() => _completion.TrySetResult();
    }

    private sealed class DelayGate
    {
        private readonly object _gate = new();
        private readonly Queue<PendingWait> _waits = new();
        internal int Count { get { lock (_gate) return _waits.Count; } }

        internal Task WaitAsync(TimeSpan delay, CancellationToken token)
        {
            var pending = new PendingWait(delay, token);
            lock (_gate) _waits.Enqueue(pending);
            return pending.CompletionTask;
        }

        internal PendingWait ExpectWait()
        {
            lock (_gate)
            {
                if (_waits.Count == 0) throw new InvalidOperationException("Expected a scheduled status dismissal wait.");
                return _waits.Dequeue();
            }
        }
    }

    private sealed class FakeAudio : IAudioService
    {
        private AudioSnapshot _current;
        internal FakeAudio(AudioSnapshot initial) => _current = initial;
        public AudioSnapshot Current => _current;
        public event EventHandler? Changed;
        internal bool Disposed { get; private set; }
        public void Push(AudioSnapshot snapshot)
        {
            _current = snapshot;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        public void SetVolumeScalar(float scalar) => Push(_current with { VolumeScalar = scalar });
        public void SetMute(bool muted) => Push(_current with { IsMuted = muted });
        public void ToggleMute() => Push(_current with { IsMuted = !_current.IsMuted });
        public void Dispose()
        {
            Disposed = true;
            Changed = null;
        }
    }

    private sealed class FakePower : IPowerStatusService
    {
        private PowerStatusSnapshot _current;
        internal FakePower(PowerStatusSnapshot initial) => _current = initial;
        public PowerStatusSnapshot Current => _current;
        public event EventHandler? Changed;
        internal bool Disposed { get; private set; }
        internal void Push(PowerStatusSnapshot snapshot)
        {
            _current = snapshot;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        public Task<bool> OpenPowerSettingsAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public void Dispose()
        {
            Disposed = true;
            Changed = null;
        }
    }

    private sealed class FakeNetwork : INetworkStatusService
    {
        private NetworkSnapshot _current;
        internal FakeNetwork(NetworkSnapshot initial) => _current = initial;
        public NetworkSnapshot Current => _current;
        public event EventHandler? Changed;
        internal bool Disposed { get; private set; }
        internal void Push(NetworkSnapshot snapshot)
        {
            _current = snapshot;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        public Task<bool> OpenNetworkSettingsAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public void Dispose()
        {
            Disposed = true;
            Changed = null;
        }
    }

    private sealed class FakeControlCenter : IControlCenterService
    {
        private ControlCenterSnapshot _current;
        internal FakeControlCenter(ControlCenterSnapshot initial) => _current = initial;
        public ControlCenterSnapshot Current => _current;
        public event EventHandler? Changed;
        internal bool Disposed { get; private set; }
        internal void Push(ControlCenterSnapshot snapshot)
        {
            _current = snapshot;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        public Task RefreshAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<RadioControlState> SetWifiAsync(bool enabled, CancellationToken cancellationToken) => Task.FromResult(_current.Wifi);
        public Task<RadioControlState> SetBluetoothAsync(bool enabled, CancellationToken cancellationToken) => Task.FromResult(_current.Bluetooth);
        public Task<BrightnessState> SetBrightnessAsync(int percent, CancellationToken cancellationToken) => Task.FromResult(_current.Brightness);
        public Task<bool> OpenSettingsAsync(ControlCenterTarget target, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<ShellExperienceResult> OpenQuickSettingsAsync(CancellationToken cancellationToken) => Task.FromResult(new ShellExperienceResult(ShellExperienceStatus.Accepted));
        public Task<ShellExperienceResult> OpenCastAsync(CancellationToken cancellationToken) => Task.FromResult(new ShellExperienceResult(ShellExperienceStatus.Accepted));
        public Task<ShellExperienceResult> OpenProjectAsync(CancellationToken cancellationToken) => Task.FromResult(new ShellExperienceResult(ShellExperienceStatus.Accepted));
        public void Dispose()
        {
            Disposed = true;
            Changed = null;
        }
    }

    private sealed class FakeStartup : IStartupRegistration
    {
        internal bool Enabled { get; private set; }
        public bool IsEnabled() => Enabled;
        public void SetEnabled(bool enabled) => Enabled = enabled;
    }
}
