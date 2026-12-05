using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.AccessControl;
using System.Security.Principal;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Models;
using Windows.Win32;
using Windows.Win32.Foundation;

internal static class EmergencyRecoveryChecks
{
    internal static async Task WorkerAsync(string[] args)
    {
        string prefix = args[1], helper = args[2];
        var native = new Win32TaskbarVisibilityController(args.Skip(3).Select(value => (nint)long.Parse(value)).ToArray());
        var state = native.Capture();
        native.Protect(state);
        await using var lease = await new TaskbarRecoveryAgent(helper).ArmAsync(state, CancellationToken.None);
        try
        {
            foreach (var window in state.Windows) native.SetVisible(state, window, false);
            string journal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "IslandTaskbar", "Recovery", $"surrogate-{Process.GetCurrentProcess().SessionId}-{state.TransactionId:N}.recovery.json");
            await File.WriteAllTextAsync(prefix + ".owned.tmp", JsonSerializer.Serialize(new { State = state, Journal = journal }));
            File.Move(prefix + ".owned.tmp", prefix + ".owned.json");
            while (!File.Exists(prefix + ".stop")) await Task.Delay(25);
        }
        finally
        {
            native.Restore(state, false);
            if (lease.IsAlive) await lease.CompleteAsync(CancellationToken.None);
            native.Restore(state, true);
        }
    }

    internal static async Task RunAsync(string helper, string evidence, string? modeFilter = null)
    {
        Directory.CreateDirectory(evidence);
        string[] modes = ["exact", "locked-commit", "tampered", "stale", "missing-marker"];
        if (modeFilter is not null && !modes.Contains(modeFilter)) throw new ArgumentException("Unknown emergency test case.", nameof(modeFilter));
        foreach (string mode in modes.Where(mode => modeFilter is null || mode == modeFilter))
        {
            using var host = new SurrogateWindowHost(true, false);
            string prefix = Path.Combine(evidence, $"{mode}-{Guid.NewGuid():N}");
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string arg in new[] { "--emergency-worker", prefix, helper }.Concat(host.Handles.Select(value => ((long)value).ToString())))
                start.ArgumentList.Add(arg);
            using var main = Process.Start(start) ?? throw new IOException("Emergency-recovery worker did not start.");
            Task<string> stdout = main.StandardOutput.ReadToEndAsync(), stderr = main.StandardError.ReadToEndAsync();
            try
            {
                await UntilAsync(() => File.Exists(prefix + ".owned.json"), main);
                using var owned = JsonDocument.Parse(await File.ReadAllTextAsync(prefix + ".owned.json"));
                string journal = owned.RootElement.GetProperty("Journal").GetString()!;
                var snapshot = owned.RootElement.GetProperty("State").Deserialize<TaskbarVisibilityState>()!;
                Check(File.Exists(journal), "a durable original-state record exists before the helper allows hiding");
                var inspected = await CommandAsync(helper, prefix + ".inspect", "--inspect-saved", journal);
                Check(inspected.Exit == 0, "standalone inspection reads the authenticated saved record");
                using var record = JsonDocument.Parse(inspected.Output);
                int helperPid = record.RootElement.GetProperty("HelperProcessId").GetInt32();
                long helperStarted = record.RootElement.GetProperty("HelperStartedUtcTicks").GetInt64();
                if (mode == "exact")
                {
                    var busy = await CommandAsync(helper, prefix + ".busy", "--restore-saved", journal);
                    Check(busy.Exit != 0 && File.Exists(journal) && !host.Visible(0) && !host.Visible(1),
                        "manual recovery refuses a live ownership transaction without changing windows or data");
                }
                Check(record.RootElement.GetProperty("MainProcessId").GetInt32() == main.Id,
                    "journal binds the captured state to the actual main process identity");
                using (var watcher = Process.GetProcessById(helperPid))
                {
                    _ = watcher.SafeHandle;
                    Check(watcher.StartTime.ToUniversalTime().Ticks == helperStarted, "termination target is the verified test-created helper");
                    watcher.Kill();
                    await watcher.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
                main.Kill();
                await main.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Check(main.HasExited && !host.Visible(0) && !host.Visible(1),
                    "both original processes are unavailable and the visible-original surrogate remains hidden before manual recovery");
                byte[] original = await File.ReadAllBytesAsync(journal);
                Check(!System.Text.Encoding.UTF8.GetString(original).Contains("WindowsForms", StringComparison.Ordinal),
                    "persisted envelope does not expose plaintext captured window details");
                var sid = WindowsIdentity.GetCurrent().User!;
                var acl = new FileInfo(journal).GetAccessControl();
                Check(sid.Equals(acl.GetOwner(typeof(SecurityIdentifier))) &&
                    acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                        .Where(rule => rule.AccessControlType == AccessControlType.Allow)
                        .All(rule => rule.IdentityReference.Equals(sid) || rule.IdentityReference.Value == "S-1-5-18"),
                    "recovery file grants access only to its owner and SYSTEM");

                if (mode == "stale") host.Destroy(1);
                if (mode == "missing-marker") RemoveMarker(host.Handles[1], snapshot.OwnershipProperty);
                if (mode == "tampered")
                {
                    var envelope = JsonNode.Parse(original)!.AsObject();
                    byte[] cipher = Convert.FromBase64String(envelope["Ciphertext"]!.GetValue<string>());
                    cipher[cipher.Length / 2] ^= 1;
                    envelope["Ciphertext"] = Convert.ToBase64String(cipher);
                    await File.WriteAllTextAsync(journal, envelope.ToJsonString());
                }
                FileStream? locked = mode == "locked-commit"
                    ? new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
                (int Exit, string Output) restored;
                try { restored = await CommandAsync(helper, prefix + ".restore", "--restore-saved", journal); }
                finally { locked?.Dispose(); }
                if (mode is "stale" or "missing-marker")
                {
                    Check(restored.Exit != 0 && File.Exists(journal) && !host.Visible(0),
                        "stale or marker-invalid state is rejected before any window write and recovery data is retained");
                    if (mode == "missing-marker")
                    {
                        RestoreMarker(host.Handles[1], snapshot.OwnershipProperty);
                        restored = await CommandAsync(helper, prefix + ".retry", "--restore-saved", journal);
                    }
                    else
                    {
                        await File.WriteAllTextAsync(prefix + ".retained.json", JsonSerializer.Serialize(new { Journal = journal, Reason = "Original surrogate destroyed; stale record intentionally retained." }));
                        continue;
                    }
                }
                else if (mode is "locked-commit" or "tampered")
                {
                    Check(restored.Exit != 0 && File.Exists(journal), "failed authentication or durable completion retains the recovery record");
                    if (mode == "tampered")
                    {
                        Check(!host.Visible(0), "DPAPI tampering is rejected before any visibility change");
                        await File.WriteAllBytesAsync(journal, original);
                    }
                    restored = await CommandAsync(helper, prefix + ".retry", "--restore-saved", journal);
                }
                Check(restored.Exit == 0 && host.Visible(0) && !host.Visible(1),
                    "a fresh standalone process restores exact original visible/hidden states without main or watcher");
                Check(!File.Exists(journal), "recovery data is cleared only after verified restoration and cleanup");
                var repeated = await CommandAsync(helper, prefix + ".repeat", "--restore-saved", journal);
                Check(repeated.Exit == 0 && host.Visible(0) && !host.Visible(1), "repeated completed recovery is a safe no-op");
            }
            finally
            {
                if (!main.HasExited)
                {
                    await File.WriteAllTextAsync(prefix + ".stop", "finish this test-owned surrogate transaction normally");
                    await main.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                }
                await File.WriteAllTextAsync(prefix + ".stdout.log", await stdout);
                await File.WriteAllTextAsync(prefix + ".stderr.log", await stderr);
            }
        }
    }

    private static unsafe void RemoveMarker(nint hwnd, string marker)
    {
        fixed (char* name = marker) PInvoke.RemoveProp((HWND)hwnd, name);
    }
    private static unsafe void RestoreMarker(nint hwnd, string marker)
    {
        fixed (char* name = marker)
            if (!PInvoke.SetProp((HWND)hwnd, name, (HANDLE)(nint)1)) throw new IOException("Could not repair this test-owned marker.");
    }
    private static async Task<(int Exit, string Output)> CommandAsync(string helper, string log, params string[] args)
    {
        var start = new ProcessStartInfo(helper) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Standalone recovery command did not start.");
        Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        string text = await output, errors = await error;
        await File.WriteAllTextAsync(log + ".log", text + errors);
        return (process.ExitCode, text);
    }
    private static async Task UntilAsync(Func<bool> condition, Process main)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition())
        {
            if (main.HasExited) throw new IOException("Emergency test worker exited before readiness.");
            await Task.Delay(25, deadline.Token);
        }
    }
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception("FAIL: " + description);
        Console.WriteLine("PASS: " + description);
    }
}
