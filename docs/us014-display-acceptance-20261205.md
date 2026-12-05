# US-014 supervised display acceptance — December 5, 2026

**Result: BLOCKED at GUI preflight. Desktop acceptance is not complete. No Windows setting was changed.**

The user authorized temporary resolution/scaling changes and required stopping before changes if GUI automation was unavailable. Both `orca computer capabilities --json` and `orca computer list-apps --json` returned `runtime_unavailable`: Orca runtime metadata was absent. `orca status --json` independently reported `app.running=false`, `runtime.state=not_running`, `reachable=false`. The bundled Computer Use skill was read, but this session exposes no `node_repl` tool for its required `@oai/sky` runtime. No alternate UI Automation or registry-write workaround was used. Orca and Windows Settings were not launched or restarted.

## Revision and candidate

- Source HEAD: `c0d8f0a4be721ec50bf9d6e1f93ad63137fd196a` (commit subject `msg`), initially clean Git state. No source edits, staging, commits, resets, stashes or cleaning.
- Release directory: `src/IslandTaskbar/bin/x64/Release/net10.0-windows10.0.26100.0/`.
- `IslandTaskbar.exe` SHA-256: `96FB8885F6EC91293FD6684507FBC1D951C95F2DF38CB74CE401970DB4050E6D`.
- `IslandTaskbar.dll` SHA-256: `EEEB63BA59B5BF25E56B63A2B189C2308F093BE58932D6FB829DC1FFD1130B67`, matching `docs/us014-display-delivery.md` exactly. Existing artifact hashes were captured before/after; no rebuild or app launch was performed.
- Environment: Windows `10.0.26300.0`, .NET SDK `10.0.404`, E. Africa Standard Time (UTC+03). Evidence timestamps use UTC; collection occurred just after midnight local on December 5.

## Settings ledger

Every row below had **no test value applied**. No intentional or accidental settings changes occurred. “Not verified” is an explicit preflight gap, not a claim that a setting was restored.

| Setting | Original value | Test value(s) | Final value | Restored? |
|---|---|---|---|---|
| Resolution | WMI reports 1920×1080 | None | WMI reports 1920×1080 | Not needed; unchanged readback |
| Refresh rate | WMI reports 120 Hz | None | WMI reports 120 Hz | Not needed; unchanged readback |
| Active/primary display | One enumerated display, `\\.\DISPLAY1`, primary | None | Same display, primary | Not needed; unchanged readback |
| Display topology | One enumerated screen at origin (0,0) | None | Same screen enumeration | Not needed; topology UI not independently verified |
| Display orientation | Not verified | None | Not verified | Not needed; never changed |
| Windows display scaling | Effective percentage not verified | None | Not verified | Not needed; never changed |
| Windows text size | UISettings factor 1.0; registry observation 100 | None | Same values | Not needed; unchanged readback |
| HDR / advanced color | Not verified | None | Not verified | Not needed; never changed |
| Night Light | Not verified | None | Not verified | Not needed; never changed |
| Theme | `Custom.theme`; apps/system dark (`AppsUseLightTheme=0`, `SystemUsesLightTheme=0`) | None | Same values | Not needed; unchanged readback |
| High Contrast | Off, via AccessibilitySettings | None | Off | Not needed; unchanged readback |
| Animation effects | Enabled, via UISettings | None | Enabled | Not needed; unchanged readback |
| Narrator | No process observed | None | No process observed | Not needed; never started |

Resolution and refresh rate are read-only `Win32_VideoController` observations, not Windows Settings screenshots. The non-DPI-aware screen observer reported 1536×864 logical bounds, whereas WMI reported 1920×1080 physical resolution. This is recorded as observer virtualization; it is **not** an IslandTaskbar geometry result or proof of the selected scaling percentage. Registry `LogPixels=115` and `Win8DpiScaling=0` were read only and were not interpreted as effective per-monitor DPI.

Inspected but never changed: resolution, refresh rate, primary/screen enumeration, theme, High Contrast, animation effects, text size, Narrator process state and native taskbar state. Orientation, effective scaling, HDR and Night Light were not successfully inspected. No orientation, primary assignment, topology, HDR, Night Light, theme, contrast, text-size or unrelated accessibility action was attempted. No sign-out, reboot, registry write or Explorer operation occurred.

## Preflight health and preservation

