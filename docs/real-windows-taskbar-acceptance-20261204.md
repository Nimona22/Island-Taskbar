# Real Windows Taskbar Acceptance — 2026-12-04

**Recorded lifecycle outcomes: Stage 1 PASS; Stage 2 PASS. Exact original native state restored.** The READY ordering evidence is a verified code-path gate plus an authenticated live journal and helper identity; the private pipe message itself was not captured. That limitation is retained explicitly below.

## Evidence and authorization

Repository: `C:\Users\Nimox\OneDrive\Documents\Island`.

Current evidence: `.diagnostics/RealTaskbar-Acceptance-20261204-R3/`. Completed normal-lifecycle evidence remains at `.diagnostics/RealTaskbar-Acceptance-20261204-R2/Stage1-NormalExit-Retry/`; it was inspected and preserved, not executed again. R3's `Stage1.PreservedEvidence.Manifest.json` records its file hashes. The previous status report is preserved as `R3/Report.PreviousStatus.md`.

The current user explicitly instructed: “User has explicitly authorized temporarily hiding the actual Windows taskbar. Execute the controlled acceptance test.” Both stages and the precise saved-state fallback were authorized. Earlier recorded attendance, saved-work, recovery-plan and idle-session confirmations are retained in `R2/authorization.retry.json` and copied with the current continuation scope into `R3/authorization.json`. These earlier confirmations are historical user statements, not newly solicited confirmations.

The continuation performed a fresh read-only preflight, verified the existing Stage 1 pass and its exact restoration against current state, then executed only the outstanding Stage 2 action with the corrected observer. No completed stage was repeated.

Environment: Windows 11 Pro, build 26300, x64; current repository HEAD `2bb9c522859329909c51cb1a47507594a334d1b4`. Stage 1 ran at approximately 01:25 UTC (04:25 local); Stage 2 ran at 02:08 UTC (05:08 local), December 4, 2026, UTC+03:00. `Preflight.Environment.json` records the environment and physical display controller configuration.

## Preflight and candidate provenance

Read-only `Prepare` passed. Before the live Stage 2 launch:

- All **150** candidate/source/dependency/protected-file checks matched `R2/Candidate.ObserverIdentityFixed.json`; a copy is `R3/Candidate.json`. The same checks matched after the run.
- No IslandTaskbar main or recovery-helper process existed. No native recovery journal existed. The native recovery-ownership mutex was absent. The observer repeats these checks before launching.
- The historical unrelated app PID **11888** from Task2 was absent. Task2 did not record its creation identity; no PID alone was treated as authority to terminate anything. It was never modified or terminated.
- The captured native window, Explorer identity and responsiveness, AppBar state, DPI, display/work area and theme were recorded before the run. The native state matched the completed Stage 1 final state exactly (`Stage2.Gate.json`).
- The exact standalone recovery executable existed and matched the verified candidate. Its command was saved before launch. It was ready but was not needed or invoked.

The original Task2 evidence is `.diagnostics/Task2-EmergencyRecovery-20261204/Evidence.Final.json`. Its older app/helper payloads were built at HEAD `0a1c82718c0eb864f1f2114c950a415609f358d9`. They are historical, not falsely reported as identical to today's payloads. R2 refreshed the Release candidate at the current HEAD, retained Task2 recovery-source hashes, recorded source provenance and executed the safe lifecycle suite with **159 total success assertions** and exit 0. Its fresh Release build had zero warnings/errors. This continuation rebuilt neither production code nor the observer; it verified the exact refreshed candidate and corrected observer byte-for-byte.

Release directory: `src/IslandTaskbar/bin/x64/Release/net10.0-windows10.0.26100.0/`.

| File | Verified SHA-256 |
|---|---|
| IslandTaskbar.exe | `F25D2D9A6E2E9F0B1F185F65B7479A35EFA70948F3F2C7E79E3F89A5FD63C115` |
| IslandTaskbar.dll | `704A8A0792DABEDF5919C59839C1F374956F0A184B808B1363D45814DB9F0E59` |
| IslandTaskbar.RecoveryHelper.exe | `D4CE473141748CDF546687F9000F5AF9DB457B9F7FF6DEB987018BF4DD81C82F` |
| IslandTaskbar.RecoveryHelper.dll | `E92F325CA575A06CF3702F1867D31EB6C65B781496F71FA5C2E7B2270CAD7E33` |

