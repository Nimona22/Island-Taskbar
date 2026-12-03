using System.Diagnostics;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Models;

internal static class LeaseGuardChecks
{
    internal static async Task RunAsync()
    {
        var state = new TaskbarVisibilityState(1, Guid.NewGuid(), true, 0,
            [new(1, Environment.ProcessId, DateTime.UtcNow.Ticks, 1, "IslandTaskbar.LeaseProbe", true)]);
        string name = "Local\\IslandTaskbar.RecoveryOwnership.Surrogate." + Environment.ProcessId;
        var agent = new TaskbarRecoveryAgent(Environment.ProcessPath!);
        await using var lease = await agent.ArmAsync(state, CancellationToken.None);
        bool Exists()
        {
            try { using var handle = Mutex.OpenExisting(name); return true; }
            catch (WaitHandleCannotBeOpenedException) { return false; }
        }
        if (!Exists()) throw new Exception("FAIL: the main-process recovery lease must retain an ownership guard, independently of the helper.");
        Console.WriteLine("PASS: the main process holds a lifetime-scoped recovery ownership guard");
        string pidPath = Path.Combine(Environment.CurrentDirectory, ".diagnostics", "R1-TaskbarLifecycle", $"lease-probe-{state.TransactionId:N}.pid");
        using var helper = Process.GetProcessById(int.Parse(await File.ReadAllTextAsync(pidPath)));
        if (helper.ProcessName != Process.GetCurrentProcess().ProcessName || helper.Id == Environment.ProcessId)
            throw new Exception("The test-created protocol helper identity did not match.");
        helper.Kill();
        await helper.WaitForExitAsync();
        await lease.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        if (!Exists()) throw new Exception("FAIL: helper death must not release the main process's ownership reservation before restoration.");
        Console.WriteLine("PASS: helper death cannot open a competing takeover gap before main-process restoration");
        bool refused = false;
        try
        {
            await using var contender = await agent.ArmAsync(state with { TransactionId = Guid.NewGuid() }, CancellationToken.None);
        }
        catch (IOException) { refused = true; }
        if (!refused) throw new Exception("FAIL: a competing recovery lease must be refused while the main reservation remains alive.");
        Console.WriteLine("PASS: a competing lease is refused even after the original helper dies");
        await lease.DisposeAsync();
        if (Exists()) throw new Exception("FAIL: a completed/disposed main lease must release its ownership reservation.");
        Console.WriteLine("PASS: pipe failure cleanup releases all main-process ownership resources");
        Console.WriteLine("4 actual IPC/ownership-guard checks passed (no windows created).");
    }
}
