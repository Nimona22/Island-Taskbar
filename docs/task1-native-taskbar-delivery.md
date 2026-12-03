# Task 1: native taskbar lifecycle and crash recovery

Date: 2026-12-03. Scope: assigned R1 delivery, US-002 / US-003, governed by ARCHITECTURE section 5. This document is the testing addendum because the user explicitly protected `TESTING.md`.

## Implementation

`TaskbarLifecycleService` serializes acquisition and restoration. `Win32TaskbarVisibilityController` discovers current primary/secondary Explorer taskbar windows, captures original visibility, window class, PID, process creation time, thread ID and current AppBar flags, and then marks each window with a transaction-specific property. Before every visibility write it validates the original identity and that property. Destroyed/replaced handles are skipped; inability to inspect an existing identity is a failure, never proof of successful restoration.

The controller uses CsWin32-generated `ShowWindowAsync` and verifies the resulting visibility with a bounded two-second acknowledgement loop on a worker thread. It never calls `ABM_SETSTATE`, changes a taskbar preference, writes the registry, reserves work area, injects into Explorer or uses Windhawk. Auto-hide flags are captured and left untouched. An originally hidden window remains hidden after restoration. An unrelated preference change by the user is not overwritten.

Acquisition captures all windows before changing visibility, installs identity markers, starts recovery, verifies readiness, and only then hides. Any failed acquisition rolls back; a failure before readiness only releases unused markers and does not overwrite another owner's visibility. Failed restoration enters `RecoveryRequired`, reports a meaningful error and retains the armed helper for retry. Repeated restoration succeeds without another state change.

### Separate recovery helper

SPIKE-002 was executed: a test-created main process wrote a readiness marker, was forcibly terminated, and did not execute its finally block. Therefore the assigned helper was implemented as `src/IslandTaskbar.RecoveryHelper`, a console executable without WinUI initialization. It reuses the already-approved CsWin32 0.3.371 generator; no new package ID/version or test framework was introduced.

The main process transfers the complete snapshot over a randomized, current-user-only named pipe. Before returning READY the helper opens and retains the actual main-process handle, checks the process creation time, validates every protected window, and opens the lifetime-scoped named ownership object already retained by the main process. Both processes keep that object alive: either process dying alone cannot open a competing takeover gap before the survivor finishes restoration. A PID alone is never the lifetime monitor. Competing recovery leases fail closed.

After readiness, main-process exit or pipe loss causes independent restoration. A normal RESTORE request also restores the snapshot, removes verified ownership markers, acknowledges RESTORED and exits with success. The main process waits for the acknowledgment and helper exit. A failed independent restoration is reported to stderr and retried every 250 ms; the helper does not silently exit while the captured state remains unrestored.

If the helper exits while the main process still owns visibility, the live main process attempts restoration and reports ownership loss. WinEvent notifications and a native-mode-only fallback timer revalidate the captured window set and hidden state. Reappearance of unchanged captured windows ends takeover safely. A replaced window set now suspends the island, restores/retires the old transaction, captures fresh original state and verifies a new helper before hiding replacement windows. No stale handle or guessed restoration state is reused. Missing-window discovery is bounded and cancelled on shutdown; any failed transition ends takeover safely.

### Application integration and safety mode

`App.xaml.cs` acquires before creating the island when explicitly launched with `--native-taskbar`, restores on initialization failure and normal close, and retains the helper for crashes/unhandled exceptions. Startup/restoration failures receive an actionable native error dialog through the adapter boundary. The helper is copied beside both Debug and Release application output.

Ordinary launch remains the existing safe prototype preview. It does not instantiate the visibility lifecycle or launch a helper. This is intentional: the user prohibited hiding their actual taskbar during this implementation and SPIKE-001 has no real-Explorer result. Neither default preview nor surrogate tests establish the final one-visible-taskbar desktop acceptance criterion.

## Executed evidence

Final local environment: **Windows 11 build 26300.10075**, .NET SDK **10.0.404**, runtime **10.0.15**; base commit `0a1c82718c0eb864f1f2114c950a415609f358d9` plus this uncommitted delivery. The older documentation target 26300.9974 is not the machine's current servicing revision and was not substituted for the observed build.

All checks in this delivery are **Auto-eligible / Safe (S)**. The surrogate tests create their own titled WinForms windows and never pass a native taskbar handle to a hide or restore operation. The suite reads the actual native-taskbar visibility/AppBar flags before and after and checks they are unchanged.