Full checks: `Candidate.HashChecks.Before.json` and `Candidate.HashChecks.After.json`. The exact observer source, executable and dependencies are also pinned there.

## Stage 1 — normal lifecycle: PASS, preserved completed run

Evidence: `R2/Stage1-NormalExit-Retry/`.

The verified Release executable launched with `--native-taskbar`. The authenticated active journal matched the captured original snapshot and actual main/helper process creation identities. All captured native taskbar windows became hidden. Explorer remained responsive, with stable identity, AppBar state, DPI and work area during ownership.

The observer requested the main window's normal close path. The main process exited **0**; the helper restored the original visibility, committed/cleaned the transaction and exited. No forced termination or standalone fallback was used in this passing stage. Exact before/after comparison and unchanged theme were verified again during this continuation.

The recorded action-to-result elapsed value was **719 ms**, including restoration verification and observer work. It is not an isolated measurement of helper execution latency.

| Process | PID | Process creation UTC ticks | Session |
|---|---:|---:|---:|
| Main | 12332 | 639319443168787514 | 1 |
| Helper | 18716 | 639319443173439733 | 1 |

Both executable paths were the verified Release directory above. Transaction: `1f90e869-b399-4abc-a18e-55a1eccba947`. Exact identities and paths appear in `main.identity.json`, `helper.identity.json`, `active-journal.inspect.json`, `events.json` and `result.json`. No native journal remained afterward.

## Stage 2 — unexpected termination: PASS, executed continuation

Evidence: `R3/Stage2-ForceKill/`.

The corrected, hashed observer launched the verified Release app with `--native-taskbar`. It authenticated the active native journal, verified that it bound the exact main/helper identities and original snapshot, and validated the transaction-specific target markers. It then verified all captured native windows hidden with the real IslandTaskbar main window present, and sampled stable ownership and Explorer responsiveness before terminating anything.

| Process | PID | Process creation UTC ticks | Session |
|---|---:|---:|---:|
| Main | 3656 | 639319468941171074 | 1 |
| Helper | 2136 | 639319468947792266 | 1 |

At `2026-12-04T02:08:20.0209095Z`, the observer issued `Kill(false)` only on the verified test main process object. It did not terminate a process tree, Explorer, or the helper. The main exited with **-1**, as expected for this termination. The live helper independently restored the captured state and exited.

Automatic restoration was bounded by a 15-second observation deadline and succeeded. The recorded action-to-result elapsed value was **697 ms**, including verification and observer work. Exact native restoration, main/helper exit and zero remaining native journals were verified. The standalone fallback and watcher-termination fallback were unnecessary and were not executed.

Transaction: `33695953-bdcb-4cf1-bd5c-d0d892cf24c3`. The authenticated active record was `native-1-33695953bdcb4cf1bd5cd0d892cf24c3.recovery.json`. Its inspected contents, original window identities, process identities and marker are retained in `active-journal.inspect.json`. `Stage2.Observer.log` and `Stage2.Exit.json` record observer exit **0**. `events.json`, `owned.json`, `before.json`, `after.json`, screenshots and `result.json` preserve the execution observations.

## Exact original and final state

One native taskbar window was captured. Both passing stages recorded it hidden during ownership and restored to the exact original visibility afterward. Final read-only verification independently matched the preflight snapshot.

| Property | Original | Final |
|---|---|---|
| Window class | Shell_TrayWnd | Same |
| HWND | 65856 | 65856 |
| Native visibility (IsWindowVisible) | Visible | Visible |
| Explorer PID | 11700 | 11700 |
| Explorer creation UTC ticks | 639318265294412985 | Same |
| Window thread ID | 12124 | 12124 |
| AppBar state, raw | 1 | 1 |
| Taskbar window DPI | 120 | 120 |
| Probe display / work area | DISPLAY1; 1536 × 864 at (0,0) | Same |
| Explorer WM_NULL response | Responsive | Responsive |

