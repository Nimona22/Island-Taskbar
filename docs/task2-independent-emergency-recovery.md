# Task2: Independent emergency taskbar recovery

Date: 2026-12-04 (local). Status: implemented and verified with surrogate windows only.

## What changed

The previous `--emergency-show-native` mode did not meet the assignment: it showed every current taskbar and had no original snapshot once both processes were gone. That mode now refuses without changing windows and directs the user to saved-state recovery. Its show-all implementation was removed.

The watcher now validates the captured identities and transaction markers, then persists an encrypted recovery journal before sending READY. The existing main process cannot hide a window before that readiness message. A fresh invocation of the helper can restore from the journal with neither the original main process nor its watcher running.

## User command

Open Task Manager with Ctrl+Shift+Esc. Use **Run new task** to execute:

```text
"C:\Users\Nimox\OneDrive\Documents\Island\src\IslandTaskbar\bin\x64\Release\net10.0-windows10.0.26100.0\IslandTaskbar.RecoveryHelper.exe" --restore-saved
```

From PowerShell, the equivalent is:

```powershell
& 'C:\Users\Nimox\OneDrive\Documents\Island\src\IslandTaskbar\bin\x64\Release\net10.0-windows10.0.26100.0\IslandTaskbar.RecoveryHelper.exe' --restore-saved
```

This launches a new, standalone process. It needs no running main process, running watcher, administrator privileges, registry edit, Explorer restart, display-setting change or internet service. Normal application shutdown and automatic watcher recovery remain the first choices while those processes are responsive. The manual command refuses an active ownership transaction instead of racing it. If an original process is unresponsive, end only its verified instance in Task Manager before using the manual command; never terminate an arbitrary process tree.

The default command selects the current Windows user's session-specific native record. Multiple unresolved records are listed and refused rather than guessed. To locate and inspect a particular record from PowerShell:

```powershell
Get-ChildItem "$env:LOCALAPPDATA\IslandTaskbar\Recovery\native-*.recovery.json"
& '<full path to IslandTaskbar.RecoveryHelper.exe>' --inspect-saved '<full recovery-record path>'
& '<full path to IslandTaskbar.RecoveryHelper.exe>' --restore-saved '<the same full recovery-record path>'
```

Use the actual paths printed or listed, not the angle-bracket placeholders. `--inspect-saved` is read-only. Surrogate records are deliberately excluded from default native recovery; the tests use explicit surrogate paths.

If no saved record exists, the command reports that fact and changes no windows. It cannot reconstruct data from versions that never persisted a snapshot. A second invocation after successful recovery is a harmless no-op.

## Identity and failure behavior

Before any manual visibility write, ALL original targets must match HWND, process ID, process creation time, thread ID, window class, current interactive session, and the transaction-specific window property. The saved Windows user and session must also match. Surrogate mode additionally accepts only explicitly titled lifecycle-test WinForms windows. Native mode accepts only Explorer taskbar classes. Identity/marker checks are repeated while restoring and before the success commit.

An originally hidden window is restored to hidden. Auto-hide preferences are observed but never rewritten. No current or replacement taskbar is blindly made visible.

On a destroyed/replaced window, missing marker, bad authentication, unsupported schema, unsafe ACL, linked file, unresolved live owner, or failed write/commit, recovery refuses or returns failure and retains its data. A stale preflight refuses the whole batch before changing even a still-valid window. Do not edit the file, substitute handles/PIDs, or use an old snapshot to change replacement windows. Preserve it and inspect the recorded identities for diagnosis. A vanished original window cannot be restored by pretending its replacement is the same window.

## Secure data and completion ordering

Runtime directory: `%LOCALAPPDATA%\IslandTaskbar\Recovery`. Each transaction has its own `native-<session>-<transaction>.recovery.json` or `surrogate-<session>-<transaction>.recovery.json`; pending data is never overwritten by a new acquisition.

