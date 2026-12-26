using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Models;
using IslandTaskbar.ViewModels;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    checks++; Console.WriteLine("PASS: " + name);
}

var native = new Launcher();
var clock = new Clock();
await using (var state = new ShellExperienceViewModel(native, clock))
{
    native.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
    var opening = state.OpenAsync(ShellExperience.Start);
    Check(state.IsBusy && !state.CanOpen, "busy state is exposed while native activation is pending");
    Check(!await state.OpenAsync(ShellExperience.Search) && native.Targets.SequenceEqual(new[] { ShellExperience.Start }),
        "overlapping Start/Search cannot dispatch another shortcut");
    native.Pending.SetResult(new(ShellExperienceStatus.Accepted));
    Check(await opening && !state.IsBusy, "accepted input requests shell handoff and clears busy state");
    Check(!await state.OpenAsync(ShellExperience.Search) && native.Targets.Count == 1,
        "rapid repeat after completion cannot toggle the shell closed");
    clock.Advance(); native.Pending = null;
    native.Result = new(ShellExperienceStatus.Denied);
    Check(!await state.OpenAsync(ShellExperience.Search) && native.Targets.Last() == ShellExperience.Search && state.HasStatus,
        "denied Search keeps island open with an understandable message");
    clock.Advance(); native.Result = new(ShellExperienceStatus.OutcomeUnknown);
    int before = native.Targets.Count;
    Check(!await state.OpenAsync(ShellExperience.Start) && native.Targets.Count == before + 1 && state.StatusText.Contains("Check"),
        "uncertain input is reported without an automatic retry");
    clock.Advance(); native.Failure = new InvalidOperationException("adapter unavailable");
    Check(!await state.OpenAsync(ShellExperience.Start) && !state.IsBusy && state.HasStatus,
        "adapter failure is actionable and releases the gate");
    clock.Advance(); native.Failure = null; native.Result = new(ShellExperienceStatus.Accepted);
    Check(await state.OpenAsync(ShellExperience.Search) && !state.HasStatus, "retry succeeds and removes stale failure status");
}

var closingNative = new Launcher { WaitForCancellation = true };
var closing = new ShellExperienceViewModel(closingNative, new Clock());
var active = closing.OpenAsync(ShellExperience.Start);
await closing.DisposeAsync();
Check(!await active && !closing.IsBusy, "shutdown cancels and drains a pending request");
Check(!await closing.OpenAsync(ShellExperience.Search) && closingNative.Targets.Count == 1,
    "disposed view model cannot dispatch shell input");
await closing.DisposeAsync();

var cancelNative = new Launcher { WaitForCancellation = true };
await using (var canceled = new ShellExperienceViewModel(cancelNative, new Clock()))
{
    var pending = canceled.OpenAsync(ShellExperience.Start);
    canceled.CancelPending();
    Check(!await pending && !canceled.IsBusy && !canceled.HasStatus, "Escape/dismiss cancels pending input without a failure announcement");
}
var payloads = new List<ShellKeyInput[]>();
uint Send(ShellKeyInput[] inputs) { payloads.Add(inputs); return (uint)inputs.Length; }
Check(ShellShortcut.Send(ShellExperience.Start, Send).Status == ShellExperienceStatus.Accepted &&
    payloads.Single().SequenceEqual(new ShellKeyInput[] { new(0x11, false), new(0x1B, false), new(0x1B, true), new(0x11, true) }),
    "Start sends one balanced Ctrl+Esc batch");
payloads.Clear();
Check(ShellShortcut.Send(ShellExperience.Search, Send).Status == ShellExperienceStatus.Accepted &&
    payloads.Single().SequenceEqual(new ShellKeyInput[] { new(0x5B, false), new(0x53, false), new(0x53, true), new(0x5B, true) }),
    "Search sends one balanced Win+S batch");
foreach (uint inserted in new uint[] { 0, 1, 2, 3 })
{
    payloads.Clear();
    var result = ShellShortcut.Send(ShellExperience.Search, inputs =>
    {
        payloads.Add(inputs); return payloads.Count == 1 ? inserted : (uint)inputs.Length;
    });
    Check(result.Status == (inserted == 0 ? ShellExperienceStatus.Denied : ShellExperienceStatus.OutcomeUnknown),
        $"{inserted}/4 native input reports denied/uncertain without claiming success");
    Check(inserted == 0 ? payloads.Count == 1 : payloads.Count == 2 &&
        payloads[1].SequenceEqual(inserted == 2
            ? new[] { new ShellKeyInput(0x53, true), new ShellKeyInput(0x5B, true) }
            : new[] { new ShellKeyInput(0x5B, true) }),
        $"{inserted}/4 input cleans only its inserted prefix and never retries the chord");
}
Console.WriteLine($"{checks} shell checks passed.");