Raw AppBar state 1 retains the original auto-hide flag. It was observed, never rewritten. A visible HWND flag does not claim the auto-hidden taskbar is visibly expanded in every screenshot. The display controller reported 1920 × 1080 at 120 Hz; the WinForms observer recorded 1536 × 864 at DPI 120. These are different coordinate observations of the unchanged display, not a resolution change made by this test.

Theme stayed `Custom.theme`, apps/system light-mode values 0, High Contrast flags `126`, and text scale 100. No attempt was made to repair or reinterpret prior accessibility state. Theme-before/after files match exactly for both stages. Screenshots were retained and Stage 2 owned/after screenshots inspected; no additional human pointer-edge or Start/Search acceptance is claimed.

## READY ordering evidence and limitation

The hash-verified helper persists its authenticated journal before sending `READY <transaction> <helper-pid>`. The hash-verified `TaskbarRecoveryAgent.ArmAsync` requires that exact response and a live helper before returning. The lifecycle awaits that method and checks the lease before each hide. Each passing native run had an authenticated live journal binding the actual helper/main and captured target identities.

This supports the READY-before-hide ordering through the verified executable's control-flow gate and runtime acquisition evidence. **No direct READY pipe message or timestamp was captured.** In both passing runs the observer first read the journal after native hiding had already happened (`JournalObservedWhileOriginalVisibility=false`). A durable journal alone is not presented as direct proof that the pipe response was observed. See each stage's `readiness-evidence.json`. No extra hiding run was performed merely to improve instrumentation.

## Recovery data and prepared command

The successful normal/helper recovery paths cleaned their native transaction journals. Final native journal count: **0**. The **five** existing surrogate journals remained present with unchanged inventory/hashes; they were never selected for native restoration or deleted. No uncertain native restoration remains. Diagnostic inspections and all historical failure evidence were retained.

Prepared exact command, not executed:

```powershell
& 'C:\Users\Nimox\OneDrive\Documents\Island\src\IslandTaskbar\bin\x64\Release\net10.0-windows10.0.26100.0\IslandTaskbar.RecoveryHelper.exe' --restore-saved
```

No removed show-all command was used. `FinalReadOnly/` independently confirms restored native state and absent app/helper owner; `FinalVerification.json`, `Journals.Final.Inventory.json` and `Protected.Final.json` record final checks.

## Earlier failures and deviations retained

1. The original R2 Stage 1 attempt used a startup-only visibility validator after hiding. The observer stopped; its cleanup requested normal close and then terminated only its own verified main when startup did not close in time. The watcher restored exact state. This attempt remains failed and was never relabeled as a pass. The subsequent approved Stage 1 retry is the passing run above.
2. The first R2 Stage 2 attempt hit a process-module identity `NullReferenceException` before recording main/helper identities or issuing its intended force-kill action. Cleanup acted only on its exact launched process object; exact restoration and no remaining native journals were recorded. This remains a failed observer attempt, not a completed Stage 2. The corrected observer's identity-only checks and candidate are preserved in R2.
3. This continuation used those already-corrected, hash-verified observer artifacts and the current user's explicit authorization. It preserved completed Stage 1 instead of repeating it, then completed the previously outstanding Stage 2. No production source change was required.

## Protected files and final preservation

All four protected files matched their saved Task2 hashes before and after this continuation:

| Protected file | Unchanged SHA-256 |
|---|---|
| DESIGN_SYSTEM.md | `EA0EEE61372175A20BFFF4851D5A4B29B42CC70DB89CF5A6AA67624E00447229` |
| TESTING.md | `1C7FD3E557F412729DFE331F7A5586F30454B6C317B8A7923D6B36721D3B263C` |
| src/IslandTaskbar/Adapters/Implementations/WindowsMediaSessionService.cs | `AEA8219443A99B67C63EF10944B8CBF17864C9A96960BFAF2395953D9F378AD4` |
| src/IslandTaskbar/ViewModels/MusicPrototypeViewModel.cs | `3C69F34E7D36B9B3FF1E09E6060975E69E0C2A6CACAD9FC921F34216E3D4ECCD` |

No app/helper remains running. Explorer was not terminated or restarted. No registry settings, display/DPI/resolution settings or theme were changed. No broad show operation occurred. No staging, commit, reset, stash or clean was performed. `Island-HC-Test` was not accessed. Continuation writes are confined to this report and R3 diagnostic evidence.
