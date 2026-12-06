using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Models;

if (args.Length is 1 or 2 && args[0] == "--restore-saved")
{
    try
    {
        string[] paths = args.Length == 2 ? [args[1]] : TaskbarRecoveryJournal.NativeRecords()
            .Where(path => TaskbarRecoveryJournal.Read(path).Status != "RetiredStale").ToArray();
        if (paths.Length == 0)
        {
            string[] retired = TaskbarRecoveryJournal.NativeRecords();
            if (retired.Length > 0)
            {
                Console.Error.WriteLine("Only stale original-window records remain. No windows were changed. Inspect and retain: " + string.Join("; ", retired));
                return 4;
            }
            Console.WriteLine("No saved native recovery record remains; no windows were changed.");
            return 0;
        }
        if (paths.Length != 1)
        {
            Console.Error.WriteLine("More than one recovery record exists. No windows were changed. Inspect each and specify its exact path: " + string.Join("; ", paths));
            return 4;
        }
        var result = TaskbarRecoveryJournal.RestoreSaved(paths[0]);
        if (result.Succeeded) Console.WriteLine(result.Message);
        else Console.Error.WriteLine(result.Message);
        return result.Succeeded ? 0 : 4;
    }
    catch (Exception error) { Console.Error.WriteLine("Recovery data retained; no recovery was started: " + error.Message); return 4; }
}
if (args.Length == 2 && args[0] == "--inspect-saved")
{
    try { Console.WriteLine(JsonSerializer.Serialize(TaskbarRecoveryJournal.Read(args[1]))); return 0; }
    catch (Exception error) { Console.Error.WriteLine("Recovery data retained; no windows changed: " + error.Message); return 4; }
}
if (args.Length == 1 && args[0] == "--emergency-show-native")
{
    Console.Error.WriteLine("The show-all emergency mode was removed because it cannot preserve originally hidden windows. Use --restore-saved, or --inspect-saved <record-path>. No windows were changed.");
    return 2;
}
if (args.Length != 4 || args[0] != "--watch" ||
    !int.TryParse(args[2], out int pid) || !long.TryParse(args[3], out long started)) return 2;

bool restorationSucceeded = false;
try
{
    using var main = Process.GetProcessById(pid);
    // Opening SafeHandle pins the actual process object before READY; the PID is only a lookup.
    _ = main.SafeHandle;
    if (main.StartTime.ToUniversalTime().Ticks != started || main.HasExited) return 3;
    using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    await pipe.ConnectAsync(startup.Token);
    using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
    string? json = await reader.ReadLineAsync(startup.Token);
    if (json is null || json.Length > 65536) return 4;
    var state = JsonSerializer.Deserialize<TaskbarVisibilityState>(json)
        ?? throw new InvalidDataException("Recovery state is missing.");
    // Main and helper both retain this object: either process dying alone cannot create a takeover gap.
    // No thread-affine mutex ownership is held across awaits.
    using var exclusivity = Mutex.OpenExisting(state.OwnershipReservation);
    var native = new Win32TaskbarVisibilityController(state.Surrogate
        ? state.Windows.Select(item => (nint)item.Handle).ToArray() : null, state.AppBarState);
    native.ValidateProtected(state);
    TaskbarRecoveryJournal.SaveNew(state, pid, started); // Must be durable before READY permits any hiding.
    await writer.WriteLineAsync($"READY {state.TransactionId:N} {Environment.ProcessId}");
    var exited = main.WaitForExitAsync();
    Task<string?> request = reader.ReadLineAsync();
    bool recovering = false;
    while (true)
    {
        if (!recovering)
        {
            var completed = await Task.WhenAny(exited, request);
            recovering = completed == exited;
            if (!recovering)
            {
                string? command;
                try { command = await request; }
                catch (IOException) { command = null; }
                recovering = command is null;
                if (command is not (null or "RESTORE")) return 5;
            }
        }
        var result = native.Restore(state, true);
        if (result.Succeeded)
        {
            restorationSucceeded = true;
            if (!recovering && pipe.IsConnected)
            {
                try { await writer.WriteLineAsync("RESTORED"); }
                catch (IOException) { /* Parent ended; the independent restoration is already complete. */ }
                catch (ObjectDisposedException) { /* Parent teardown cannot undo verified restoration. */ }
                catch (OperationCanceledException) { /* No acknowledgement is needed after verified restoration. */ }
            }
            return 0;
        }
        Console.Error.WriteLine("Recovery remains required: " + result.Message);
        if (!recovering)
        {
            try { await writer.WriteLineAsync("FAILED " + result.Message); }
            catch (IOException) { recovering = true; }
            request = reader.ReadLineAsync();
        }
        // Only after a genuine restoration failure. Keep the helper active until recovery can be verified.
        if (recovering) await Task.Delay(250);
    }
}
catch (Exception error) when (restorationSucceeded && error is IOException or ObjectDisposedException or OperationCanceledException)
{
    // US-003 / D-010: stream disposal can flush a disconnected pipe after return 0.
    // Only tolerate transport teardown after native.Restore has verified success.
    Console.Error.WriteLine("Recovery completed; parent transport closed during cleanup: " + error.Message);
    return 0;
}
catch (Exception error) { Console.Error.WriteLine("Recovery helper failed: " + error.Message); return 1; }