int shellChecks = checks;
HighContrastChecks.Run(Check);
Console.WriteLine($"{checks - shellChecks} high contrast checks passed.");
int beforeDisplay = checks;
DisplayChecks.Run(Check);
Console.WriteLine($"{checks - beforeDisplay} display checks passed.");
int beforeMultiMonitor = checks;
MultiMonitorChecks.Run(Check);
Console.WriteLine($"{checks - beforeMultiMonitor} multi-monitor checks passed.");
int beforeShellLifecycle = checks;
ShellLifecycleChecks.Run(Check);
Console.WriteLine($"{checks - beforeShellLifecycle} shell lifecycle checks passed.");
int beforeClock = checks;
ClockChecks.Run(Check);
Console.WriteLine($"{checks - beforeClock} clock checks passed; {checks} total checks passed.");
int beforeAudio = checks;
AudioChecks.Run(Check);
Console.WriteLine($"{checks - beforeAudio} audio checks passed; {checks} total checks passed.");
int beforeVisualizer = checks;
await AudioVisualizerChecks.RunAsync(Check);
Console.WriteLine($"{checks - beforeVisualizer} audio visualizer checks passed; {checks} total checks passed.");
int beforeNetwork = checks;
await NetworkChecks.RunAsync(Check);
Console.WriteLine($"{checks - beforeNetwork} network checks passed; {checks} total checks passed.");
int beforePower = checks;
await PowerChecks.RunAsync(Check);
Console.WriteLine($"{checks - beforePower} power checks passed; {checks} total checks passed.");
int beforeNotification = checks;
await NotificationChecks.RunAsync(Check);
Console.WriteLine($"{checks - beforeNotification} notification checks passed; {checks} total checks passed.");
int beforeCalendar = checks;
CalendarChecks.Run(Check);
Console.WriteLine($"{checks - beforeCalendar} calendar checks passed; {checks} total checks passed.");
int beforeTray = checks;
await TrayChecks.RunAsync(Check);
Console.WriteLine($"{checks - beforeTray} tray checks passed; {checks} total checks passed.");
int beforeControlCenter = checks;
await ControlCenterChecks.RunAsync(Check);
Console.WriteLine($"{checks - beforeControlCenter} control center checks passed; {checks} total checks passed.");
int beforeSystemActivity = checks;
await SystemActivityChecks.RunAsync(Check);
Console.WriteLine($"{checks - beforeSystemActivity} system activity checks passed; {checks} total checks passed.");
int beforeStatusHud = checks;
await StatusHudChecks.RunAsync(Check);
Console.WriteLine($"{checks - beforeStatusHud} status HUD checks passed; {checks} total checks passed.");
await StartupSettingsChecks.RunAsync(Check);
int beforeCustomization = checks;
await CustomizationChecks.RunAsync(Check);
Console.WriteLine($"{checks - beforeCustomization} customization checks passed; {checks} total checks passed.");
await FirstRunChecks.RunAsync(Check);
int beforeTaskbarVm = checks;
await TaskbarViewModelChecks.RunAppPickerChecksAsync(Check);
await TaskbarViewModelChecks.RunAsync(Check);
Console.WriteLine($"{checks - beforeTaskbarVm} taskbar view model checks passed; {checks} total checks passed.");
int beforeMusicMode = checks;
MusicModeChecks.Run(Check);
Console.WriteLine($"{checks - beforeMusicMode} music mode checks passed; {checks} total checks passed.");
int beforeLauncher = checks;
LauncherChecks.Run(Check);
Console.WriteLine($"{checks - beforeLauncher} launcher checks passed; {checks} total checks passed.");
int beforePinImport = checks;
await TaskbarPinImportChecks.RunAsync(Check);
Console.WriteLine($"{checks - beforePinImport} pin import checks passed; {checks} total checks passed.");
int beforeWindowIcons = checks;
WindowIconChecks.Run(Check);
Console.WriteLine($"{checks - beforeWindowIcons} window icon checks passed; {checks} total checks passed.");
int beforeRemediation = checks;
RemediationPhase1AChecks.Run(Check);
Console.WriteLine($"{checks - beforeRemediation} phase 1A remediation checks passed; {checks} total checks passed.");
await KeyboardChecks.RunAsync(Check);
Console.WriteLine($"{checks} shell, clock and settings checks passed.");

sealed class Clock : TimeProvider
{
    private long _ticks;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => _ticks;
    public void Advance() => _ticks += 1000;
}

sealed class Launcher : IShellExperienceLauncher
{
    public List<ShellExperience> Targets { get; } = new();
    public TaskCompletionSource<ShellExperienceResult>? Pending { get; set; }
    public ShellExperienceResult Result { get; set; } = new(ShellExperienceStatus.Accepted);
    public Exception? Failure { get; set; }
    public bool WaitForCancellation { get; set; }
    public async Task<ShellExperienceResult> OpenAsync(ShellExperience experience, CancellationToken token)
    {
        Targets.Add(experience);
        if (WaitForCancellation) await Task.Delay(Timeout.Infinite, token);
        if (Failure is not null) throw Failure;
        return Pending is null ? Result : await Pending.Task.WaitAsync(token);
    }
}
