using System.Diagnostics;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

if (args.Contains("--display-only", StringComparer.Ordinal))
{
    DisplayNotificationChecks.Run();
    return;
}

if (args.Length == 5 && args[0] == "--emergency-worker")
{
    await EmergencyRecoveryChecks.WorkerAsync(args);
    return;
}
if (args.Length is 2 or 3 && args[0] == "--emergency-only")
{
    await EmergencyRecoveryChecks.RunAsync(Path.GetFullPath("src/IslandTaskbar.RecoveryHelper/bin/Release/net10.0-windows10.0.26100.0/IslandTaskbar.RecoveryHelper.exe"), Path.GetFullPath(args[1]), args.Length == 3 ? args[2] : null);
    return;
}

if (args.Length == 1 && args[0] == "--native-state")
{
    // Read-only observation for individually authorized, attended native-shell acceptance.
    var state = new IslandTaskbar.Adapters.Implementations.Win32TaskbarVisibilityController().Capture();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        state.AppBarState, state.Windows,
        WorkAreas = Screen.AllScreens.Select(screen => new { screen.DeviceName, screen.Bounds, screen.WorkingArea })
    }));
    return;
}

if (args.Length == 7 && args[0] == "--replacement-worker")
{
    await RestartProcessChecks.WorkerAsync(args);
    return;
}

if (args.Length == 3 && args[0] == "--unprotected-probe")
{
    var native = new IslandTaskbar.Adapters.Implementations.Win32TaskbarVisibilityController([(nint)long.Parse(args[1])], 1);
    var state = native.Capture();
    native.Protect(state);
    try
    {
        await File.WriteAllTextAsync(args[2] + ".snapshot.json", JsonSerializer.Serialize(state));
        native.SetVisible(state, state.Windows[0], false);
        await File.WriteAllTextAsync(args[2] + ".hidden", "hidden without independent recovery");
        await Task.Delay(Timeout.Infinite);
    }
    finally { native.Restore(state, true); }
    return;
}

if (args.Length == 4 && args[0] == "--watch")
{
    using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    await pipe.ConnectAsync(5000);
    using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
    string? message = await reader.ReadLineAsync();
    var state = JsonSerializer.Deserialize<TaskbarVisibilityState>(message!);
    if (state?.Windows[0].ClassName == "IslandTaskbar.LeaseProbe")
    {
        string pidPath = Path.Combine(Environment.CurrentDirectory, ".diagnostics", "R1-TaskbarLifecycle", $"lease-probe-{state.TransactionId:N}.pid");
        Directory.CreateDirectory(Path.GetDirectoryName(pidPath)!);
        await File.WriteAllTextAsync(pidPath, Environment.ProcessId.ToString());
        await writer.WriteLineAsync($"READY {state.TransactionId:N} {Environment.ProcessId}");
        if (await reader.ReadLineAsync() == "RESTORE") await writer.WriteLineAsync("RESTORED");
        return;
    }
    await writer.WriteLineAsync("READY INVALID");
    return;
}

if (args.Length > 0 && args[0] == "--worker")
{
    await ProcessChecks.WorkerAsync(args);
    return;
}
if (args.Length == 2 && args[0] == "--finally-probe")
{
    try
    {
        await File.WriteAllTextAsync(args[1] + ".ready", "ready");
        await Task.Delay(Timeout.Infinite);
    }
    finally
    {
        await File.WriteAllTextAsync(args[1] + ".restored", "finally executed");
    }
    return;
}

if (args.Contains("--components-only", StringComparer.Ordinal))
{
    await LifecycleChecks.RunAsync();
    await RestartChecks.RunAsync();
    return;
}
if (args.Contains("--lease-probe-checks-only", StringComparer.Ordinal))
{
    await LeaseGuardChecks.RunAsync();
    return;
}
if (args.Contains("--queued-hide-check", StringComparer.Ordinal))
{
    await ProcessChecks.QueuedHideAsync(Path.GetFullPath("src/IslandTaskbar.RecoveryHelper/bin/Release/net10.0-windows10.0.26100.0/IslandTaskbar.RecoveryHelper.exe"),
        Path.GetFullPath(".diagnostics/R1-TaskbarLifecycle/QueuedHide"));
    return;
}
if (args.Contains("--capture-race-only", StringComparer.Ordinal))
{
    await ProcessChecks.CaptureRaceAsync(Path.GetFullPath("src/IslandTaskbar.RecoveryHelper/bin/Release/net10.0-windows10.0.26100.0/IslandTaskbar.RecoveryHelper.exe"));
    return;
}

string evidence = Path.GetFullPath(args.FirstOrDefault() ?? ".diagnostics/R1-TaskbarLifecycle");
Directory.CreateDirectory(evidence);
DisplayNotificationChecks.Run();
await LifecycleChecks.RunAsync();
await RestartChecks.RunAsync();
await LeaseGuardChecks.RunAsync();
string helperPath = Path.GetFullPath("src/IslandTaskbar.RecoveryHelper/bin/Release/net10.0-windows10.0.26100.0/IslandTaskbar.RecoveryHelper.exe");
var nativeObservation = new IslandTaskbar.Adapters.Implementations.Win32TaskbarVisibilityController();
var nativeBefore = nativeObservation.Capture(); // Read-only across all surrogate checks, including race/blocked-pump cases.
await ProcessChecks.RunAsync(helperPath, evidence);
await ProcessChecks.DelayedStartupAcquisitionAsync(helperPath);
await ProcessChecks.CaptureRaceAsync(helperPath);
await ProcessChecks.QueuedHideAsync(helperPath, evidence);
await RestartProcessChecks.RunAsync(helperPath, evidence);
await EmergencyRecoveryChecks.RunAsync(helperPath, Path.Combine(evidence, "Emergency"));
var nativeAfter = nativeObservation.Capture();
if (nativeBefore.AppBarState != nativeAfter.AppBarState || !nativeBefore.Windows.Select(item => (item.Handle, item.WasVisible))
        .SequenceEqual(nativeAfter.Windows.Select(item => (item.Handle, item.WasVisible))))
    throw new Exception("FAIL: native taskbar state changed during the complete surrogate suite.");
Console.WriteLine("PASS: native taskbar visibility and AppBar flags remain unchanged across all surrogate checks, including stale capture and blocked-pump recovery.");

string probePath = Path.Combine(evidence, "finally-" + Guid.NewGuid().ToString("N"));
var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
start.ArgumentList.Add("--finally-probe");
start.ArgumentList.Add(probePath);
using (var child = Process.Start(start) ?? throw new InvalidOperationException("Probe did not start."))
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    while (!File.Exists(probePath + ".ready"))
    {
        if (child.HasExited) throw new InvalidOperationException("Probe exited before readiness.");
        await Task.Delay(20, timeout.Token);
    }
    child.Kill(); // Only this test-created child; never a user process or process tree.
    await child.WaitForExitAsync(timeout.Token);
    if (File.Exists(probePath + ".restored")) throw new Exception("Unexpected finally execution after force-kill.");
    Console.WriteLine("PASS SPIKE-002: forced process termination bypasses finally; an out-of-process recovery helper is required.");
    await File.WriteAllTextAsync(Path.Combine(evidence, "Spike002.txt"),
        $"UTC={DateTime.UtcNow:O}\nOS={Environment.OSVersion}\nRuntime={Environment.Version}\nProbePid={child.Id}\nExitCode={child.ExitCode}\nReadyObserved=true\nFinallyRestoredMarkerPresent=false\nHelperRequired=true\n");
}
