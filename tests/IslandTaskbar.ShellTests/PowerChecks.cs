using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

internal static class PowerChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        static void Drain(Queue<Action> queue)
        {
            while (queue.Count > 0) queue.Dequeue()();
        }

        var adapter = new FakePowerStatusService(
            new PowerStatusSnapshot(true, true, 84, PowerChargeState.Charging, true, false));
        var service = new PowerStatusService(adapter);
        var queue = new Queue<Action>();
        var state = new PowerStatusViewModel(service, queue.Enqueue);

        check(state.HasBattery && state.ChargePercent == 84 && state.PercentText == "84%" &&
            state.Glyph == "\uE862" && state.AccessibleName == "Battery 84%, charging" &&
            state.TooltipText == "Battery 84%, charging. Open power and battery settings." &&
            !state.IsBusy && state.CanOpenSettings,
            "power view model exposes initial battery percent, charging glyph, accessible name and tooltip");

        // Discharging glyph mapping across all 11 deciles (Battery0..Battery10).
        var dischargingGlyphs = new (int Percent, string Glyph)[]
        {
            (0, "\uE850"), (10, "\uE851"), (20, "\uE852"), (30, "\uE853"), (40, "\uE854"),
            (50, "\uE855"), (60, "\uE856"), (70, "\uE857"), (80, "\uE858"), (90, "\uE859"),
            (99, "\uE859"), (100, "\uE83F")
        };
        foreach (var (percent, glyph) in dischargingGlyphs)
        {
            adapter.Push(new PowerStatusSnapshot(true, true, percent, PowerChargeState.Discharging, false, false));
            Drain(queue);
            check(state.HasBattery && state.ChargePercent == percent && state.PercentText == percent + "%" &&
                state.Glyph == glyph && state.AccessibleName == $"Battery {percent}%, discharging",
                "discharging battery percent maps to expected Windows 11 glyph: " + percent);
        }

        // Charging glyph mapping across all 11 deciles (BatteryCharging0..BatteryCharging10 including E83E/EA93).
        var chargingGlyphs = new (int Percent, string Glyph)[]
        {
            (0, "\uE85A"), (10, "\uE85B"), (20, "\uE85C"), (30, "\uE85D"), (40, "\uE85E"),
            (50, "\uE85F"), (60, "\uE860"), (70, "\uE861"), (80, "\uE862"), (90, "\uE83E"),
            (95, "\uE83E"), (100, "\uEA93")
        };
        foreach (var (percent, glyph) in chargingGlyphs)
        {
            adapter.Push(new PowerStatusSnapshot(true, true, percent, PowerChargeState.Charging, true, false));
            Drain(queue);
            check(state.HasBattery && state.ChargePercent == percent && state.PercentText == percent + "%" &&
                state.Glyph == glyph && state.AccessibleName == $"Battery {percent}%, charging",
                "charging battery percent maps to expected Windows 11 glyph: " + percent);
        }

        // Full battery (plugged in vs unplugged) and plugged-in idle (charge limit).
        adapter.Push(new PowerStatusSnapshot(true, true, 100, PowerChargeState.Full, true, false));
        Drain(queue);
        check(state.Glyph == "\uEA93" && state.PercentText == "100%" &&
            state.AccessibleName == "Battery 100%, fully charged, plugged in",
            "full plugged-in battery uses BatteryCharging10 and accessible full status");

        adapter.Push(new PowerStatusSnapshot(true, true, 100, PowerChargeState.Full, false, false));
        Drain(queue);
        check(state.Glyph == "\uE83F" && state.AccessibleName == "Battery 100%, fully charged",
            "full unplugged battery uses Battery10");

        adapter.Push(new PowerStatusSnapshot(true, true, 80, PowerChargeState.Idle, true, false));
        Drain(queue);
        check(state.Glyph == "\uE862" && state.AccessibleName == "Battery 80%, plugged in, not charging",
            "plugged-in idle battery retains plugged glyph and honest accessible state");

        // Battery saver discharging glyphs (BatterySaver0..10) and accessible announcement.
        var saverGlyphs = new (int Percent, string Glyph)[]
        {
            (0, "\uE863"), (50, "\uE868"), (90, "\uEA94"), (100, "\uEA95")
        };
        foreach (var (percent, glyph) in saverGlyphs)
        {
            adapter.Push(new PowerStatusSnapshot(true, true, percent, PowerChargeState.Discharging, false, true));
            Drain(queue);
            check(state.Glyph == glyph && state.AccessibleName == $"Battery {percent}%, discharging, battery saver on",
                "battery saver discharging maps to BatterySaver glyph: " + percent);
        }

        // Desktop PC without battery collapses cleanly (HasBattery == false).
        adapter.Push(PowerStatusSnapshot.NoBattery);
        Drain(queue);
        check(!state.HasBattery && state.ChargePercent == 0 && state.PercentText == string.Empty &&
            state.Glyph == "\uE996" && state.AccessibleName == "No battery present",
            "desktop without battery collapses UI and reports no battery present");

        // Unavailable and unknown states stay honest.
        adapter.Push(PowerStatusSnapshot.Unavailable);
        Drain(queue);
        check(!state.HasBattery && state.Glyph == "\uE996" &&
            state.AccessibleName == "Battery status unavailable" && state.CanOpenSettings,
            "unavailable power state stays honest and preserves settings access");

        adapter.Push(new PowerStatusSnapshot(true, true, 50, PowerChargeState.Unknown, false, false));
        Drain(queue);
        check(state.HasBattery && state.PercentText == string.Empty &&
            state.Glyph == "\uE996" && state.AccessibleName == "Battery status unknown",
            "unknown charge state uses BatteryUnknown without fabricating percent text");

        // Service normalization: clamping >100 and <0, plus duplicate coalescing.
        adapter.Push(new PowerStatusSnapshot(true, true, 140, PowerChargeState.Charging, true, false));
        Drain(queue);
        check(state.ChargePercent == 100 && state.PercentText == "100%" && state.Glyph == "\uEA93",
            "charge percentages above 100 clamp to 100%");

        int queuedBeforeDuplicate = queue.Count;
        adapter.Push(new PowerStatusSnapshot(true, true, 125, PowerChargeState.Charging, true, false));
        check(queue.Count == queuedBeforeDuplicate,
            "duplicate normalized power snapshots are coalesced without extra UI dispatch");

        adapter.Push(new PowerStatusSnapshot(true, true, -15, PowerChargeState.Discharging, false, false));
        Drain(queue);
        check(state.ChargePercent == 0 && state.PercentText == "0%" && state.Glyph == "\uE850",
            "negative charge percentages clamp to 0%");

        // Multiple queued notifications: oldest queued action reads newest service snapshot.
        adapter.Push(new PowerStatusSnapshot(true, true, 25, PowerChargeState.Discharging, false, false));
        adapter.Push(new PowerStatusSnapshot(true, true, 75, PowerChargeState.Charging, true, false));
        queue.Dequeue()();
        check(state.ChargePercent == 75 && state.Glyph == "\uE861" && state.AccessibleName == "Battery 75%, charging",
            "oldest queued power notification reads newest service snapshot");
        Drain(queue);
        check(state.ChargePercent == 75 && state.Glyph == "\uE861",
            "remaining queued power notifications cannot regress state");

        // Settings handoff: single-flight guard while pending.
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        adapter.Pending = pending;
        var opening = state.OpenSettingsAsync(CancellationToken.None);
        check(state.IsBusy && !state.CanOpenSettings, "power settings handoff exposes busy state while pending");
        check(!await state.OpenSettingsAsync(CancellationToken.None) && adapter.OpenCalls == 1,
            "overlapping power settings requests cannot dispatch twice");
        pending.SetResult(true);
        check(await opening && !state.IsBusy && state.CanOpenSettings,
            "accepted power settings handoff clears busy gate and succeeds");

        // Failure and cancellation release the gate without claiming success.
        adapter.Pending = null;
        adapter.Failure = new InvalidOperationException("launcher unavailable");
        check(!await state.OpenSettingsAsync(CancellationToken.None) && !state.IsBusy && state.CanOpenSettings,
            "power settings launch failure is reported and releases busy gate");
        adapter.Failure = null;
        adapter.Pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var cancel = new CancellationTokenSource())
        {
            var canceled = state.OpenSettingsAsync(cancel.Token);
            cancel.Cancel();
            check(!await canceled && !state.IsBusy && state.CanOpenSettings,
                "cancellation of pending power settings handoff releases busy gate without success");
        }
        adapter.Failure = null;
        adapter.Pending = null;

        // Idempotent disposal detaches adapter and blocks further dispatch.
        int callsBeforeDispose = adapter.OpenCalls;
        adapter.Push(new PowerStatusSnapshot(true, true, 40, PowerChargeState.Discharging, false, false));
        state.Dispose();
        state.Dispose();
        Drain(queue);
        check(adapter.Disposed && state.ChargePercent == 75,
            "power view model disposal is idempotent, disposes adapter, and ignores late updates");
        check(!await state.OpenSettingsAsync(CancellationToken.None) && adapter.OpenCalls == callsBeforeDispose,
            "disposed power view model cannot launch Windows power settings");
    }

    private sealed class FakePowerStatusService : IPowerStatusService
    {
        public FakePowerStatusService(PowerStatusSnapshot initial) => Current = initial;

        public PowerStatusSnapshot Current { get; private set; }
        public event EventHandler? Changed;
        public bool Disposed { get; private set; }
        public int OpenCalls { get; private set; }
        public bool Result { get; set; } = true;
        public Exception? Failure { get; set; }
        public TaskCompletionSource<bool>? Pending { get; set; }

        public void Push(PowerStatusSnapshot snapshot)
        {
            Current = snapshot;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public async Task<bool> OpenPowerSettingsAsync(CancellationToken cancellationToken)
        {
            OpenCalls++;
            if (Pending is not null) return await Pending.Task.WaitAsync(cancellationToken);
            if (Failure is not null) throw Failure;
            return Result;
        }

        public void Dispose()
        {
            Disposed = true;
            Changed = null;
        }
    }
}
