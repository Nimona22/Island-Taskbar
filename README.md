# IslandTaskbar

[![Windows CI](https://github.com/Nimona22/Island-Taskbar/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/Nimona22/Island-Taskbar/actions/workflows/ci.yml)
[![OpenSSF Scorecard](https://api.securityscorecards.dev/projects/github.com/Nimona22/Island-Taskbar/badge)](https://securityscorecards.dev/viewer/?uri=github.com/Nimona22/Island-Taskbar)

A native Windows 11 taskbar replacement in development. IslandTaskbar renders a
compact notch at the top center of the screen that expands into a warm-glass
island with pinned applications, open windows, media controls, and a clock.

The application is built with C#, .NET 10, WinUI 3, and Windows App SDK. All
Windows integration is isolated behind adapter interfaces. Operation is
local-first: no cloud account, backend, database, or telemetry.

## Status

See the [changelog](CHANGELOG.md) for unreleased changes.

IslandTaskbar is under active development and is not yet a complete Windows
taskbar replacement.

Implemented:

- A top-attached notch with expandable, click-through-aware warm-glass surfaces.
- Music Mode with Windows media-session playback controls.
- Taskbar Mode with running-window discovery, application icons, and switching.
- Start and Search entry points that dispatch the standard Windows shortcuts
  through a native adapter.
- An accessible clock/date with regional formatting and resume notifications.

Native taskbar takeover exists behind an explicit `--native-taskbar` opt-in and
a supervised recovery helper. It is intended only for attended testing on a real
desktop; do not run it unattended. Ordinary launch keeps the native taskbar and
shows the island as an overlay.

Remaining work includes broader desktop acceptance, accessibility polish, and
performance validation. Build success alone does not prove Windows integration
behavior.

## Requirements

- Windows 11 on x64.
- .NET SDK `10.0.404` (pinned in `global.json` with `latestPatch` roll-forward).
- Windows SDK `10.0.26100.0` or later and WinUI 3 build tools, such as Visual
  Studio with the Windows application development workload.
- NuGet access for the initial package restore.

The native projects pin Windows App SDK `2.7.0` and CsWin32 `0.3.371`. Node.js,
environment files, and API keys are not required.

## Build

Run these commands in PowerShell from the repository root:

```powershell
dotnet --version
dotnet restore IslandTaskbar.sln -p:Platform=x64
dotnet build IslandTaskbar.sln -c Debug -p:Platform=x64
dotnet build IslandTaskbar.sln -c Release -p:Platform=x64
```

## Run

After a successful Debug build:

```powershell
.\src\IslandTaskbar\bin\x64\Debug\net10.0-windows10.0.26100.0\IslandTaskbar.exe
```

Use the `Release` path for a release build. Run from a normal interactive
desktop; isolated automation desktops cannot fully verify foreground window
switching or media-session behavior.

## Tests

Windows CI builds Debug and Release x64 on pushes and pull requests to `main`.
Run the same automated checks locally:

```powershell
dotnet run --project tests/IslandTaskbar.ShellTests -c Release
dotnet run --project tests/IslandTaskbar.TaskbarLifecycleTests -c Release -- --display-only
dotnet build tests/IslandTaskbar.PerformanceTests -c Release
```

The display checks use a hidden test window. CI never launches the taskbar or
registers packages. The performance verifier requires a recorded run directory
as its first argument, so CI builds it without running it.

## Repository layout

- `IslandTaskbar.sln` — solution file.
- `global.json` — pinned .NET SDK version.
- `src/IslandTaskbar/` — WinUI 3 application: presentation, view models,
  services, adapters, models, recovery support, and assets.
- `src/IslandTaskbar.RecoveryHelper/` — out-of-process native taskbar recovery
  helper.
- `tests/` — shell, taskbar-lifecycle, and performance test executables.

Architecture in one line: presentation → view models → services →
adapter interfaces → Windows implementations. Win32 calls stay inside adapters.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Please report security issues privately
as described in [SECURITY.md](SECURITY.md).

## License

MIT — see [LICENSE](LICENSE).
