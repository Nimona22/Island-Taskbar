# US-013 Essential Settings Delivery

**Status:** Implemented; desktop interaction remains for manual acceptance.  
**Verified revision:** `fb8c55fb536f18290c12a66768a1120763cdf299`  
**Environment:** Windows build 26300, x64, .NET SDK 10.0.404.

## User-facing behavior

The Taskbar Mode Pinned heading now includes a keyboard-focusable **Settings** button. It opens a native WinUI dialog with one implemented preference: **Start IslandTaskbar in taskbar replacement mode when I sign in**. The description identifies the current Windows account and explains that the existing recovery helper protects replacement mode. Unsupported appearance, close, and taskbar-visibility options are not presented.

The dialog's **Exit IslandTaskbar** button requests the existing window-close path. The window drains its existing services; `App` then calls `TaskbarLifecycleService.RestoreAsync`, completes or closes the recovery-helper lease, and exits. A failed or unverifiable restoration is reported through the existing error dialog and recovery helper protection remains available; the application does not present the failure as a successful restore.

## Startup and persistence

The current app is an unpackaged WinUI desktop executable (`WindowsPackageType=None`). Startup uses the current user's `HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run` entry named `IslandTaskbar`. The value contains a quoted executable path followed by `--native-taskbar`, so sign-in launches the existing replacement mode. The adapter refuses to overwrite or remove a value that does not match IslandTaskbar's own command.

The matching local preference is stored at `%LOCALAPPDATA%\\IslandTaskbar\\settings.json` with this schema:

```json
{"schemaVersion":1,"startup":{"launchOnLogin":true}}
```

Writes use a same-directory temporary file, a per-file writer lease, revision comparison, and atomic replacement. Missing settings default to startup disabled without creating a file. Invalid, unsupported, or unknown settings remain untouched and disable the control with an explanation. Enabling or disabling first updates Windows registration and then persists the preference. A persistence failure attempts to restore the prior Windows registration; if that rollback also fails, the UI reports the uncertain state and disables further changes until the user reviews Windows startup settings.

## Verification

- `dotnet run --project tests/IslandTaskbar.ShellTests/IslandTaskbar.ShellTests.csproj -c Release --no-launch-profile` — passed, **77 checks** total, including 13 settings checks for command construction, persistence/reload, stale-revision protection, unsupported-file preservation, enable/disable behavior, registration and save failures, rollback failure, and the Exit request.
- `dotnet run --project tests/IslandTaskbar.TaskbarLifecycleTests/IslandTaskbar.TaskbarLifecycleTests.csproj -c Release --no-launch-profile -- --components-only` — passed, including the in-memory restoration-failure/retry path and replacement/shutdown checks.
- `dotnet build IslandTaskbar.sln -c Release -p:Platform=x64 --no-restore` — passed with 0 warnings and 0 errors.
- Startup tests use a fake registration adapter and temporary directories. No Windows startup registration or native taskbar state was changed during development verification.

## Remaining manual checks

On a normal user desktop, check keyboard access to Settings, screen-reader naming/status announcements, toggle persistence across a real app restart, the Settings Exit action, and the visible restore-failure dialog using a controlled failure fixture. Do not enable or disable startup as part of automated testing. The dialog and live screen-reader behavior have not been manually exercised for this delivery.
