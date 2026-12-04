# US-012 clock and date delivery

Scope: the user's 2026-12-04 R1 request, in the main repository. Calendar access remains deferred by SCOPE.md; the clock is a read-only display with keyboard focus and text automation semantics.

## Behavior and design

Taskbar Mode ends with the current Windows short time and date, using existing typography, spacing and brush tokens, tabular time digits, and wrapping for text scaling. The accessible name contains the complete formatted date and time. Tab and Shift+Tab reach the display without implying an unimplemented calendar action.

WindowsSystemClock creates fresh Windows.Globalization formatters and resolves the system time zone on each read. ClockService resamples actual wall time and schedules one one-shot refresh at the next minute boundary while Taskbar Mode is visible. It cancels the timer when hidden and refreshes on reopening. Win32ClockChangeSource observes only the owned HWND, through CsWin32-generated subclass declarations, for clock changes, regional-setting changes and resume. Those signals refresh and re-align the service without changing Windows settings.

ClockViewModel marshals updates through the dispatcher and rejects queued work after disposal. The window invalidates its measured content when displayed time/date changes. Closing releases the timer, subscriptions and native callback; HWND destruction is also handled. Existing Start/Search and native-recovery behavior is preserved.

For Contract99 verification only, `IslandTaskbar_SurfaceProbe=1` exposes existing measured outer-layout data as ItemStatus on the existing toggle automation peer. Ordinary launches publish no telemetry. It does not change window geometry or input routing.

## Files

- New clock model, source interface, Windows formatter, service and view model under their existing Models/Adapters/Services/ViewModels directories.
- New `Adapters/Interfaces/IClockChangeSource.cs`, `Adapters/Implementations/Win32ClockChangeSource.cs`, and `Presentation/Controls/ClockControl.cs`.
- Integration in `App.xaml.cs`, `Presentation/Windows/IslandWindow.xaml` and `.xaml.cs`; generated binding requests in `NativeMethods.txt`.
- Package-free clock regression coverage in `tests/IslandTaskbar.ShellTests/ClockChecks.cs`, with existing project/entry-point integration.
- Native notification tests and independent region-observation tooling in `Phase52.AdapterTests/`.

## Evidence and status

Evidence root: `.diagnostics/R1-Clock-TextScale-20261204/`. Baseline commit: `2bb9c522859329909c51cb1a47507594a334d1b4`.

- ClockCore contains behavioral red/green logs for minute scheduling, midnight, jumps, formatter/preference changes, hidden/reopen behavior, failure retry, disposal and stale callbacks. Separate Windows checks read unchanged system preferences.
- ClockNative contains a failing notification test followed by six passing HWND-only notification/lifetime checks. No system time, time zone or regional preferences were changed.
- Builds contains Debug and Release x64 integration logs, each with zero warnings and zero errors.
- ClockUI-R2 records a real same-open minute update (6:22 to6:23AM in48.85seconds), actual Shift+Tab/Tab focus, correct reopen value, clean exit, and exact matching OS/pins/native taskbar observations. ClockUI-R4 records measured time/date line containment and no trimming at the initial scale. Final regression matrix, independent review and protected-file reconciliation are pending at this checkpoint.

Initial clock UI attempt is retained as a failed harness run: UIA programmatic focus did not establish the application's existing keyboard-presence dismissal policy, so the surface collapsed before the minute observation. The observer now exercises actual keyboard traversal and rejects a missing clock instead of treating a null name as a clock update. No production dismissal behavior was changed for this test issue.

The immutable-file SHA256 manifest and original untracked user-report hash are retained in `Initial/`. The task does not authorize native-taskbar hiding, High Contrast changes, settings changes unrelated to Task 2, staging or commits.
