# US-012 clock and Contract99 verification implementation plan

**Goal:** Deliver US-012 and reconcile the existing text/DPI verification with real outer geometry and exact settings restoration.

**Architecture:** Keep Windows formatting and notifications behind narrow adapters, clock scheduling in a testable service, and XAML state on the dispatcher. Correct verification before making any text-layout production fix. The user's two detailed delivery specifications govern design and authorize execution in this checkout using the existing four sessions.

**Tech stack:** Existing C#/.NET 10, WinUI 3, Windows App SDK 2.7.0 and CsWin32; existing package-free console suites.

## Constraints and ownership

- Immutable: DESIGN_SYSTEM.md, TESTING.md, WindowsMediaSessionService.cs, MusicPrototypeViewModel.cs; initial SHA256 manifest is `.diagnostics/R1-Clock-TextScale-20261204/Initial/Protected.json`.
- Preserve Start/Search and native recovery. No Island-HC-Test, High Contrast/theme/color mutations, taskbar hiding, P23-TOPMOST-001 changes, new packages, handwritten P/Invoke, custom fonts, hardcoded colors, staging or commits.
- Preserve 88x26 idle, 320x68 Music, 420-DIP Taskbar and Y=0 attachment.
- One active work item per session. Existing checkout; explicit file ownership. Main builds, app launches, desktop verification and OS mutations are serialized through 1L.
- All text/DPI/resolution/pins mutations require exact snapshots and guaranteed finally restoration plus comparison. Hardware limits remain explicit.

## Design and review focus

- Read-only clock at the end of Taskbar content, using existing tokens and tabular digits. Calendar is deferred by SCOPE.md.
- Refresh from actual wall time at minute boundaries while displayed; refresh on reopening, Windows time/preferences changes and resume. Stop timers and detach native callbacks on close.
- Check midnight, backwards/forwards jumps, preference/zone changes, timer re-alignment and late dispatcher callbacks.
- Verify text scaling through Settings Apply, including same-process 150/200% changes and collapsed/reopened behavior; do not infer a production defect from registry-only notification.
- Prove geometry independently of inner button/stroke bounds. Check constrained scrolling and title containment as well as native top attachment.

## Work items / ledger

- [x] C1 (1A): inspect clock implementation and propose narrow core interfaces. No existing native clock found.
- [x] V1 (3A): inspect saved geometry and safe verification. Inner-toggle probes are wrong; existing broad restoration can mutate High Contrast.
- [x] T1 (4A): inspect text-scale evidence. Registry/broadcast live test is inconclusive; 150% button fits minimums; 200% remains unverified.
- [x] L0 (1L): capture protected/source hashes, commit and preexisting untracked report. Only initial untracked file was `docs/real-windows-taskbar-acceptance-20261204.md`; preserve it.
- [x] C2 (1A): clock core and Windows formatter delivered; 27 behavioral clock checks +21 existing shell checks; 2 additional Windows formatter checks. Red/green retained in ClockCore/.
- [x] V2 (3A): corrected Stage/Common/FinalRunner prepared; parser/static checks only. V2B telemetry/Settings ownership/clock-bound integration is in progress. No OS mutation lease issued.
- [x] R2 (4A): independently reviewed native polygon/outer measurement and restoration safety. TaskbarScrollViewer is correct outer Taskbar; Music requires measured outer telemetry and complete native-region comparison.
- [x] L1 (1L): integrated keyboard-readable clock and native clock/preference/resume notifications. Six native callback/lifetime checks passed. First Debug/Release builds had zero warnings/errors. ClockUI-R2 passed actual same-open minute update, keyboard traversal and reopen; exact desktop restoration verified. ClockUI-R3/R4 retained follow-up layout evidence; R4 line bounds fit and are not trimmed. Opt-in clock/surface telemetry added for rigorous verification; Release.ClockBounds build passed, final Debug rebuild still required.
- [x] R3/R3B (4A): package-free read-only native region comparison command delivered in AdapterTests. Release build zero warnings/errors; 26 hidden-fixture checks including Progress contract, equal-bounds/different-coverage, wrong PID and invalid inputs.
- [x] C3 (1A): both legacy geometry probes corrected to actual TaskbarScrollViewer. Safe parent wrapper prepared and statically checked; no execution yet.
- [ ] R4 (4A): independent clock code and visual review (active).
- [ ] R5 (1A): independent Contract99 settings/restoration safety review (active).
- [ ] R4A (4A): fix the confirmed regional/custom-format finding with Windows NLS and read-only native tests; emit ShowsSeconds based on the actual selected pattern.
- [ ] C4 (3A): add optional ClockSnapshot.ShowsSeconds and second/minute aligned scheduling; handle activation-time formatter failure without interrupting UI, with red/green tests.
- [ ] R5B (1A): fix six confirmed harness safety findings (persistent lease file, bounded cleanup/watchdog, Settings ownership/cleanup, reused ancestry, independent restoration).
- [ ] R3 (4A): review final bounded clock change after L1/C2; fix reported defects in explicit owner follow-ups.
- [ ] V3 (3A, exclusive execution lease): Debug/Release x64 builds, all nine Release --no-restore console suites, once each Release Verify-M4MediaRouting and Verify-M4Remaining. Record raw output and exit codes; require zero warnings/errors.
- [ ] V4 (3A, exclusive desktop lease): execute reviewed clean Baseline, Text150/200 and supported DPI100/125/150/175 plus640x480 subsets, with exact OS/pins restoration; save `.diagnostics/M4-Contract99-verify/Final/Report.md`.
- [ ] L2 (1L): independently inspect evidence and final diffs, protected hashes, original untracked-file hash, no staged files and no new stray test processes. Write US-012 delivery documentation and report both deliverables honestly.

If actual Settings Apply reveals a production layout defect, record the failing measurements and assign only that fix (with regression coverage) before rebuilding and rerunning affected verification. Do not widen scope or silently accept failures.

## Current checkpoint

Actual initial state in Initial/OS.json: 1920x1080@120Hz, 125% DPI (supported100/125/150/175), text registry100 and effective1, pins absent, native taskbar visible. Existing SystemSettings.exe PID4532 (creation2026-12-02T16:55:15.6091700Z) has no top-level UIA window and must be preserved; Settings mutation harness is being updated to track and close only a run-created window.

All clock UI runs restored resolution/DPI/text/appearance/pins/native taskbar and exited the owned preview. First ClockUI/ run failed due programmatic-focus auto-dismiss in the test; ClockUI-R2/ used real Shift+Tab/Tab and passed. No text/DPI/resolution/High Contrast/clock/timezone settings have been modified yet. No staging/commits. A potential footer-visual/measurement concern was sent to independent review rather than fixed without proof.

Intermediate ConsoleFinal/final-summary.json: all9 Release default safe suites eventually exited0, zero warnings/errors; retained stale ShellTests NETSDK1005 failure and first-launcher null-exit evidence. Existing BCL graph restored with ClockWindowsChecks=false, then default ShellTests passed48checks. Native/registry/protected state unchanged; no new test/compiler processes. These results precede R4A/C4 and will be superseded after those fixes.

Independent R4 confirmed preferred UI language/template formatting did not prove actual Windows Regional format/custom overrides; fixed minute cadence did not support custom seconds, and activation-time formatter exceptions escaped the UI path. Assigned R4A/C4 separately. UI measurement used intrinsic widths with stretched right-aligned text; setting each clock line HorizontalAlignment=Right makes its transformed bounds match actual arranged placement. Final focused/unfocused screenshot/native coverage still required.
