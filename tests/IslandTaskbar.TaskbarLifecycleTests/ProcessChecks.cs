using System.Diagnostics;
using System.Text.Json;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

internal static class ProcessChecks
{
    internal static HashSet<int> HelperPids()
    {
        var ids = new HashSet<int>();
        foreach (var process in Process.GetProcessesByName("IslandTaskbar.RecoveryHelper"))
            using (process) ids.Add(process.Id);
        return ids;
    }

    internal static Process CaptureHelper(HashSet<int> before)
    {
        int id = HelperPids().Except(before).Single();
        var process = Process.GetProcessById(id);
        _ = process.Handle; // Retain the process object so exit status survives PID retirement.
        return process;
    }

    internal static async Task CheckHelperExitAsync(Process helper, string scenario)
    {
        await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        if (helper.ExitCode != 0) throw new Exception($"FAIL: {scenario}: HelperExitCode == 0 (actual {helper.ExitCode}).");
        Console.WriteLine($"PASS: {scenario}: HelperExitCode == 0.");
    }
    internal static async Task WorkerAsync(string[] args)
    {
        string mode = args[1], prefix = args[2], helper = args[3];
        uint autoHide = uint.Parse(args[4]);
        nint[] handles = args.Skip(5).Select(item => (nint)long.Parse(item)).ToArray();
        var native = new Win32TaskbarVisibilityController(handles, autoHide);
        var boundary = new InterruptedBoundary(native, mode, prefix);
        await using var owner = new TaskbarLifecycleService(boundary, new TaskbarRecoveryAgent(helper));
        var acquired = await owner.AcquireAsync();
        if (!acquired.Succeeded) throw new InvalidOperationException(acquired.Message);
        await File.WriteAllTextAsync(prefix + ".owned", "owned");
        if (mode == "restore-partial")
        {
            var restored = await owner.RestoreAsync();
            if (!restored.Succeeded) throw new InvalidOperationException(restored.Message);
        }
        else
        {
            while (!File.Exists(prefix + ".stop")) await Task.Delay(20);
            var restored = await owner.RestoreAsync();
            if (!restored.Succeeded) throw new InvalidOperationException(restored.Message);
        }
    }

    internal static async Task CaptureRaceAsync(string helper)
    {
        using var host = new SurrogateWindowHost(true, true);
        await using var first = new TaskbarLifecycleService(new Win32TaskbarVisibilityController(host.Handles),
            new TaskbarRecoveryAgent(helper));
        if (!(await first.AcquireAsync()).Succeeded) throw new Exception("Capture-race setup could not acquire surrogates.");
        var delayed = new DelayedCapture(new Win32TaskbarVisibilityController(host.Handles));
        await using var second = new TaskbarLifecycleService(delayed, new TaskbarRecoveryAgent(helper));
        Task<TaskbarLifecycleResult> acquisition = second.AcquireAsync();
        TaskbarLifecycleResult result;
        try
        {
            await delayed.Captured.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (!(await first.RestoreAsync()).Succeeded || !host.Visible(0) || !host.Visible(1))
                throw new Exception("First owner did not restore the original visible state.");
        }
        finally { delayed.Resume.Set(); }
        result = await acquisition.WaitAsync(TimeSpan.FromSeconds(15));
        if (result.Succeeded || second.OwnsVisibility || !host.Visible(0) || !host.Visible(1))
            throw new Exception("FAIL: a contender must refuse its stale hidden snapshot after the original owner restores and releases exclusivity.");
        Console.WriteLine("PASS: stale competing capture is refused before hiding and preserves the first owner's restored visibility.");
        if (!(await second.RestoreAsync()).Succeeded || !host.Visible(0) || !host.Visible(1))
            throw new Exception("FAIL: refusal cleanup must not apply the stale hidden snapshot.");
        Console.WriteLine("PASS: stale-capture refusal cleanup never restores another transaction's hidden state.");
    }

