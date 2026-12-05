# High Contrast reliability engineering — December 5, 2026

Implemented High Contrast startup detection, UI-dispatched live transitions, an opaque system-color fallback, normal palette restoration and guarded backdrop cleanup. Release x64 and automated/surrogate checks pass. **Real High Contrast desktop acceptance remains Not run.** No GUI automation, OS theme/High Contrast/display change or registry write was attempted.

## Evidence and diagnosis

Reviewed `Phase52.M4.AccessibilityDisplayFollowup/application-errors.json`, `Phase52.M4.AccessibilityDisplayFollowup.md` and `Phase52.M4.HighContrastCrashCapture.md`. The historical event reports exception `0xc000027b` in `Microsoft.UI.Xaml.dll` during contrast verification on Windows build 26300. No dump or root-cause analysis established the failing operation. This delivery does **not** attribute that crash to acrylic, DWM or XAML resources and does not claim reproduction or proof of a fix for that specific native failure.

The current source had independently observable gaps: unconditional acrylic startup, no High Contrast listener, custom fixed-color/translucent brushes, and unguarded backdrop connection/disconnection. The implementation addresses those gaps.

## Implementation and decisions

- `WindowsHighContrastSource` wraps WinRT `AccessibilitySettings`, including current state and `HighContrastChanged`. Monitoring subscribes before the initial state read. Acrylic is not attached until the coordinator has read that state; the actual target connection checks it again to cover a change between construction and connection.
- `HighContrastCoordinator` receives only narrow interfaces. Initial application happens on the constructing UI thread. Arbitrary event threads enqueue a single dispatcher request using an interlocked gate. Queued work reads current state and is suppressed after shutdown. Normal duplicate notifications do no work; same-mode High Contrast notifications re-read system colors, supporting a contrast palette change without an off/on cycle.
- High Contrast detaches acrylic, disables DWM frame extension through a CsWin32 adapter, and recolors existing named brush instances from Windows `Window`, `WindowText`, `GrayText` and `Highlight` roles. Surface colors and gradient stops are forced opaque. Updating existing instances also updates StaticResource consumers, generated waveform/ring brushes and running-window indicator bindings.
- `ContrastPalette` captures exact original colors/gradient stops and restores them when contrast is disabled. Normal successful acrylic tint, dimensions and palette values are retained. The idle surface's original brush is restored. No style dictionary or protected design document was rewritten.
- Opaque mode suppresses decorative motion and geometry cross-fades; it snaps to the current idle/expanded endpoint, preserving a pending keyboard expansion's focus transfer. Existing control names, keyboard handlers and automation identities remain; the common custom button style explicitly enables system focus visuals.
- Managed backdrop initialization, connection, transition and cleanup failures are reported and select an opaque system-color fallback. An asynchronous failure is associated with its originating backdrop; delayed errors from detached instances cannot replace a newer appearance. Unsupported acrylic is routed to that same fallback.
- Partial controller initialization disconnects/disposes the partial resource. Cleanup independently attempts composition target detachment, brush/compositor disposal and acrylic controller release even if an earlier cleanup step fails. Closed-window callbacks are suppressed; native effects adapter owns no native allocation.
- The window's initial opaque mode is passed into overlay configuration so that later native setup cannot re-enable frame effects after startup fallback.
- Failures invalidate the coordinator's last-applied state. This matters after a failed live activation: the subsequent return to normal must still restore normal colors. A regression was executed red before this fix and green afterwards.

No package was added. Tests use the existing console/BCL harness. Failure handling covers managed exceptions from these operations; a native fail-fast such as the undiagnosed historical event cannot be guaranteed recoverable with managed catches. If even the fallback's system-color/XAML operations fail, the error is reported; readability cannot be promised in that exceptional case.

## Changed files owned by this delivery

| Files under `src/IslandTaskbar/` | Purpose |
|---|---|
| `Adapters/Interfaces/IHighContrastSource.cs`, `Adapters/Implementations/WindowsHighContrastSource.cs` | WinRT state/change boundary and event cleanup |
| `Adapters/Interfaces/IIslandAppearance.cs`, `Services/HighContrastCoordinator.cs` | Tested state coordination, dispatch, failure and lifetime behavior |
| `Adapters/Interfaces/IIslandBackdropEffects.cs`, `Adapters/Implementations/WindowsIslandBackdropEffects.cs` | Owned-window DWM enable/disable through existing CsWin32 |
| `Models/ContrastPalette.cs` | System-role mapping and exact normal-value restoration |
| `Presentation/Backdrops/IslandAppearance.cs` | Live palette application, backdrop switching and stale-failure rejection |
| `Presentation/Backdrops/BackdropLifetime.cs` | Partial setup and independent cleanup guarantees |
| `Presentation/Backdrops/TransparentIslandBackdrop.cs` | High Contrast recheck, guarded connection/disconnection and error reporting |
| `Presentation/Windows/IslandWindow.xaml`, `.xaml.cs` | Appearance integration, opaque-mode motion and focus preservation, shutdown disposal |
| `Adapters/Implementations/WindowsAppSdkIslandWindowAdapter.cs`, `App.xaml.cs` | Preserve opaque mode through native overlay initialization |

Also added `tests/IslandTaskbar.ShellTests/HighContrastChecks.cs`, updated its project/runner, and added `docs/superpowers/plans/2026-12-05-high-contrast-reliability.md` and this report.

**Concurrent work preserved:** During this task, another writer changed `Win32WindowSystem.cs`, `IslandPrototypeGeometry.cs`, `IslandSurfaceOutline.cs`, parts of `IslandWindow.xaml.cs`, and the normal CU1 fallback composition path in `TransparentIslandBackdrop.cs`. Those edits were retained, not reverted or claimed as High Contrast work. The shared final build includes them. Existing untracked `docs/us014-display-acceptance-20261205.md` retained its recorded hash. No staging, commits, resets, stashes or cleaning. `Island-HC-Test` was not accessed or changed. All four protected files still match their historical hashes.

