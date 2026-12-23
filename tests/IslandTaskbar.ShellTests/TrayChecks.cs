using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

internal static class TrayChecks
{
    private static byte[] MakePng(byte tag)
    {
        var bytes = new byte[32];
        byte[] sig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        Array.Copy(sig, bytes, sig.Length);
        bytes[24] = tag;
        return bytes;
    }

    internal static async Task RunAsync(Action<bool, string> check)
    {
        static void Drain(Queue<Action> queue)
        {
            while (queue.Count > 0) queue.Dequeue()();
        }

        // 1. KnownFolder cleanup, executable leaf extraction, and PNG validation.
        check(NotifyIconCorrelation.CleanExecutablePath(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Google\Chrome\Application\chrome.exe")
            == @"ProgramFiles\Google\Chrome\Application\chrome.exe",
            "KnownFolder ProgramFilesX64 GUID prefix is cleaned cleanly");
        check(NotifyIconCorrelation.ExtractExecutableName(@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\Taskmgr.exe") == "taskmgr",
            "executable leaf name extracts lowercase basename from KnownFolder path");
        byte[] pngA = MakePng(1);
        byte[] pngB = MakePng(2);
        byte[] pngC = MakePng(3);
        check(NotifyIconCorrelation.IsValidPng(pngA) && !NotifyIconCorrelation.IsValidPng(new byte[] { 1, 2, 3 }) &&
            !NotifyIconCorrelation.IsValidPng(null),
            "PNG validator accepts valid PNG signatures and rejects short or non-PNG data");

        // 2. Deterministic correlation: exact GUID, exact/prefix tooltip, dynamic tooltip, stale exclusion, ambiguity.
        var entries = new List<NotifyIconEntry>
        {
            new("k_bt", @"{F38BF404-1D43-42F2-9305-67DE0B28FC23}\explorer.exe", "explorer", null,
                "{6DA68F06-00F1-4E6E-8158-7F1FFD4F9DB9}", true, pngA, IsProcessRunning: true),
            new("k_sec", @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\SecurityHealthSystray.exe", "securityhealthsystray", null,
                "{BA82E2DC-F405-47AD-B032-CF0FAA0E3933}", false, pngB, IsProcessRunning: true),
            new("k_wh", @"C:\Program Files\Windhawk\windhawk.exe", "windhawk", "Windhawk", null, null, pngC, IsProcessRunning: true),
            new("k_tm", @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\Taskmgr.exe", "taskmgr", "Task Manager", null, false, pngA, IsProcessRunning: true),
            new("k_chrome", @"{6D809377-6AF0-444B-8957-A3773F02200E}\Google\Chrome\Application\chrome.exe", "chrome", "", null, null, pngB, IsProcessRunning: true),
            new("k_stale", @"C:\Users\App\OneDrive.exe", "onedrive", "OneDrive - Personal", null, true, pngC, IsProcessRunning: false),
            new("k_amb1", @"C:\Apps\Helper.exe", "helper", "", null, false, pngA, IsProcessRunning: true),
            new("k_amb2", @"C:\Apps\Helper.exe", "helper", "", null, false, pngB, IsProcessRunning: true),
            new("k_promo1", @"C:\Apps\Sync.exe", "sync", "", null, true, pngA, IsProcessRunning: true),
            new("k_promo2", @"C:\Apps\Sync.exe", "sync", "", null, false, pngB, IsProcessRunning: true)
        };

        check(NotifyIconCorrelation.Match("Bluetooth Devices", false, entries)?.KeyName == "k_bt",
            "exact Windows Bluetooth IconGuid correlates reliably");
        check(NotifyIconCorrelation.Match(" Windows Security - No actions needed.", true, entries)?.KeyName == "k_sec",
            "exact Windows Security IconGuid correlates reliably despite leading whitespace");
        check(NotifyIconCorrelation.Match("Windhawk", true, entries)?.KeyName == "k_wh",
            "exact InitialTooltip match resolves active tray app");
        check(NotifyIconCorrelation.Match("Task Manager CPU 63%\nMemory 82%\nDisk 1%\nNetwork 0%", true, entries)?.KeyName == "k_tm",
            "prefix InitialTooltip match correlates live multi-line Task Manager tooltip");
        check(NotifyIconCorrelation.Match(" Open Gemini in Chrome", true, entries)?.KeyName == "k_chrome",
            "dynamic tooltip fallback correlates executable token when InitialTooltip is empty");
        check(NotifyIconCorrelation.Match("OneDrive - Personal", false, entries) is null,
            "stale non-running NotifyIconSettings entry is excluded from correlation");
        check(NotifyIconCorrelation.Match("Helper status", true, entries) is null,
            "ambiguous multi-icon entries with distinct PNGs return null instead of guessing wrong icon");
        check(NotifyIconCorrelation.Match("Sync running", false, entries)?.KeyName == "k_promo1" &&
            NotifyIconCorrelation.Match("Sync running", true, entries)?.KeyName == "k_promo2",
            "promotion state disambiguates pinned versus overflow entries for the same executable");

        const string healthy = "Windows Security - No actions needed.";
        const string warning = "Windows Security - Actions recommended.";
        var stale = entries[1] with { InitialTooltip = warning };
        var clean = stale with { InitialTooltip = healthy, IconPng = pngC, IsPromoted = true };
        TrayItemSnapshot Security(string live, params NotifyIconEntry[] candidates) =>
            NotifyIconCorrelation.BuildSnapshots(new[] { (live, true) }, candidates)[0];
        var shield = Security(healthy, stale);
        check(shield is { IconPng: null, IconHash: null, FallbackGlyph: "\uEA18" } &&
            Security(healthy, entries[1]).IconPng is null, "healthy Security rejects stale and legacy warnings");
        check(Security(healthy, stale, clean).IconPng == pngC && Security(warning, clean, stale).IconPng == pngB,
            "Security prefers live state over promotion");
        check(Security(warning).FallbackGlyph == "\uE7BA", "missing Security warning PNG retains warning glyph");
        var securityItem = new TrayItemViewModel(shield);
        bool glyphChanged = false;
        securityItem.PropertyChanged += (_, args) => glyphChanged |= args.PropertyName == nameof(securityItem.FallbackGlyph);
        securityItem.Update(shield with { FallbackGlyph = "\uE7BA" });
        check(glyphChanged && securityItem.FallbackGlyph == "\uE7BA", "glyph-only update notifies bindings");

        var built = NotifyIconCorrelation.BuildSnapshots(
            new[] { ("Windhawk", true), ("Windhawk", true), ("Custom App", true) }, entries);
        check(built.Count == 3 && built[0].Id == "overflow:k_wh" && built[1].Id == "overflow:k_wh#1" &&
            built[2].IconPng is null && built[2].IconHash is null,
            "snapshot builder disambiguates duplicate IDs and leaves unmatched items with clean fallback");

        // 2b. Semantic fallback glyphs & executable-icon PNG fallback when IconSnapshot is missing.
        check(NotifyIconCorrelation.ResolveFallbackGlyph("Bluetooth Devices") == "\uE702"
            && NotifyIconCorrelation.ResolveFallbackGlyph("Safely Remove Hardware and Eject Media") == "\uE88E"
            && NotifyIconCorrelation.ResolveFallbackGlyph("USB drive") == "\uE88E"
            && NotifyIconCorrelation.ResolveFallbackGlyph("Input Indicator") == "\uE765"
            && NotifyIconCorrelation.ResolveFallbackGlyph("Touch Keyboard") == "\uE765"
            && NotifyIconCorrelation.ResolveFallbackGlyph("Microphone in use") == "\uE720"
            && NotifyIconCorrelation.ResolveFallbackGlyph("Your location is currently in use") == "\uE81D"
            && NotifyIconCorrelation.ResolveFallbackGlyph("Unknown Utility") == "\uE7E7",
            "semantic fallback glyphs map Bluetooth, USB, Keyboard, Microphone, Location, and generic items accurately");

        string? resolvedPf = NotifyIconCorrelation.ResolveExecutablePath(@"{6D809377-6AF0-444B-8957-A3773F02200E}\App\app.exe");
        check(!string.IsNullOrWhiteSpace(resolvedPf) && !resolvedPf.StartsWith("{", StringComparison.Ordinal) &&
            resolvedPf.EndsWith(@"App\app.exe", StringComparison.OrdinalIgnoreCase),
            "ResolveExecutablePath expands KnownFolder GUID prefixes to real filesystem paths");

        byte[] encodedPng = NotifyIconCorrelation.EncodeBgraAsPng(2, 2, new byte[16]
        {
            255, 0, 0, 255,   0, 255, 0, 255,
            0, 0, 255, 255,   255, 255, 255, 255
        })!;
        check(NotifyIconCorrelation.IsValidPng(encodedPng),
            "EncodeBgraAsPng produces a valid PNG payload");

        var missingPngEntries = new List<NotifyIconEntry>
        {
            new("k_wh_nopng", @"C:\Program Files\Windhawk\windhawk.exe", "windhawk", "Windhawk", null, null, null, IsProcessRunning: true),
            new("k_bt_nopng", @"{F38BF404-1D43-42F2-9305-67DE0B28FC23}\explorer.exe", "explorer", null,
                "{6DA68F06-00F1-4E6E-8158-7F1FFD4F9DB9}", true, null, IsProcessRunning: true)
        };
        int providerCalls = 0;
        var exeFallbackSnapshots = NotifyIconCorrelation.BuildSnapshots(
            new[] { ("Windhawk", true), ("Bluetooth Devices", false) },
            missingPngEntries,
            path => { providerCalls++; return encodedPng; });
        check(providerCalls == 1
            && exeFallbackSnapshots[0].IconPng == encodedPng
            && !string.IsNullOrEmpty(exeFallbackSnapshots[0].IconHash)
            && exeFallbackSnapshots[1].IconPng is null
            && exeFallbackSnapshots[1].FallbackGlyph == "\uE702",
            "BuildSnapshots extracts executable icon fallback when IconSnapshot is missing and skips explorer.exe system items");

        var updatingItem = new TrayItemViewModel(built[2]);
        var updatedProps = new HashSet<string>(StringComparer.Ordinal);
        updatingItem.PropertyChanged += (_, args) => { if (args.PropertyName is not null) updatedProps.Add(args.PropertyName); };
        updatingItem.Update(built[2] with { IconPng = encodedPng, IconHash = NotifyIconCorrelation.ComputeIconHash(encodedPng), FallbackGlyph = "\uE702" });
        check(updatingItem.HasIconPng && updatedProps.Contains(nameof(TrayItemViewModel.IconPng))
            && updatedProps.Contains(nameof(TrayItemViewModel.IconHash))
            && updatedProps.Contains(nameof(TrayItemViewModel.FallbackGlyph)),
            "TrayItemViewModel notifies bindings when IconPng, IconHash, or FallbackGlyph change");

        // 3. TrayService + TrayViewModel refresh, reconciliation, coalescing, invoke, overflow, unavailable, disposal.
        var adapter = new FakeTrayService(TraySnapshot.Empty);
        var service = new TrayService(adapter);
        var queue = new Queue<Action>();
        var vm = new TrayViewModel(service, queue.Enqueue);

        check(adapter.RefreshCalls == 0,
            "tray adapter is not refreshed while Taskbar is still unopened");
        check(!vm.HasItems && vm.Items.Count == 0 && !vm.IsBusy && vm.CanInteract && !vm.HasStatus,
            "tray view model starts cleanly empty before first refresh");

        var item1 = new TrayItemSnapshot("pinned:k_bt", "Bluetooth Devices", "Bluetooth Devices", false, null, pngA, NotifyIconCorrelation.ComputeIconHash(pngA));
        var item2 = new TrayItemSnapshot("overflow:k_tm", "Task Manager CPU 49%\nMemory 82%", "Task Manager CPU 49%", true, null, pngB, NotifyIconCorrelation.ComputeIconHash(pngB));
        var item3 = new TrayItemSnapshot("overflow:custom", "Custom App", "Custom App", true, null, null, null);
        adapter.NextSnapshot = new TraySnapshot(true, new[] { item1, item2, item3 }, null);

        await vm.RefreshAsync(CancellationToken.None);
        Drain(queue);
        check(adapter.RefreshCalls == 1,
            "first Taskbar refresh lazily initializes the tray adapter exactly once");
        check(vm.HasItems && vm.Items.Count == 3 && vm.Items[0].HasIconPng && !vm.Items[2].HasIconPng &&
            vm.Items[1].AccessibleName == "Task Manager CPU 49%, Memory 82%, system tray item",
            "tray refresh populates items, validates PNG presence, and formats single-line accessible names");

        // Coalescing unchanged snapshot produces no redundant service Changed event.
        int serviceChanges = 0;
        service.Changed += (_, _) => serviceChanges++;
        await vm.RefreshAsync(CancellationToken.None);
        Drain(queue);
        check(serviceChanges == 0, "identical tray snapshot is coalesced without redundant service change notifications");

        // Live tooltip update updates existing item in place without recreating it.
        var existingTm = vm.Items[1];
        var updatedTm = item2 with { Tooltip = "Task Manager CPU 76%\nMemory 82%", DisplayName = "Task Manager CPU 76%" };
        adapter.NextSnapshot = new TraySnapshot(true, new[] { item1, updatedTm }, null);
        await vm.RefreshAsync(CancellationToken.None);
        Drain(queue);
        check(serviceChanges == 1 && vm.Items.Count == 2 && ReferenceEquals(vm.Items[1], existingTm) &&
            vm.Items[1].DisplayName == "Task Manager CPU 76%",
            "tray reconciliation updates live tooltip in place and removes vanished items");

        // Single-flight invoke + post-invoke refresh.
        var pendingInvoke = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        adapter.PendingInvoke = pendingInvoke;
        int refreshesBeforeInvoke = adapter.RefreshCalls;
        var invoking = vm.InvokeItemAsync("pinned:k_bt", CancellationToken.None);
        Drain(queue);
        check(vm.IsBusy && !vm.CanInteract, "tray invoke exposes busy state while UIA call is pending");
        check(!await vm.InvokeItemAsync("overflow:k_tm", CancellationToken.None) && adapter.InvokeCalls == 1,
            "overlapping tray item invocations cannot dispatch twice");
        check(!await vm.OpenWindowsOverflowAsync(CancellationToken.None) && adapter.OverflowCalls == 0,
            "overflow fallback cannot dispatch while a tray item invoke is in flight");
        pendingInvoke.SetResult(true);
        check(await invoking, "accepted tray item invoke returns true");
        Drain(queue);
        check(!vm.IsBusy && vm.CanInteract && !vm.HasStatus && adapter.RefreshCalls == refreshesBeforeInvoke + 1,
            "successful tray invoke clears busy gate and triggers post-activation refresh");

        // Failed invoke and overflow fallback error handling.
        adapter.PendingInvoke = null;
        adapter.InvokeResult = false;
        check(!await vm.InvokeItemAsync("pinned:k_bt", CancellationToken.None),
            "failed tray item invoke returns false");
        Drain(queue);
        check(vm.HasStatus && vm.StatusText.Contains("More tray options", StringComparison.Ordinal),
            "failed tray item invoke points user honestly to More tray options fallback");

        adapter.OverflowResult = true;
        check(await vm.OpenWindowsOverflowAsync(CancellationToken.None),
            "overflow fallback invokes Windows Show Hidden Icons chevron");
        Drain(queue);
        check(!vm.HasStatus && adapter.OverflowCalls == 1,
            "successful overflow fallback clears stale tray status");

        adapter.OverflowFailure = new InvalidOperationException("overflow unavailable");
        check(!await vm.OpenWindowsOverflowAsync(CancellationToken.None),
            "overflow adapter exception is caught without crashing");
        Drain(queue);
        check(!vm.IsBusy && vm.CanInteract && vm.HasStatus,
            "overflow failure releases busy gate and reports honest status");
        adapter.OverflowFailure = null;

        // Unavailable snapshot & recovery.
        adapter.RefreshFailure = new InvalidOperationException("uia failed");
        await vm.RefreshAsync(CancellationToken.None);
        Drain(queue);
        check(!vm.HasItems && vm.HasStatus && vm.StatusText.Contains("could not be read", StringComparison.Ordinal),
            "adapter refresh error transitions cleanly to honest unavailable status");
        adapter.RefreshFailure = null;
        adapter.NextSnapshot = new TraySnapshot(true, new[] { item1 }, null);
        await vm.RefreshAsync(CancellationToken.None);
        Drain(queue);
        check(vm.HasItems && vm.Items.Count == 1, "tray view model recovers cleanly on subsequent refresh");

        // Idempotent disposal.
        int callsBeforeDispose = adapter.InvokeCalls + adapter.OverflowCalls;
        vm.Dispose();
        vm.Dispose();
        check(adapter.Disposed, "tray view model disposal is idempotent and disposes adapter");
        check(!await vm.InvokeItemAsync("pinned:k_bt", CancellationToken.None) &&
            !await vm.OpenWindowsOverflowAsync(CancellationToken.None) &&
            adapter.InvokeCalls + adapter.OverflowCalls == callsBeforeDispose,
            "disposed tray view model rejects further invoke and overflow requests");

        var unopenedAdapter = new FakeTrayService(TraySnapshot.Empty);
        using (var unopenedVm = new TrayViewModel(new TrayService(unopenedAdapter), queue.Enqueue))
        {
            check(unopenedAdapter.RefreshCalls == 0,
                "unopened tray view model does not start adapter refreshes");
        }
        check(unopenedAdapter.RefreshCalls == 0 && unopenedAdapter.Disposed,
            "unopened tray adapter disposes cleanly with zero refreshes");
    }

    private sealed class FakeTrayService : ITrayService
    {
        public FakeTrayService(TraySnapshot initial) => NextSnapshot = initial;

        public TraySnapshot NextSnapshot { get; set; }
        public int RefreshCalls { get; private set; }
        public int InvokeCalls { get; private set; }
        public int OverflowCalls { get; private set; }
        public bool InvokeResult { get; set; } = true;
        public bool OverflowResult { get; set; } = true;
        public Exception? RefreshFailure { get; set; }
        public Exception? OverflowFailure { get; set; }
        public TaskCompletionSource<bool>? PendingInvoke { get; set; }
        public bool Disposed { get; private set; }

        public Task<TraySnapshot> RefreshAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RefreshCalls++;
            if (RefreshFailure is not null) throw RefreshFailure;
            return Task.FromResult(NextSnapshot);
        }

        public async Task<bool> InvokeItemAsync(string itemId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InvokeCalls++;
            if (PendingInvoke is not null) return await PendingInvoke.Task.WaitAsync(cancellationToken);
            return InvokeResult;
        }

        public Task<bool> OpenWindowsOverflowAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OverflowCalls++;
            if (OverflowFailure is not null) throw OverflowFailure;
            return Task.FromResult(OverflowResult);
        }

        public void Dispose() => Disposed = true;
    }
}
