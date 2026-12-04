# US-014 Display and DPI adaptation

Implemented in the existing controller and adapters. Release x64 compilation and automated/surrogate checks passed on December 4, 2026. Live desktop display-matrix acceptance is **Not run**: this assignment forbids changing the user's resolution, scaling or display configuration.

## Baseline and preservation

Requested revision: `fb8c55fb536f18290c12a66768a1120763cdf299`. Actual starting and ending HEAD: `6578a0be784f8c72c94bab2c01e22ea3eeebc32f`; the initial `git status --porcelain=v1 -uall` returned no entries. Work was applied to that newer checkout without staging, committing, resetting, stashing or cleaning. No files in `Island-HC-Test` were accessed or changed. No protected root document or web scaffold was edited. Existing Start/Search, clock, settings, lifecycle/recovery implementation and text-scaling diagnostics remain in place. Historical text-scaling/high-contrast failures in `Phase52.M4.AccessibilityDisplayFollowup.md` remain historical failures, not new passes.

## Behavior and ownership

- One `Win32DisplayChangeSource` subclasses the application's own HWND using existing CsWin32 APIs. It observes `WM_DISPLAYCHANGE`, `WM_DPICHANGED` and `WM_SETTINGCHANGE`, forwards messages to WinUI, and detaches on disposal or `WM_NCDESTROY`. No display polling or second display manager was added. The separate existing clock observer remains responsible for clock changes.
- `DisplayRefreshCoordinator` collapses notification bursts into one low-priority dispatcher callback. That callback reads current primary bounds and HWND DPI, rather than using an obsolete notification payload. App-level state comparison skips unchanged display layout work. Pending work is suppressed after shutdown.
- `IslandWindowController` tracks the full native host rectangle, including origin and width. Resolution/origin changes recenter even when scale and height are unchanged. DPI comes from `GetDpiForWindow`; existing DIP geometry is converted once at the native boundary. Native moves are skipped when the rectangle is unchanged.
- The UI receives the current display-height budget, invalidates measured taskbar content and reports actual host width along with its existing rasterization scale. Measurements from an obsolete width or DPI cannot update the region or shrink/grow the current host. Existing text measurement, row minima, viewport budgeting and outer scrolling remain authoritative; automatic WinUI text scaling is retained.
- Native input regions still follow the actual measured surface and sampled polygon. Existing frame-inset correction preserves client top attachment. No work-area reservation, activation policy or native taskbar ownership behavior was changed.
- A failed dispatched display adaptation is logged and requests the existing normal close/recovery path rather than continuing with uncertain placement.

## Changed files

| Files | Purpose |
|---|---|
| `src/IslandTaskbar/Adapters/Interfaces/IDisplayChangeSource.cs`, `Adapters/Implementations/Win32DisplayChangeSource.cs` | Owned-HWND display notifications and cleanup |
| `src/IslandTaskbar/Services/DisplayRefreshCoordinator.cs` | Coalescing, current-state dispatch and lifetime guard |
| `src/IslandTaskbar/Adapters/Interfaces/IIslandWindowAdapter.cs`, `Adapters/Implementations/WindowsAppSdkIslandWindowAdapter.cs` | Current HWND rasterization scale |
| `src/IslandTaskbar/Controllers/IIslandWindowController.cs`, `Controllers/IslandWindowController.cs` | Live host geometry and stale-measurement rejection |
| `src/IslandTaskbar/Models/IslandSurfaceLayoutEventArgs.cs` | Measured host width |
| `src/IslandTaskbar/App.xaml.cs`, `Presentation/Windows/IslandWindow.xaml.cs`, `NativeMethods.txt` | Native source lifetime, dispatcher/UI integration, notification constants |
| `tests/IslandTaskbar.ShellTests/DisplayChecks.cs`, project file, `Program.cs` | Controller/queue/row/token regression checks |
| `tests/IslandTaskbar.TaskbarLifecycleTests/DisplayNotificationChecks.cs`, `NativeMethods.txt`, `NativeMethods.json`, project file, `Program.cs` | Native surrogate notification checks using the existing CsWin32 dependency |
| `docs/superpowers/plans/2026-12-04-us014-display.md`, this report | Implementation plan, results and acceptance procedure |

## Executed verification

Environment: Windows `10.0.26300.0`, x64, .NET SDK `10.0.404`; base commit above plus uncommitted US-014 changes. Final Release DLL SHA-256: `EEEB63BA59B5BF25E56B63A2B189C2308F093BE58932D6FB829DC1FFD1130B67`.

All checks below are **Auto-eligible / Safe (S)**. Private surrogate windows may be hidden/restored by the existing recovery suite; Explorer's taskbar and actual display settings are not changed.

