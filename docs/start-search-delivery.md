# US-010 / US-011 delivery

Date: 2026-12-03. Authority: feature-delivery request; implement native Start and Search, no custom launcher. This supersedes the unapproved Phase53 feasibility recommendation for this assignment only.

## Design and implementation plan

Use documented shell keyboard behavior: Ctrl+Esc for Start, Win+S for Search, sent as a single SendInput batch through CsWin32. No private shell messages, process names, URIs or Explorer manipulation. Native placement remains Windows-owned. A narrow IShellExperienceLauncher adapter owns input validation and dispatch on a worker. A testable ShellExperienceViewModel owns serialization, repeat suppression, cancellation and user-facing status on the calling UI context.

Add labeled Start and Search buttons as the first row above Pinned in the existing measured 420-DIP Taskbar surface. Reuse tokens and button styles; preserve pin/window/media sections. Tab order begins at Start, then Search; native button Enter/Space behavior applies. On accepted dispatch collapse without reclaiming focus. On failure retain the surface and announce a polite actionable status. Do not force foreground or automatically retry a potentially accepted shortcut.

Alternatives: private Explorer activation is unsupported; a custom launcher violates this request; search-ms opens Explorer search rather than the requested Windows Search experience.

- [x] Add dependency-free executable tests first: exact target dispatch, overlap/repeat suppression, failure recovery, cancellation and disposal.
- [x] Implement adapter, view model and native input planning with safe key-state/foreground checks and partial-input cleanup.
- [x] Wire composition, accessible buttons, status and shell handoff into the existing lifecycle.
- [x] Run focused tests, all existing executable test suites and Release x64 build. Record actual results below.

Constraints: no package additions, no taskbar hiding or Explorer modification, no staging/commits, no edits to the four user-owned files. Desktop acceptance (especially hidden-taskbar behavior, Narrator, DPI and shell focus) requires a supervised Windows session and remains Not run until observed. Build/input acceptance alone cannot prove a shell surface appeared.

Review focus: held keyboard/mouse input; rapid Start/Search switching; denied/partial native input; close during dispatch; expanded-island focus reclamation. Automated tests cover orchestration and input payloads; desktop tests cover actual shell presentation and accessibility.

## Implementation notes and changed files

New production files: `Models/ShellExperience.cs`, `Adapters/Interfaces/IShellExperienceLauncher.cs`, `Adapters/Implementations/Win32ShellExperienceLauncher.cs`, `Adapters/Implementations/ShellShortcut.cs`, `ViewModels/ShellExperienceViewModel.cs` (all below `src/IslandTaskbar`). Native adapter has no persistent worker or COM resource to dispose; each operation is bounded and drained by the view model. No new package was added.

Modified production files: `App.xaml.cs` (composition), `NativeMethods.txt` (generated SendInput binding), `Presentation/Windows/IslandWindow.xaml` (labeled actions/status in a measured Auto row), `IslandWindow.xaml.cs` (actions, focus/dismissal and shutdown), `Styles/Tokens.xaml` (40-DIP minimum action height). Expanded width remains 420 DIP; existing list row budgeting includes the new row as chrome. New labels scale naturally, status wraps, and system focus visuals plus accessible names/IDs are explicit. Actual rendered fit is not verified in this session.

Documentation updates: this document, `ARCHITECTURE.md`, `FILE_STRUCTURE.md`, `README.md`. New test executable: `tests/IslandTaskbar.ShellTests`. The four protected user files were not written; their final hashes match the initial read. No work in Island-HC-Test, no staging, commits, stash or reset.

## Executed verification — 2026-12-03

Environment: Windows 11 Pro x64, OS 10.0.26300, .NET SDK 10.0.404. Base commit `80a743a3c587e55df1346ea834758725fac588d9` plus the unstaged feature changes. Exact build/source hashes are recorded locally in `.diagnostics/StartSearch.Evidence.json`. Console logs are under `.diagnostics/StartSearch.*.log`; these local artifacts are ignored by Git.

All rows below are **Auto-eligible, Safe (S)** executable checks run with `dotnet run --project <path> -c Release`. They do not hide or alter the native taskbar. Tests have no third-party test framework; these are the repository's existing executable-check approach, not a new OD-003 framework decision.

| Path | Actual result | Evidence log under `.diagnostics/` |
|---|---|---|
| `tests/IslandTaskbar.ShellTests` | Passed: 21 checks | `StartSearch.Shell.Final.log` |
| `Phase41.Tests` | Passed: 16 checks | `StartSearch.Phase41.Tests.log` |
| `Phase41.DismissalTests` | Passed: 22 checks | `StartSearch.Phase41.DismissalTests.log` |
| `Phase51.Tests` | Passed: 48 total checks | `StartSearch.Phase51.Tests.log` |
| `Phase52.ContractTests` | Passed: 12 checks | `StartSearch.Phase52.ContractTests.log` |
| `Phase52.PersistenceTests` | Passed: 24 scenarios / 128 checks | `StartSearch.Phase52.PersistenceTests.log` |
| `Phase52.IntegrationTests` | Passed: 21 checks | `StartSearch.Phase52.IntegrationTests.log` |
| `Phase52.AdapterTests` (without `--native`) | Passed: 52 safe checks; launch/dialog actions false | `StartSearch.Phase52.AdapterTests.log` |

