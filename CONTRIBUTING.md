# Contributing

Thanks for your interest in IslandTaskbar.

## Development setup

1. Windows 11 x64 with the .NET SDK version listed in `global.json` and the
   Windows SDK / WinUI build tools.
2. Restore and build:
   ```powershell
   dotnet restore IslandTaskbar.sln -p:Platform=x64
   dotnet build IslandTaskbar.sln -c Debug -p:Platform=x64
   ```
3. Run the test executables under `tests/` before opening a pull request.

## Architecture rules

- Keep the layer direction: presentation → view models → services → adapters →
  Windows implementations.
- Do not call Win32 APIs from the presentation layer; add or extend an adapter
  interface instead.
- Use CsWin32-generated declarations rather than handwritten P/Invoke.
- Keep UI-bound state on the UI dispatcher thread and slow work off it.
- Preserve the native taskbar recovery path in every change.

## Pull requests

- Keep changes focused on one problem.
- Describe the behavior change and how you verified it.
- Include build/test results (Debug and Release, x64).
- Update public documentation when behavior changes.

## Coding style

Match the existing code and the repository `.editorconfig`. Prefer the existing
naming, async patterns, and error-handling conventions over introducing new
frameworks or helpers.

## Reporting security issues

Do not open a public issue. Follow [SECURITY.md](SECURITY.md).