| Command | Observed result | Evidence |
|---|---|---|
| `dotnet build IslandTaskbar.sln -c Release -p:Platform=x64 --no-restore` | Passed, 0 warnings, 0 errors | `.diagnostics/US014/build.txt` |
| `dotnet run --project tests/IslandTaskbar.ShellTests -c Release --no-launch-profile` | Passed, 123 checks: 46 display, 21 shell, 43 clock, 13 settings | `.diagnostics/US014/shell.txt` |
| `dotnet run --project tests/IslandTaskbar.TaskbarLifecycleTests -c Release --no-build --no-launch-profile -- --display-only` | Passed, 5 checks; 100 deliveries each of display/DPI/settings notifications coalesce, disposal detaches, HWND destruction releases | `.diagnostics/US014/native-final.txt` |
| `dotnet run --project tests/IslandTaskbar.TaskbarLifecycleTests -c Release --no-launch-profile -- --components-only` | Passed, 61 PASS assertions | `.diagnostics/US014/lifecycle.txt` |
| `dotnet run --project tests/IslandTaskbar.TaskbarLifecycleTests -c Release --no-build --no-launch-profile -- .diagnostics/US014/Recovery` | Passed, 158 PASS assertions plus forced-termination conclusion; native visibility/AppBar state unchanged | `.diagnostics/US014/recovery.txt`, `.diagnostics/US014/Recovery/` |
| `git diff --check` | Passed; Git emitted line-ending conversion notices only | Executed console output |

The new resolution regression was executed before the fix and failed specifically at “resolution change recenters unchanged-size host.” It passes after the change. Geometry tests exercise 1920×1080 and 2560×1440 at 100/125/150/175/200%, changed primary origins, odd widths, constrained bounds, unchanged refreshes, stale width/DPI, expanded height, latest queued state and shutdown. Row tests use measured text-height surrogates. Icon/hit-target tests read actual XAML tokens and calculate physical extents. These calculation checks do not establish visual text rendering, raster icon quality or actual pointer/keyboard accessibility.

## Supervised manual acceptance (not executed)

Classification: **Manual**. Preview/geometry observation is Safe (S); replacement-mode steps are Hiding (H) and need explicit authorization for that attended run. Use a disposable Windows desktop or an agreed maintenance window. Follow `docs/task1-native-acceptance.md` and the existing independent recovery procedure before starting replacement mode. Never terminate Explorer. Do not reuse prior diagnostic screenshots as fresh acceptance evidence.

1. Record OS build, primary full-screen bounds, work area, scaling, Windows text size, application hash and initial taskbar state. Arrange an independent recovery terminal. Have the supervisor launch the agreed mode; verify normal Exit restores ownership before running display transitions in replacement mode.
2. On hardware offering the modes, test 1920×1080 and 2560×1440 at each of 100%, 125%, 150%, 175% and 200%. The supervisor changes settings through Windows Settings and confirms each change. Mark unavailable combinations Not run; do not use custom registry DPI or forced modes.
3. In every combination, test idle and expanded Taskbar Mode, populated pins/running windows, Start/Search, clock/date and Settings. Record physical window/client/surface bounds after settling. Surface top must equal primary top; center error must be at most one physical pixel. Confirm no reserved work area or large invisible input area.
4. Verify readable text, icons and complete clock/date; intentional title ellipsis is permitted, hard clipping is not. Verify minimum interaction targets, Tab/Shift+Tab, arrows, Enter/Space, Escape, pointer edges, scrolling and focus retention. Repeat with increased Windows text size and capture existing opt-in text-scale diagnostics.
5. While expanded, switch resolution, change DPI between adjacent and extreme supported values, then return to baseline without restarting IslandTaskbar. Repeat quick changes and allow the dispatcher to settle. Confirm final geometry reflects the final configuration, without drift, stale input regions, repeated resizing or lost controls. Test startup once at each supported scale as a separate check.
6. Where a controlled rig permits, change which display is primary and verify the single island moves to its top center. This verifies primary reassignment only; secondary islands are out of scope. Test resume/reconnect separately with supervision.
7. Exit through Settings and verify native taskbar restoration; exercise forced termination only using the established attended recovery procedure. Restore original display/text settings, verify the native work area/taskbar and save screenshots, geometry/diagnostic output, and per-cell results.

## Limits

Primary display only; Release 2 multi-monitor rendering remains excluded. Displays narrower in DIPs than the existing 420-DIP taskbar surface are outside the verified sizing matrix: the native host clamps to bounds, but horizontal content usability is not established. No live display changes, real UI font/icon inspection, Narrator/high-contrast retest, or actual native-taskbar hiding was performed. Final desktop acceptance remains pending the supervised procedure above.