## Executed verification

Environment: Windows `10.0.26300.0`, x64, .NET SDK `10.0.404`; HEAD `c0d8f0a4be721ec50bf9d6e1f93ad63137fd196a` plus uncommitted delivery and concurrent changes. Final Release DLL SHA-256: `EE5BAD3CD2CC8799AA06E02E5CBB12274463E19E487EC9DAC6A645A631678106`.

All executed tests are **Auto-eligible / Safe (S)**. The recovery suite manipulates only private surrogate windows and its own test processes; its final native-state comparison confirms the user's taskbar visibility/AppBar flags are unchanged.

| Command | Result | Evidence under `.diagnostics/HighContrast-Reliability-20261205/` |
|---|---|---|
| `dotnet build IslandTaskbar.sln -c Release -p:Platform=x64 --no-restore` | Passed, 0 warnings / 0 errors | `build.txt` |
| `dotnet run --project tests/IslandTaskbar.ShellTests -c Release --no-launch-profile` | Passed, 159 assertions: 36 High Contrast, 46 display, 21 shell, 43 clock, 13 settings | `shell.txt` |
| `dotnet run --project tests/IslandTaskbar.TaskbarLifecycleTests -c Release --no-launch-profile -- --components-only` | Passed, 61 assertions | `lifecycle-components.txt` |
| `dotnet run --project tests/IslandTaskbar.TaskbarLifecycleTests -c Release --no-build --no-launch-profile -- --display-only` | Passed, 5 native notification checks | `native-display.txt` |
| `dotnet run --project tests/IslandTaskbar.TaskbarLifecycleTests -c Release --no-build --no-launch-profile -- .diagnostics/HighContrast-Reliability-20261205/Recovery` | Passed, 158 PASS assertions plus forced-termination conclusion | `recovery.txt`, `Recovery/` |
| `git diff --check` | Passed; only Git line-ending conversion notices | Executed console output |

High Contrast checks cover enabled/disabled startup, both live directions, repeated and concurrent notifications, latest state after queueing, pending shutdown, rejected dispatch, initialization and asynchronous failure, failed live activation followed by normal restoration, state-read/fallback errors, disposal errors, partial native setup cleanup, and exact normal palette restoration. Fake appearance/resources exercise logic and failure behavior; they do **not** exercise actual WinUI rendering, contrast palette selection, system focus rendering or the historic native exception.

Independent read-only code review found and prompted fixes for failed-transition restoration, interrupted keyboard expansion focus, unsupported acrylic fallback, and cleanup exceptions skipping later releases. Final targeted review reported no remaining blocking correctness findings.

Additional evidence: `live-transition-red.txt` records the expected failing regression before its fix; `summary.json` records final revision/hash/results/process observations; `protected.json` and `protected.final.json` record protected hashes; `preserved-acceptance-report.json` records the prior report hash. Explorer PID `11700` remained responsive; no application/helper process remained after the surrogate suite. No product window or GUI acceptance was launched.

## Manual desktop acceptance — Not run

Classification: **Manual / Safe (S), preview only**. Perform later with working GUI automation or an attended tester and explicit authorization to change High Contrast. Do not run native-taskbar replacement mode. Keep the historical crash unresolved until actual evidence supports a diagnosis.

1. Record candidate hashes/revision, Windows build, display/text settings, theme, current contrast scheme, animation settings, Explorer identity and native taskbar visibility. Record existing app processes and journals; leave unrelated processes/data untouched. Arrange a `try/finally` or external supervised restoration procedure before changing settings.
2. With contrast off, start preview with no `--native-taskbar` argument. Capture idle and expanded Taskbar Mode/Music Mode, normal colors/backdrop and keyboard focus. Confirm Start/Search entry controls, clock/date, Settings and populated pins/running windows remain usable. Do not change startup registration.
3. Enable a standard Windows contrast theme through Settings while the same process runs. Verify opaque idle/expanded surfaces, readable text/icons, visible active/disabled states, system focus outlines, Tab/Shift+Tab/arrows/Enter/Space/Escape and pointer targets. Include open Settings/context menus and a change during keyboard expansion. Capture screenshots, process identity and app/event logs.
4. Select a second available contrast palette while contrast remains enabled; verify system colors refresh. Disable contrast and verify exact normal appearance returns without restart. Repeat off/on/off transitions, including rapid changes followed by settling. Check for unhandled exceptions, stale callbacks, lost focus and resource growth; do not claim a resource-leak pass without measurement.
5. Exit preview while contrast is enabled. Start a fresh preview while enabled, confirm no acrylic initialization and readable startup, then disable contrast and verify normal recovery. Close promptly after initiating a contrast change to exercise shutdown with pending notifications.
6. Test unsupported/failing backdrop using a controlled test build or graphics environment; use existing automated failure fixtures as supporting evidence until such a desktop setup is authorized. Do not modify registry settings or force driver failures on the user's desktop.
7. In cleanup, restore the exact original contrast scheme/theme and any accidentally changed setting, close only test-owned preview processes, then independently re-read Windows settings, Explorer/taskbar state and protected/source hashes. Record original/test/final values and restoration for every setting changed. If a crash occurs, stop transitions, prioritize restoration and collect the actual event/dump with separately authorized tooling; do not infer the cause from its module name.

Desktop startup/transitions, real contrast/focus readability, normal appearance parity and the historical crash concern remain pending this procedure. Implementation and automated verification are delivered; desktop acceptance is not represented as passed.