- Initial behavioral-red lifecycle output: `.diagnostics/R1-TaskbarLifecycle/Component.Red.log`.
- Window-reappearance regression red: `.diagnostics/R1-TaskbarLifecycle/Reappearance.Red.log`.
- IPC ownership-lifetime regression red/green: `.diagnostics/R1-TaskbarLifecycle/LeaseGuard.Red.log` and `LeaseGuard.Green.log` (four actual named-pipe/process/object-lifetime checks, no windows created).
- Prior delivery full output: `.diagnostics/R1-TaskbarLifecycle/Surrogate.Final.log` — **70 checks passed**, exit 0. Fresh continuation output: `.diagnostics/Resume-20261203/Task1/Surrogate.Full.log` — **73 PASS assertions**, exit 0: 34 component, four IPC/ownership-object, 30 native-window/process, two stale-capture regression, one blocked-message-pump, one finally-termination, and one additional whole-run native-taskbar state assertion. No native taskbar visibility or AppBar state changed during the fresh run.
- Final artifacts from the prior delivery: `.diagnostics/R1-TaskbarLifecycle/FinalComplete/`. Fresh independent review/fix results: `.diagnostics/Resume-20261203/Task1/`. The protected force-kill cases have individual `owned-*`, `acquire-partial-*`, `restore-partial-*` and `queued-hide-*` artifacts. The blocked-pump observation recorded `HideStillPendingAtKill=False`: the visibility style had already changed, so this is not presented as proof of an unobserved pending-style race.
- The no-helper negative control observed a surrogate remain hidden after its controlling process was killed, then independently restored the original state from the captured snapshot. Artifacts: `without-helper-*` in the final directory.
- Finally experiment and actual environment: `.diagnostics/R1-TaskbarLifecycle/FinalComplete/Spike002.txt`.
- Protected initial SHA256 manifest: `.diagnostics/coordination/Protected.Initial.json`.

Prior delivery **Debug x64 and Release x64 solution builds passed with zero warnings and zero errors**, using the user's `--no-restore --verbosity minimal` commands after one logged restore for the new project-reference graph. Logs: `Build.Final.Debug.log`, `Build.Final.Release.log`, and `Restore.Final.log` in `.diagnostics/R1-TaskbarLifecycle/`. For the continuation's isolated fix, the helper and lifecycle-test Release projects each built with zero warnings and errors. Fresh solution builds including the shared source change remain coordinator-owned. The helper is explicitly mapped in the solution so Release builds Release rather than silently defaulting the companion project to Debug.

Source/binary SHA256 values, actual environment, final results and the four matching protected-file hashes are in `.diagnostics/R1-TaskbarLifecycle/Evidence.Final.json`. No actual native-taskbar hiding was run. No test-created lifecycle or recovery-helper process remained after the full suite. No staging, reset, clean, stash, commit or changes to Island-HC-Test were performed. The existing Start/Search implementation was not rewritten; the neighboring session owns its separately reported regression/desktop verification.

The surrogate windows are off-screen, non-activating tool windows, deliberately excluded by `WindowEligibility`. The independent continuation added a deterministic overlap regression: a competing owner captures while the first owner has hidden the windows, waits until the first restores/releases, then attempts readiness. Before the fix it acquired the stale snapshot; helper readiness now refuses when current visibility no longer matches the captured original state. The regression failed before the fix and passes after it. They do not request foreground focus or use physical mouse/keyboard input.

Surrogate auto-hide cases 0/1 are controlled snapshot flags; they do not toggle the user's actual Windows auto-hide setting. They establish preservation by the implementation, not native-shell behavior under both actual preference settings.

## Changed-file summary

- Composition/build: `src/IslandTaskbar/App.xaml.cs`, `IslandTaskbar.csproj`, `NativeMethods.txt`, and root `IslandTaskbar.sln`.
- Contracts/state: `Models/TaskbarVisibilityState.cs`, `Adapters/Interfaces/ITaskbarVisibilityController.cs`, `ITaskbarRecoveryAgent.cs`.
- Implementation: `Services/TaskbarLifecycleService.cs`, `Adapters/Implementations/Win32TaskbarVisibilityController.cs`, `TaskbarRecoveryAgent.cs`, and `Recovery/Taskbar.NativeMethods.txt`.
- Separate companion: `src/IslandTaskbar.RecoveryHelper/IslandTaskbar.RecoveryHelper.csproj` and `Program.cs`.
- Tests: the dependency-free-console-check approach in `tests/IslandTaskbar.TaskbarLifecycleTests/` (the existing approved CsWin32 generator is reused for native declarations; no test-framework package).
- Documentation/evidence: `ARCHITECTURE.md` Â§5.3, executed SPIKE-002 evidence in `DECISIONS.md`, `docs/r1-taskbar-lifecycle-plan.md`, this testing/delivery addendum, and the local `.diagnostics/R1-TaskbarLifecycle/` artifacts.

`DESIGN_SYSTEM.md`, `TESTING.md`, `WindowsMediaSessionService.cs` and `MusicPrototypeViewModel.cs` retain their initial SHA256 hashes. `TESTING.md` was intentionally left unchanged; this document supplies the required new testing material.

## Reproduce safely

From the repository root, after obtaining the build/desktop lease:

