# Task 1 native-shell acceptance and recovery

Version 1, 2026-12-03. This is the concrete Task 1 recovery-plan addendum required by D-010/D-012 and TESTING section 6. It prepares acceptance; it does not authorize a run, approve a spike result, or change the protected TESTING.md.

## Candidate and safe preparation

The candidate is `src/IslandTaskbar/bin/x64/Release/net10.0-windows10.0.26100.0/IslandTaskbar.exe`, with its adjacent recovery helper. Exact binary/source hashes and the environment are recorded in `.diagnostics/Task1-Completion-20261203/Candidate.json`. A native run refuses changed candidate files and refuses to interfere with an existing IslandTaskbar or recovery-helper process.

The default command below only reads native window visibility, process identity, AppBar flags and work areas. It never launches the app/helper or changes the native taskbar:

```powershell
& tests/IslandTaskbar.TaskbarLifecycleTests/Invoke-NativeAcceptance.ps1
```

## Before each individually authorized run

1. The user must be physically present and watch for the entire run. Save important work. Confirm Task Manager can be opened with Ctrl+Shift+Esc and that its Run new task action is reachable.
2. Confirm the emergency helper path below exists. Read this recovery procedure. Record current native visibility, actual auto-hide setting, display/work areas and Windows build. The runner records read-only state and a before screenshot without changing preferences.
3. Request explicit authorization naming ONE scenario and the test IDs for this run. Record the user's actual reply, their presence, saved work and recovery-plan confirmation. General implementation authorization does not replace this record.
4. Use a fresh evidence directory. No loops of hiding runs, scheduled execution, unattended execution or automatic Explorer restarts are permitted.

## One run at a time

| Scenario | Tests covered | Action | Status |
|---|---|---|---|
| NormalExit | SAF-01 in the recorded current auto-hide setting, SAF-02, SAF-06, SAF-13 | Acquire; observe the island and taskbar edge; close normally; verify exact visibility/preferences/work areas and helper exit | Not run |
| ForceKill | SAF-04, SAF-06, SAF-13 | Acquire; terminate only the test-created main process; observe independent helper restoration and measure recovery time | Not run |
| ExplorerRestart | SAF-07, SAF-02, SAF-13 | User manually restarts Explorer in Task Manager; observe fresh-window reacquisition, then normal restoration | Not run |

Each later row or repeat needs new authorization. The auto-hide-on and auto-hide-off cases are distinct runs; the user changes that setting manually before authorizing the next run. The runner never changes that preference. Originally hidden states require separately recorded before/after evidence. A passing observed run does not establish behavior on untested Windows versions or display configurations.

After authorization, the execution form is:

```powershell
& tests/IslandTaskbar.TaskbarLifecycleTests/Invoke-NativeAcceptance.ps1 `
  -Scenario NormalExit -AuthorizedForThisRun -UserPresent -ImportantWorkSaved `
  -RecoveryPlanConfirmed -AuthorizationReference '<exact user reply and conversation reference>'
```

The four switches record previously obtained facts; they are not permission by themselves. `Prepare` is the default. Calling any hiding scenario without all confirmations refuses before app launch or evidence-directory creation.

During the eight-second ownership observation, the user moves the pointer along the original taskbar edge and watches for any second taskbar, flicker or unusable controls. The runner samples native visibility and saves before/owned/after screenshots, identities, AppBar flags, work areas, termination/recovery timing and results. User visual observations must also be recorded. A shell surface or focus check requiring Start/Search is performed only as part of an expressly described attended run; Task 2's separate acceptance report is not silently marked complete.

## Recovery procedure, available while the taskbar is hidden

1. **Normal recovery:** close IslandTaskbar normally. Its helper restores captured visibility and exits. Compare the actual taskbar, read-only state and preferences with the recorded before state.
2. **Main process unresponsive:** press Ctrl+Shift+Esc. In Task Manager's Details view, end ONLY the verified `IslandTaskbar.exe` main process created for this run. Do not end a process tree or the companion `IslandTaskbar.RecoveryHelper.exe`. The helper retains a verified main-process handle and restores the snapshot independently.
3. **Helper also unavailable or taskbar still missing:** Task Manager -> Run new task. Run the following complete command (quotes are required):

```text
"C:\Users\Nimox\OneDrive\Documents\Island\src\IslandTaskbar\bin\x64\Release\net10.0-windows10.0.26100.0\IslandTaskbar.RecoveryHelper.exe" --restore-saved
```

This starts a new standalone process and restores the exact encrypted saved visibility snapshot, including originally hidden windows. No running original main/watcher process is required. A live recovery owner or stale original identity is refused; data is retained. The runner attempts this saved-state fallback if exact restoration cannot be observed; the hiding test remains Failed. See [the independent recovery procedure](task2-independent-emergency-recovery.md). Do not substitute replacement handles or use a show-all command.

4. **Explorer is unresponsive:** use Task Manager to restart Windows Explorer manually. The runner never terminates or restarts Explorer. If Task Manager is inaccessible, Ctrl+Alt+Delete provides its system entry point. Do not run additional hiding tests while recovery is unresolved.
5. **Confirm recovery:** verify the native taskbar is reachable, Explorer is responsive, auto-hide remains as originally recorded, working area is unchanged, and test-created app/helper processes have exited. Preserve all evidence. Any failure to recover is Critical; stop and obtain fresh authorization after diagnosis and repair.

## Acceptance boundary

The safe suite demonstrates identity-safe retirement/reacquisition and independent crash recovery using real off-screen surrogate HWNDs. Real Explorer integration, pointer-edge behavior, actual auto-hide cases, visible handoff, and this manual recovery procedure still require the attended observations above. No native acceptance is claimed before those records exist.


Task2 update (2026-12-04): independent emergency restoration has now passed surrogate-only verification after terminating both original processes. Native-shell observations above remain Not run. The earlier candidate manifest is historical after the reliability change; refresh candidate hashes and obtain separate D-012 authorization before any actual hiding run.
