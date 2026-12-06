using System.Diagnostics;
using System.Text.Json;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Services;

internal static class RestartProcessChecks
{
    internal static async Task WorkerAsync(string[] args)
    {
        string helper = args[1], prefix = args[2];
        nint[] original = args.Skip(3).Take(2).Select(value => (nint)long.Parse(value)).ToArray();
        nint[] replacement = args.Skip(5).Take(2).Select(value => (nint)long.Parse(value)).ToArray();
        nint[] current = original;
        var visibility = new Win32TaskbarVisibilityController(discoverSurrogates: () => Volatile.Read(ref current));
        await using var owner = new TaskbarLifecycleService(visibility, new TaskbarRecoveryAgent(helper));
        var acquired = await owner.AcquireAsync();
        if (!acquired.Succeeded) throw new IOException(acquired.Message);
        await File.WriteAllTextAsync(prefix + ".original-owned", Environment.ProcessId.ToString());
        await UntilAsync(() => File.Exists(prefix + ".replace"));
        Volatile.Write(ref current, replacement);
        var changed = await owner.ValidateOwnershipAsync();
        if (!changed.Succeeded || !owner.OwnsVisibility) throw new IOException(changed.Message);
        await File.WriteAllTextAsync(prefix + ".replacement-owned", changed.Message);
        await Task.Delay(Timeout.Infinite);
    }

    internal static async Task RunAsync(string helper, string evidence)
    {
        foreach (bool partial in new[] { false, true })
        {
            using var original = new SurrogateWindowHost(true, false);
            using var replacement = new SurrogateWindowHost(true, false);
            nint[] newHandles = partial ? [replacement.Handles[0], original.Handles[1]] : replacement.Handles;
            string prefix = Path.Combine(evidence, $"{(partial ? "restart-partial" : "restart-full")}-{Guid.NewGuid():N}");
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.ArgumentList.Add("--replacement-worker");
            start.ArgumentList.Add(helper);
            start.ArgumentList.Add(prefix);
            foreach (nint handle in original.Handles.Concat(newHandles)) start.ArgumentList.Add(((long)handle).ToString());
            var helpersBefore = HelperPids();
            using var child = Process.Start(start) ?? throw new IOException("Replacement worker did not start.");
            Task<string> output = child.StandardOutput.ReadToEndAsync(), errors = child.StandardError.ReadToEndAsync();
            try
            {
                await UntilAsync(() => File.Exists(prefix + ".original-owned"), child);
                Check(!original.Visible(0) && !original.Visible(1), "real surrogate windows hide before replacement");
                await File.WriteAllTextAsync(prefix + ".replace", "replace the discovered taskbar window set");
                await UntilAsync(() => File.Exists(prefix + ".replacement-owned"), child);
                using var recoveryHelper = ProcessChecks.CaptureHelper(helpersBefore);
                Check(original.Visible(0) && !replacement.Visible(0) && !original.Visible(1),
                    "replacement retires original visibility and hides fresh windows only with a new ready helper");
                child.Kill(); // Only the PID created by this test; never Explorer, the user application or a process tree.
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                await UntilAsync(() => original.Visible(0) && !original.Visible(1) && replacement.Visible(0) && !replacement.Visible(1));
                Check(original.Visible(0) && !original.Visible(1) && replacement.Visible(0) && !replacement.Visible(1),
                    "fresh helper independently restores exact replacement visibility after the reacquired owner is killed");
                await UntilAsync(() => HelperPids().Except(helpersBefore).Count() == 0);
                await ProcessChecks.CheckHelperExitAsync(recoveryHelper, partial ? "restart-partial" : "restart-full");
                await File.WriteAllTextAsync(prefix + ".result.json", JsonSerializer.Serialize(new
                {
                    PartialReplacement = partial, WorkerPid = child.Id, ExitCode = child.ExitCode,
                    ExactOriginalAndReplacementVisibilityRestored = true, NewHelpersRemaining = 0,
                    Safety = "S: explicitly titled off-screen surrogate windows only", Utc = DateTime.UtcNow
                }));
            }
            finally
            {
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                await File.WriteAllTextAsync(prefix + ".stdout.log", await output);
                await File.WriteAllTextAsync(prefix + ".stderr.log", await errors);
                // Allow the independent helper to release its object before the test destroys surrogate windows.
                await UntilAsync(() => HelperPids().Except(helpersBefore).Count() == 0);
            }
        }
    }

    private static HashSet<int> HelperPids()
    {
        var result = new HashSet<int>();
        foreach (var process in Process.GetProcessesByName("IslandTaskbar.RecoveryHelper"))
            using (process) result.Add(process.Id);
        return result;
    }

    private static async Task UntilAsync(Func<bool> condition, Process? child = null)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition())
        {
            if (child?.HasExited == true) throw new IOException($"Replacement worker exited early: {child.ExitCode}.");
            await Task.Delay(25, deadline.Token);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS: " + message);
    }
}