```powershell
dotnet build src/IslandTaskbar.RecoveryHelper/IslandTaskbar.RecoveryHelper.csproj -c Release
dotnet run --project tests/IslandTaskbar.TaskbarLifecycleTests -c Release -- .diagnostics/R1-TaskbarLifecycle
```

Use a fresh evidence subdirectory for a subsequent independent run. For component checks without any window creation:

```powershell
dotnet run --project tests/IslandTaskbar.TaskbarLifecycleTests -c Release -- --components-only
```

## Manual recovery

1. Normal ownership shutdown: close IslandTaskbar normally. Its UI closes, original taskbar visibility is restored and the helper exits.
2. If the main application is unresponsive, use Task Manager to end **only the verified IslandTaskbar.exe main process**. Do not terminate its process tree or the recovery helper. The helper's opened process handle observes termination and restores the original captured state. This exact termination path was demonstrated with surrogate windows.
3. If both the original main process and watcher are unavailable, use Task Manager Run new task to launch a fresh companion process with `--restore-saved`. It restores the exact durable snapshot, preserving originally hidden windows. The former show-all mode has been removed. See [Task2 independent emergency recovery](task2-independent-emergency-recovery.md) for commands, security, stale-identity failure handling and the executed surrogate evidence.
4. If Explorer itself is unhealthy, manually use Task Manager's **Windows Explorer â†’ Restart**. No implementation/test script terminates or restarts Explorer.

The Task2 reliability improvement now persists an encrypted snapshot before READY and verifies independent manual restoration after both original processes are forcibly terminated. Real native-shell acceptance remains separately attended and Not run; the new evidence uses surrogate windows only.

## Supervised native-shell acceptance (Manual / H â€” Not run)

Each run needs separate explicit user authorization under D-012. First record Windows build, display configuration, original taskbar visibility and actual auto-hide settings; confirm Task Manager and the companion helper's emergency command path are available. Save work. Confirm all console/surrogate checks and binary/source hashes match the candidate. Have the manual fallback ready before any native visibility change.

Launch the verified Release executable with `--native-taskbar`. Confirm only the island is visible, recovery readiness preceded hiding, Start/Search still open the actual Windows experiences, taskbar-edge pointer movement does not reveal a second taskbar, and work area/preferences are unchanged. Close normally and compare the exact original states. Repeat in a separately authorized run using forced termination of only the main process. Inspect helper exit and the recovered taskbar.

Repeat for originally visible/hidden taskbars and actual auto-hide on/off. These actual preference-setting and Explorer interaction cases remain **Not run**. Do not mark US-002/US-003 native-shell acceptance complete from surrogate results. Fresh-transaction reacquisition for ARCHITECTURE section 5.1 item 5 is now implemented and covered by safe checks; actual Explorer-restart acceptance remains **Not run**.

## Task 1 completion continuation (2026-12-03)

The user's subsequent request to complete Task 1 covers the specifically reported Explorer-replacement gap. The implementation now completes the old recovery transaction before acquiring replacement HWNDs, preserving any surviving windows' original state before recapture. The composition root awaits island suspension before retirement and resumes only after new protected ownership is verified. Cancellation prevents a late resumed island during shutdown. Ordinary preview remains non-hiding.

New behavioral coverage first failed on the old implementation (`Restart.Red.log`), then passed (`Restart.Green.log`). The complete safe suite subsequently exited 0 with **106 PASS assertions**. New coverage includes original visible/hidden replacement states, awaited suspension/resume ordering, delayed shell recreation, cancelled discovery, failed retirement, refused helper readiness and failed resume. Two real off-screen surrogate runs exercise full/partial HWND replacement, new-helper readiness, and independent exact recovery after killing only the test-created reacquired main process. Actual native-taskbar visibility/AppBar flags were unchanged across the complete suite. Evidence is in `.diagnostics/Task1-Completion-20261203/`, including individual `Full/restart-*.result.json` records.

Fresh solution Debug x64 and Release x64 builds both exited 0 with zero warnings/errors (`Build.Solution.Debug.log` and `Build.Solution.Release.log`). These supersede the earlier status notes saying final solution builds awaited the coordinator. All eight existing regression suites also exited 0. The observation probe built with zero warnings/errors; the native runner passed PowerShell parsing, refused an unauthorized NormalExit invocation, and completed default read-only preparation. All four protected hashes still match. Exact candidate files and environment are recorded in `Candidate.json` alongside the evidence.

The native acceptance runner defaults to read-only preparation. Any hiding scenario refuses to launch without a separate one-run authorization, user-presence/saved-work confirmations and the documented recovery plan. The [native acceptance/recovery addendum](task1-native-acceptance.md) defines the concrete candidate and procedures. Native normal-exit, force-kill, Explorer-restart, actual auto-hide and visual acceptance remain **Not run**, pending their attended authorizations. Task 1 is not yet claimed fully accepted on the real desktop.