New shell tests exercise busy and repeat suppression, exact Start/Search dispatch targets, denial and uncertain outcomes without retry, failure recovery, stale-status clearing, shutdown/dismissal cancellation, disposed-state rejection, balanced shortcut payloads and all partial prefixes (0–3 inserted events). Initial tests failed because new feature types were absent; the added cancellation test failed because CancelPending was absent. These are compile-red feature tests, not observed behavioral-red failures; retained red logs distinguish them honestly. Final green runs execute production orchestration/payload logic against fake adapter/clock/input boundaries. They do not execute SendInput or establish shell visibility.

Release x64 compilation succeeded with zero warnings and zero errors. Command: `dotnet build IslandTaskbar.sln -c Release -p:Platform=x64 --no-restore`. Evidence: `StartSearch.Build.log`. A read-only code review found no blocking issue; it explicitly withheld desktop acceptance. `git diff --check` passed.

## Desktop verification and remaining acceptance gate

**Not run:** actual Start/Search opening, keyboard/focus/dismissal on the desktop, Narrator, visual/text-scaling matrix, hidden-taskbar behavior and taskbar recovery. GUI preflight attempted `orca computer launch-app` against the built executable, but returned `runtime_unavailable`: metadata at `%APPDATA%/orca/orca-runtime.json` could not be read because Orca was not running. It did not launch the application. The alternative Computer Use `node_repl` tool was not exposed. No foreground injection workaround, taskbar hiding, theme/display changes or Explorer manipulation was performed.

The current prototype does not implement native taskbar hiding; this feature does not add it. Hidden-taskbar acceptance needs an already authorized, supervised hidden-taskbar session with the repository's D-010/D-012 recovery prerequisites satisfied. Do not infer hidden-taskbar operation from the native adapter having no taskbar dependency. Final US-010/US-011 desktop acceptance remains open; implementation and compile/component verification are delivered.

### Manual procedure (all default to Not run)

Record date, OS/build, executable SHA256, source manifest, display scale/text size, actual observation and screenshots for each row. Use a normal interactive Windows desktop and the Release x64 executable. Do not stage or commit evidence containing personal shell content.

| Check | Class | Steps and expected observation | Status |
|---|---|---|---|
| Start opens the native experience | Manual / S | Open Taskbar Mode; activate Start once. Observe the real Windows Start menu, island collapsed, and shell keyboard focus. Press Escape; confirm normal Windows dismissal without forced island expansion/focus. | Not run |
| Search opens the native experience | Manual / S | Reopen island; select Search once. Observe the real Windows Search surface with keyboard input ready. Type a harmless local app name, then Escape to dismiss; no query is logged by IslandTaskbar. | Not run |
| Keyboard entry and dismissal | Manual / S | Open island with keyboard; verify focus begins at Start, Tab reaches Search then existing controls; Enter and Space activate each. Escape while pending cancels dispatch; Escape while idle preserves existing behavior. | Not run |
| Repeat and held input | Manual / S | Double-click each action; hold Enter/Space; try with Ctrl/Shift held. Verify at most one accepted activation, no shortcut into another foreground app, no stuck modifiers; held input times out with a release-and-retry message. | Not run |
| Failure and focus drift | Manual / S | While a key-release wait is pending, move to another window or dismiss island. Verify no delayed shell activation into that app. Use fake adapter tests for denied/partial outcomes; do not change security policy to induce failure. | Not run |
| Accessibility and fit | Manual / S | Narrator identifies Open Windows Start / Open Windows Search and announces failure status. At 100/125/150/200% display and text scaling verify visible focus, readable labels, no overlap/clipping and 420-DIP width. Honor the separate High Contrast investigation; do not toggle themes here. | Not run |
| Existing behavior and shutdown | Manual / S | Exercise pin launch, window activation, Add application cancellation, context-menu dismissal and Music Mode; close during a pending command. Verify normal shutdown and no delayed shortcut. Do not modify existing user pins for this check. | Not run |
| Hidden native taskbar and recovery | Manual / H | Only after D-010/D-012 prerequisites: repeat Start/Search and keyboard tests in an authorized hidden-taskbar session, then execute the approved restoration procedure and confirm native taskbar recovery. No hiding mechanism is supplied or run by these tests. | Not run / blocked by recovery prerequisite |

Windows may reject input under UIPI, secure desktop, session policy or shell restrictions; full input insertion also cannot prove that the requested shell appeared. The UI provides fallback shortcut guidance for detectable failures and never automatically retries uncertain input. Shell placement and contents remain Windows-owned.