- Native taskbar: `Shell_TrayWnd`, HWND `65856`, Explorer PID `11700`, visible before and after. AppBar state remained `1`. Explorer reported `Responding=true` with unchanged process identity. Actual taskbar input responsiveness was **not exercised**, so full desktop-health acceptance is not claimed.
- Pre-existing Windows Settings PID `4532` reported `Responding=false`. It was left untouched. This is an observation, not a newly diagnosed hang or a test-caused change.
- No IslandTaskbar, recovery-helper or Narrator process was observed before or after. No preview process was started, so there was no app process to close. Two short-lived existing test-observer invocations used only `--native-state`; they exited normally and never acquired native taskbar ownership.
- Eight pre-existing `surrogate-*.recovery.json` records were inventoried by filename/length/hash. No `native-*.recovery.json` was observed. All journal hashes remained unchanged; none was decrypted, restored, deleted or edited.
- All four protected files match `.diagnostics/coordination/Protected.Initial.json`: `DESIGN_SYSTEM.md`, `TESTING.md`, `src/IslandTaskbar/Adapters/Implementations/WindowsMediaSessionService.cs`, and `src/IslandTaskbar/ViewModels/MusicPrototypeViewModel.cs`.
- Before/after hashes match for all tracked files under `src` and the recorded Release artifacts. Existing feature implementations and diagnostics were preserved. `Island-HC-Test` was not accessed or changed. The only new repository report is this file; supporting collection files are under the requested diagnostics directory.

## Configuration tests and results

Classification: requested desktop checks **Manual / Safe (S), preview only**. Performed checks are **Auto-eligible / Safe (S), read-only**.

| Check | Result |
|---|---|
| Current resolution observed | 1920×1080 at reported 120 Hz; observation only |
| Available supported scale list | Blocked: GUI preflight unavailable |
| 100%, 125%, 150%, 175%, 200% live scaling | All blocked; none selected |
| Alternate supported resolutions, including 2560×1440 if offered | Blocked; available mode list not read, so hardware support is not inferred |
| Live native notification handling and geometry recalculation | Not run |
| Top-edge attachment and horizontal centering | Not run; no IslandTaskbar geometry measurement |
| Stale geometry rejection during live transitions | Not run |
| Text, icons, hit targets, keyboard/pointer usability | Not run |
| Continued operation without restarting IslandTaskbar | Not run; no preview launch |
| Screenshots / actual changed-configuration desktop evidence | None collected |

No mode is labeled unsupported based on this run: availability could not be inspected. No sign-out/restart warning was encountered because no setting was selected.

## Build and automated test status

No build or regression suite was rerun during this blocked acceptance. Existing delivery evidence was inspected only: `.diagnostics/US014/build.txt` records Release x64 success with 0 warnings/errors; `.diagnostics/US014/shell.txt` records 123 checks. The prior delivery report records 5 native notification checks and surrogate recovery checks. These historical results are **not fresh desktop acceptance results**. The current Release DLL hash matches that prior delivery.

## Cleanup and independent verification

The read-only collection script uses `try/finally` to capture final state, protected/artifact/source hashes and process observations even on collection failure. No display mutation path was entered, so restoration was not required. Separate before/after native-state observer processes and fresh WMI/WinRT/registry reads matched for the fields collected. Explorer identity, native visibility/AppBar flags, enumerated screens, display-controller readings, theme/accessibility values and journal hashes were unchanged.

**Full independent display restoration verification was not performed**: effective scaling, orientation, HDR and Night Light remain unknown. No changed-setting restoration success is claimed. No test-owned app/helper remains, and no unrelated process was terminated. Completion requires another session with working GUI automation, full preflight, live supported tests and independently verified restoration.

## Evidence paths

Root: `.diagnostics/R1-Acceptance-20261205/US014/`

- `gui-capabilities.json`, `gui-apps.json`, `gui-status.json`: actual GUI availability failures and runtime state.
- `revision.json`, `git.before.json`, `git.final.json`: revision and collection-time Git state.
- `baseline.json`, `final.json`: fresh read-only configuration/process/taskbar/journal observations.
- `artifacts.before.json`, `artifacts.final.json`: Release binary hashes.
- `protected.before.json`, `protected.final.json`, `source.before.json`, `source.final.json`: preservation evidence.
- `acceptance.json`, `cleanup.json`, `verification.json`: blocked outcome, no-change cleanup and independent comparisons.
- `Collect-Preflight.ps1`: exact read-only collector; no settings writes or GUI mutations.
