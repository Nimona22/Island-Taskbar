using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

internal static class NetworkChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        static void Drain(Queue<Action> queue)
        {
            while (queue.Count > 0) queue.Dequeue()();
        }

        var adapter = new FakeNetworkStatusService(
            new NetworkSnapshot(true, NetworkTransportKind.Wifi, NetworkConnectivityKind.Internet, 5, "Home"));
        var service = new NetworkStatusService(adapter);
        var queue = new Queue<Action>();
        var state = new NetworkStatusViewModel(service, queue.Enqueue);

        check(state.Glyph == "\uE701" && state.AccessibleName == "Wi-Fi connected to Home, signal 5 of 5" &&
            state.TooltipText == "Wi-Fi connected to Home, signal 5 of 5. Open network settings." &&
            !state.IsBusy && state.CanOpenSettings,
            "network view model exposes initial Wi-Fi name, tooltip and full-signal glyph");

        // Wi-Fi bar mapping, including the 4/5 full fan and zero-signal offline edge.
        var barGlyphs = new (int Bars, string Glyph)[] { (4, "\uE701"), (3, "\uE874"), (2, "\uE873"), (1, "\uE872"), (0, "\uF384") };
        foreach (var (bars, glyph) in barGlyphs)
        {
            adapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Wifi, NetworkConnectivityKind.Internet, bars, "Home"));
            Drain(queue);
            check(state.Glyph == glyph && state.AccessibleName.Contains("signal " + bars + " of 5", StringComparison.Ordinal),
                "Wi-Fi signal bars map to expected Windows 11 glyph and accessible value: " + bars);
        }

        // Cellular bar mapping across SignalBars1..5 and SignalNotConnected.
        var cellularGlyphs = new (int Bars, string Glyph)[]
        {
            (5, "\uE870"), (4, "\uE86F"), (3, "\uE86E"), (2, "\uE86D"), (1, "\uE86C"), (0, "\uE871")
        };
        foreach (var (bars, glyph) in cellularGlyphs)
        {
            adapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Cellular, NetworkConnectivityKind.Internet, bars, "Carrier"));
            Drain(queue);
            check(state.Glyph == glyph && state.AccessibleName == "Cellular connected to Carrier",
                "Cellular signal bars map to expected Windows 11 glyph: " + bars);
        }

        adapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Unknown, NetworkConnectivityKind.Internet, 0, null));
        Drain(queue);
        check(state.Glyph == "\uE774" && state.AccessibleName == "Network connected",
            "unknown connected transport uses the Globe network glyph");

        adapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Ethernet, NetworkConnectivityKind.Internet, 0, "Corp"));
        Drain(queue);
        check(state.Glyph == "\uE839" && state.AccessibleName == "Ethernet connected to Corp",
            "Ethernet connection uses its own glyph and transport name");

        adapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Wifi, NetworkConnectivityKind.LimitedInternet, 3, "Cafe"));
        Drain(queue);
        check(state.Glyph == "\uE7BA" && state.AccessibleName.Contains("limited internet access", StringComparison.Ordinal),
            "limited internet access is distinct from a healthy connection");

        adapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Ethernet, NetworkConnectivityKind.NoInternet, 0, null));
        Drain(queue);
        check(state.Glyph == "\uE7BA" && state.AccessibleName == "Ethernet connected without internet",
            "local-only connection reports no internet without inventing a transfer rate");

        adapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Unknown, NetworkConnectivityKind.Disconnected, 0, null));
        Drain(queue);
        check(state.Glyph == "\uF384" && state.AccessibleName == "Not connected",
            "disconnected state is distinct from limited connectivity");

        adapter.Push(NetworkSnapshot.Unavailable);
        Drain(queue);
        check(state.Glyph == "\uF384" && state.AccessibleName == "Network status unavailable" && state.CanOpenSettings,
            "unavailable network state stays honest and still reaches Windows settings");

        // Service normalization: bars clamp and profile whitespace is trimmed.
        adapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Wifi, NetworkConnectivityKind.Internet, 9, "  Home  "));
        Drain(queue);
        check(state.Glyph == "\uE701" && state.AccessibleName == "Wi-Fi connected to Home, signal 5 of 5",
            "external snapshots clamp signal bars and trim the profile name");
        adapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Wifi, NetworkConnectivityKind.Internet, -3, null));
        Drain(queue);
        check(state.Glyph == "\uF384" && state.AccessibleName == "Wi-Fi connected, signal 0 of 5",
            "negative external signal bars clamp to zero without inventing a profile");

        // Multiple notifications: the oldest queued action must read the newest snapshot.
        adapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Wifi, NetworkConnectivityKind.Internet, 1, "Home"));
        adapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Wifi, NetworkConnectivityKind.Internet, 4, "Home"));
        queue.Dequeue()();
        check(state.Glyph == "\uE701" && state.AccessibleName.Contains("signal 4 of 5", StringComparison.Ordinal),
            "oldest queued network notification reads the newest service snapshot");
        Drain(queue);
        check(state.Glyph == "\uE701", "remaining queued network notifications cannot regress state");

        // Settings handoff: single-flight guard while the adapter is pending.
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        adapter.Pending = pending;
        var opening = state.OpenSettingsAsync(CancellationToken.None);
        check(state.IsBusy && !state.CanOpenSettings, "settings handoff exposes busy state while native launch is pending");
        check(!await state.OpenSettingsAsync(CancellationToken.None) && adapter.OpenCalls == 1,
            "overlapping network settings requests cannot dispatch twice");
        pending.SetResult(true);
        check(await opening && !state.IsBusy && state.CanOpenSettings,
            "accepted settings handoff clears the busy gate and is reported as success");

        // Failure releases the gate; cancellation also releases without claiming success.
        adapter.Pending = null;
        adapter.Failure = new InvalidOperationException("adapter unavailable");
        check(!await state.OpenSettingsAsync(CancellationToken.None) && !state.IsBusy && state.CanOpenSettings,
            "settings launch failure is reported and releases the gate");
        adapter.Failure = null;
        adapter.Pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var cancel = new CancellationTokenSource())
        {
            var canceled = state.OpenSettingsAsync(cancel.Token);
            cancel.Cancel();
            check(!await canceled && !state.IsBusy && state.CanOpenSettings,
                "cancellation of a pending settings handoff releases the gate without success");
        }
        adapter.Failure = null;
        adapter.Pending = null;

        // Disposal detaches adapter notifications and blocks new dispatch.
        int callsBeforeDispose = adapter.OpenCalls;
        adapter.Push(new NetworkSnapshot(true, NetworkTransportKind.Ethernet, NetworkConnectivityKind.Internet, 0, "Corp"));
        state.Dispose();
        state.Dispose();
        Drain(queue);
        check(adapter.Disposed, "network view model disposal disposes the adapter");
        check(!await state.OpenSettingsAsync(CancellationToken.None) && adapter.OpenCalls == callsBeforeDispose,
            "disposed network view model cannot launch Windows settings");
    }

    private sealed class FakeNetworkStatusService : INetworkStatusService
    {
        public FakeNetworkStatusService(NetworkSnapshot initial) => Current = initial;

        public NetworkSnapshot Current { get; private set; }
        public event EventHandler? Changed;
        public bool Disposed { get; private set; }
        public int OpenCalls { get; private set; }
        public CancellationToken LastToken { get; private set; }
        public bool Result { get; set; } = true;
        public Exception? Failure { get; set; }
        public TaskCompletionSource<bool>? Pending { get; set; }

        public void Push(NetworkSnapshot snapshot)
        {
            Current = snapshot;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public async Task<bool> OpenNetworkSettingsAsync(CancellationToken cancellationToken)
        {
            OpenCalls++;
            LastToken = cancellationToken;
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