The outer JSON has schema version 1, a `DPAPI.CurrentUser` protection label and base64 ciphertext. The authenticated, encrypted inner JSON holds the exact snapshot, owner SID/session, actual main/helper creation identities, creation UTC and completion status. Current-user DPAPI uses application-specific entropy and forbids a protection UI. The recovery directory/files grant access only to their Windows owner and SYSTEM. Reads are bounded; unsafe ownership/ACLs and reparse points are refused. Writes use a private temporary file, flush-to-disk, and atomic move/replace. No plaintext recovery snapshot is persisted by production code.

The states are:

- `Active`: original state still needs recovery; its markers and encrypted record must survive failures.
- `Restored`: every original target's captured visibility was verified and the success state committed. Marker/file cleanup can be retried without reapplying visibility.
- `RetiredStale`: an automatic transaction restored valid surviving windows but original windows had disappeared. Its encrypted data is retained; manual recovery rejects it and never changes replacement windows. This allows the existing fresh-window acquisition policy without discarding stale evidence.

All original markers remain in place until the successful restoration commit. The journal is deleted only after verified restoration and marker cleanup. A locked completion file therefore leaves recoverable state/markers for a later retry. A manual failure does not convert into successful cleanup.

## Executed verification

Evidence root: `.diagnostics/Task2-EmergencyRecovery-20261204/`.

- `Emergency.Red.log`: the existing helper allowed hiding without a durable independent snapshot; the new behavioral test failed as expected.
- `Build.Release.log`: complete Release x64 solution build, exit 0, zero warnings and errors.
- `Lifecycle.Full.log`: **159 PASS assertions**, exit 0, zero failed assertions or compiler warnings, including all existing lifecycle, IPC, force-kill, capture-race, blocked-pump and replacement checks.
- `Full/Emergency/*.owned.json` and `*.inspect.log`: captured surrogate state and actual main/watcher process identities. The test verifies the watcher's creation identity, forcibly terminates that watcher and its test-created main-role worker, then starts a fresh recovery process. The separate host keeps the surrogate HWNDs alive, as Explorer would when the app/helper fail.
- `exact.*`: a live owner is refused; after both processes exit, exact visible/hidden restoration succeeds, the journal is removed and a repeated command changes nothing.
- `locked-commit.*`: a denied completion replacement returns failure and retains data/markers; retry after releasing the test lock succeeds and clears the record.
- `tampered.*`: DPAPI tampering is rejected before a visibility change; retained data can be repaired from the test's original ciphertext and retried successfully.
- `stale.*`: a destroyed original HWND is rejected before any other surrogate is changed; encrypted failure data is retained.
- `missing-marker.*`: a recycled-identity/marker-loss case is rejected as a batch; restoring only the test-owned marker permits exact recovery.

The suite also verifies owner/SYSTEM-only file ACLs and that encrypted files do not expose plaintext window details. It asserts the actual Windows taskbar's visibility and AppBar flags are unchanged across the full suite. No real taskbar hiding/restoration, Explorer restart, registry/display change, administrator elevation or internet operation was used. The token was non-administrator. Protected hashes, artifact hashes, environment, retained surrogate evidence and process cleanup are recorded in the accompanying manifest.

The first focused run also exposed a test-only readiness-file sharing race. The fixture now publishes readiness with an atomic move; the affected case and the complete suite subsequently passed. This was separate from the encrypted production journal, which already uses atomic writes.

## Scope and remaining boundary

This completes Task2's requested surrogate verification. It does not approve or claim real-Explorer acceptance. Prior Task1 native-acceptance candidate hashes are now historical and must be refreshed against this new Release before any separately authorized, attended hiding run. Failure-only surrogate journals are deliberately retained as encrypted evidence; they cannot authorize native-taskbar changes. The four protected files, App.xaml.cs, TaskbarLifecycleService.cs, staging, commits, and Island-HC-Test were left untouched by this task.

Final independent read-only review through the existing coordination session found no blocking issues. Receipt and source/binary hashes are recorded in `.diagnostics/Task2-EmergencyRecovery-20261204/Review.md` and `Evidence.Final.json`.