    private sealed class DelayedCapture(Win32TaskbarVisibilityController native) : ITaskbarVisibilityController
    {
        public TaskCompletionSource Captured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Resume { get; } = new();
        public TaskbarVisibilityState Capture()
        {
            var state = native.Capture();
            Captured.TrySetResult();
            if (!Resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Delayed capture did not resume.");
            return state;
        }
        public void Protect(TaskbarVisibilityState state) => native.Protect(state);
        public TaskbarLifecycleResult ReleaseProtection(TaskbarVisibilityState state) => native.ReleaseProtection(state);
        public void SetVisible(TaskbarVisibilityState state, TaskbarWindowState window, bool visible) => native.SetVisible(state, window, visible);
        public bool AreHidden(TaskbarVisibilityState state) => native.AreHidden(state);
        public bool HasWindowSetChanged(TaskbarVisibilityState state) => native.HasWindowSetChanged(state);
        public TaskbarLifecycleResult Restore(TaskbarVisibilityState state, bool releaseOwnership) => native.Restore(state, releaseOwnership);
    }

    internal static async Task RunAsync(string helper, string evidence)
    {
        int checks = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new Exception("FAIL: " + name);
            checks++; Console.WriteLine("PASS: " + name);
        }
        var nativeBefore = new Win32TaskbarVisibilityController().Capture(); // Read-only: no protect/hide/restore.
        {
            using var self = Process.GetCurrentProcess();
            var start = new ProcessStartInfo(helper) { UseShellExecute = false, CreateNoWindow = true };
            foreach (string value in new[] { "--watch", "unused-identity-test-" + Guid.NewGuid().ToString("N"),
                self.Id.ToString(), (self.StartTime.ToUniversalTime().Ticks + 1).ToString() }) start.ArgumentList.Add(value);
            using var candidate = Process.Start(start) ?? throw new IOException("Identity-refusal helper did not start.");
            await candidate.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Check(candidate.ExitCode == 3, "helper rejects a PID with the wrong process creation identity before readiness");
        }
        using (var host = new SurrogateWindowHost(true))
        {
            string prefix = Path.Combine(evidence, "without-helper-" + Guid.NewGuid().ToString("N"));
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            foreach (string value in new[] { "--unprotected-probe", ((long)host.Handles[0]).ToString(), prefix }) start.ArgumentList.Add(value);
            using var child = Process.Start(start) ?? throw new IOException("Negative-control child did not start.");
            TaskbarVisibilityState? snapshot = null;
            try
            {
                await WaitAsync(() => File.Exists(prefix + ".hidden") || child.HasExited);
                if (child.HasExited) throw new IOException("Negative-control child exited before hiding its surrogate.");
                snapshot = JsonSerializer.Deserialize<TaskbarVisibilityState>(await File.ReadAllTextAsync(prefix + ".snapshot.json"));
                Check(!host.Visible(0), "negative control observes an actual cross-process hidden surrogate without a helper");
                child.Kill();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Delay(200);
                Check(!host.Visible(0), "SPIKE-002 negative control: the window stays hidden after force-kill; Windows did not restore it");
                Check(new Win32TaskbarVisibilityController(host.Handles).Restore(snapshot!, true).Succeeded && host.Visible(0),
                    "the independent harness restores the negative control's exact original state");
                await File.WriteAllTextAsync(prefix + ".result.txt", $"KilledPid={child.Id}\nStayedHiddenWithoutHelper=true\nHarnessRestoredOriginalVisibility=true\n");
            }
            finally
            {
                if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); }
                if (snapshot is not null) new Win32TaskbarVisibilityController(host.Handles).Restore(snapshot, true);
            }
        }
        foreach (bool visible in new[] { false, true })
        foreach (uint autoHide in new uint[] { 0, 1 })
        {
            using var host = new SurrogateWindowHost(visible, !visible);
            var native = new Win32TaskbarVisibilityController(host.Handles, autoHide);
            var helpersBefore = HelperPids();
            await using var owner = new TaskbarLifecycleService(native, new TaskbarRecoveryAgent(helper));
            Check((await owner.AcquireAsync()).Succeeded && owner.OwnsVisibility && !host.Visible(0) && !host.Visible(1),
                $"real HWND takeover hides mixed original states; surrogate auto-hide flags={autoHide}");
            using var recoveryHelper = CaptureHelper(helpersBefore);
            Check((await owner.RestoreAsync()).Succeeded && host.Visible(0) == visible && host.Visible(1) == !visible,
                "real HWND normal restoration exactly matches both original visibility states");
            await CheckHelperExitAsync(recoveryHelper, $"normal restore, auto-hide={autoHide}, visible={visible}");
            checks++;
            Check((await owner.RestoreAsync()).Succeeded, "real HWND repeated restoration is safe");
        }
        using (var host = new SurrogateWindowHost(true, false))
        {
            await using var owner = new TaskbarLifecycleService(new Win32TaskbarVisibilityController(host.Handles),
                new TaskbarRecoveryAgent(Path.Combine(evidence, "missing-helper.exe")));
            var result = await owner.AcquireAsync();
            Check(!result.Succeeded && !owner.OwnsVisibility && host.Visible(0) && !host.Visible(1),
                "actual helper executable startup failure leaves original windows unchanged");
        }
        using (var host = new SurrogateWindowHost(true, false))
        {
            await using var owner = new TaskbarLifecycleService(new Win32TaskbarVisibilityController(host.Handles),
                new TaskbarRecoveryAgent(Environment.ProcessPath!));
            Check(!(await owner.AcquireAsync()).Succeeded && !owner.OwnsVisibility && host.Visible(0) && !host.Visible(1),
                "a started helper with an invalid readiness response cannot authorize hiding");
        }
        using (var host = new SurrogateWindowHost(true, true))
        {
            await using var first = new TaskbarLifecycleService(new Win32TaskbarVisibilityController(host.Handles), new TaskbarRecoveryAgent(helper));
            await using var second = new TaskbarLifecycleService(new Win32TaskbarVisibilityController(host.Handles), new TaskbarRecoveryAgent(helper));
            Check((await first.AcquireAsync()).Succeeded, "exclusive-ownership setup acquires surrogate windows");
            Check(!(await second.AcquireAsync()).Succeeded && !second.OwnsVisibility && !host.Visible(0) && !host.Visible(1),
                "a competing helper is refused without changing the active owner's windows");
            Check((await first.RestoreAsync()).Succeeded && host.Visible(0) && host.Visible(1),
                "the original owner still restores exactly after a competing acquisition fails");
        }
        using (var host = new SurrogateWindowHost(true, false))
        {
            var native = new Win32TaskbarVisibilityController(host.Handles);
            var snapshot = native.Capture();
            native.Protect(snapshot);
            native.SetVisible(snapshot, snapshot.Windows[0], false);
            host.Destroy(1);
            Check(native.Restore(snapshot, true).Succeeded && host.Visible(0),
                "destroyed HWND is skipped while remaining captured windows restore");
        }
        using (var host = new SurrogateWindowHost(false, false))
        {
            var native = new Win32TaskbarVisibilityController(host.Handles);
            var snapshot = native.Capture();
            var substituted = snapshot with { Windows = [snapshot.Windows[0] with { Handle = (long)host.Handles[1], WasVisible = true }] };
            Check(!native.Restore(substituted, true).Succeeded && !host.Visible(1),
                "matching PID/class/thread without the transaction marker cannot mutate a substituted HWND");
        }
        foreach (string mode in new[] { "owned", "acquire-partial", "restore-partial" })
        {
            using var host = new SurrogateWindowHost(true, true);
            string prefix = Path.Combine(evidence, mode + "-" + Guid.NewGuid().ToString("N"));
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string item in new[] { "--worker", mode, prefix, helper, "1" }.Concat(host.Handles.Select(item => ((long)item).ToString())))
                start.ArgumentList.Add(item);
            var helpersBefore = HelperPids();
            using var main = Process.Start(start) ?? throw new InvalidOperationException("Surrogate main process failed to start.");
            var output = main.StandardOutput.ReadToEndAsync();
            var errors = main.StandardError.ReadToEndAsync();
            try
            {
                string ready = prefix + (mode == "owned" ? ".owned" : ".partial");
                await WaitAsync(() => File.Exists(ready) || main.HasExited);
                if (main.HasExited) throw new Exception("Surrogate main exited before its crash point: " + await errors);
                using var recoveryHelper = CaptureHelper(helpersBefore);
                Check(mode == "restore-partial" ? host.Visible(0) && !host.Visible(1) : !host.Visible(0),
                    mode + ": observed actual intermediate native window state before forced termination");
                main.Kill(); // The exact process created above. Its independently spawned recovery helper remains alive.
                await main.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                await WaitAsync(() => host.Visible(0) && host.Visible(1));
                Check(host.Visible(0) && host.Visible(1), mode + ": independent helper restored both windows after force-kill");
                await CheckHelperExitAsync(recoveryHelper, mode);
                checks++;
                await File.WriteAllTextAsync(prefix + ".result.txt", $"MainPid={main.Id}\nExitCode={main.ExitCode}\nBothOriginalWindowsVisible=true\n");
            }
            finally
            {
                if (!main.HasExited) { main.Kill(); await main.WaitForExitAsync(); }
                await File.WriteAllTextAsync(prefix + ".stdout.txt", await output);
                await File.WriteAllTextAsync(prefix + ".stderr.txt", await errors);
            }
        }
        var nativeAfter = new Win32TaskbarVisibilityController().Capture();
        Check(nativeBefore.AppBarState == nativeAfter.AppBarState && nativeBefore.Windows.Select(item => (item.Handle, item.WasVisible))
                .SequenceEqual(nativeAfter.Windows.Select(item => (item.Handle, item.WasVisible))),
            "actual Windows taskbar visibility and auto-hide flags are unchanged by the entire surrogate suite");
        Console.WriteLine($"{checks} native surrogate/process checks passed.");
    }

    internal static async Task DelayedStartupAcquisitionAsync(string helper)
    {
        nint[] liveHandles = Array.Empty<nint>();
        var visibility = new Win32TaskbarVisibilityController(discoverSurrogates: () => Volatile.Read(ref liveHandles));

        await using (var immediate = new TaskbarLifecycleService(visibility, new TaskbarRecoveryAgent(helper)))
        {
            var refused = await immediate.AcquireAsync();
            if (refused.Succeeded || immediate.OwnsVisibility)
                throw new Exception("FAIL: default AcquireAsync() must fail immediately when taskbar windows are absent.");
            Console.WriteLine("PASS: default AcquireAsync(waitForWindows: false) still refuses immediately when taskbar windows are absent.");
        }

        await using var owner = new TaskbarLifecycleService(visibility, new TaskbarRecoveryAgent(helper));
        var acquireTask = owner.AcquireAsync(waitForWindows: true);
        await Task.Delay(300);
        if (acquireTask.IsCompleted)
            throw new Exception("FAIL: AcquireAsync(waitForWindows: true) completed before delayed surrogate windows appeared.");

        using var host = new SurrogateWindowHost(true, true);
        Volatile.Write(ref liveHandles, host.Handles);
        var acquired = await acquireTask.WaitAsync(TimeSpan.FromSeconds(15));
        if (!acquired.Succeeded || !owner.OwnsVisibility || host.Visible(0) || host.Visible(1))
            throw new Exception($"FAIL: AcquireAsync(waitForWindows: true) failed to acquire delayed surrogate windows ({acquired.Message}).");
        Console.WriteLine("PASS: AcquireAsync(waitForWindows: true) waits for delayed surrogate windows and acquires verified recovery protection.");

        var restored = await owner.RestoreAsync();
        if (!restored.Succeeded || owner.OwnsVisibility || !host.Visible(0) || !host.Visible(1))
            throw new Exception($"FAIL: delayed-startup restoration failed ({restored.Message}).");
        Console.WriteLine("PASS: delayed-startup acquisition restores exact surrogate visibility cleanly.");
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }

    internal static async Task QueuedHideAsync(string helper, string evidence)
    {
        Directory.CreateDirectory(evidence);
        using var host = new SurrogateWindowHost(true, true);
        string prefix = Path.Combine(evidence, "queued-hide-" + Guid.NewGuid().ToString("N"));
        Action resume = host.BlockPump();
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string value in new[] { "--worker", "queued-hide", prefix, helper, "1" }.Concat(host.Handles.Select(item => ((long)item).ToString())))
            start.ArgumentList.Add(value);
        var helpersBefore = HelperPids();
        using var main = Process.Start(start) ?? throw new IOException("Queued-hide child did not start.");
        try
        {
            await WaitAsync(() => File.Exists(prefix + ".partial") || main.HasExited);
            if (main.HasExited) throw new IOException("Queued-hide child exited before sending native input.");
            using var recoveryHelper = CaptureHelper(helpersBefore);
            var snapshot = JsonSerializer.Deserialize<TaskbarVisibilityState>(await File.ReadAllTextAsync(prefix + ".snapshot.json"))!;
            bool pendingAtKill = host.Visible(0);
            main.Kill();
            await main.WaitForExitAsync();
            var deadline = Stopwatch.StartNew();
            while (host.HasProperty(snapshot.OwnershipProperty, 0) && deadline.Elapsed < TimeSpan.FromSeconds(2)) await Task.Delay(20);
            bool releasedBeforePump = !host.HasProperty(snapshot.OwnershipProperty, 0);
            resume();
            await Task.Delay(400);
            if (!host.Visible(0) || !host.Visible(1))
                throw new Exception($"FAIL: queued native hide survived main termination after recovery finished. PendingAtKill={pendingAtKill}, HelperReleasedBeforePump={releasedBeforePump}.");
            Console.WriteLine($"PASS: termination while the surrogate message pump is blocked restores final original state (HideStillPendingAtKill={pendingAtKill}, HelperReleasedBeforePump={releasedBeforePump}).");
            await CheckHelperExitAsync(recoveryHelper, "queued-hide");
        }
        finally
        {
            resume();
            if (!main.HasExited) { main.Kill(); await main.WaitForExitAsync(); }
        }
    }

    private sealed class InterruptedBoundary(Win32TaskbarVisibilityController native, string mode, string prefix) : ITaskbarVisibilityController
    {
        private int _hidden;
        public TaskbarVisibilityState Capture()
        {
            var state = native.Capture();
            if (mode == "queued-hide") File.WriteAllText(prefix + ".snapshot.json", JsonSerializer.Serialize(state));
            return state;
        }
        public void Protect(TaskbarVisibilityState state) => native.Protect(state);
        public TaskbarLifecycleResult ReleaseProtection(TaskbarVisibilityState state) => native.ReleaseProtection(state);
        public bool AreHidden(TaskbarVisibilityState state) => native.AreHidden(state);
        public bool HasWindowSetChanged(TaskbarVisibilityState state) => native.HasWindowSetChanged(state);
        public void SetVisible(TaskbarVisibilityState state, TaskbarWindowState window, bool visible)
        {
            if (mode == "queued-hide")
            {
                if (!PInvoke.ShowWindowAsync((HWND)(nint)window.Handle, SHOW_WINDOW_CMD.SW_HIDE))
                    throw new IOException("The queued native hide request was refused.");
                BlockAtCrashPoint();
            }
            native.SetVisible(state, window, visible);
            if (mode == "acquire-partial" && ++_hidden == 1) BlockAtCrashPoint();
        }
        public TaskbarLifecycleResult Restore(TaskbarVisibilityState state, bool releaseOwnership)
        {
            if (mode == "restore-partial")
            {
                native.SetVisible(state, state.Windows[0], state.Windows[0].WasVisible);
                BlockAtCrashPoint();
            }
            return native.Restore(state, releaseOwnership);
        }
        private void BlockAtCrashPoint()
        {
            File.WriteAllText(prefix + ".partial", "native intermediate state observed; waiting for parent force-kill");
            Thread.Sleep(Timeout.Infinite);
        }
    }
}
