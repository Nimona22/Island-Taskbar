# R1 native taskbar lifecycle implementation plan

Date: 2026-12-03. Authority: the user's Task 1 delivery request. This plan does not approve native-taskbar hiding on the desktop.

**Goal:** deliver transactional, reversible taskbar visibility with independently demonstrated crash recovery (US-002 / US-003).

**Architecture:** a lifecycle service uses narrow visibility and recovery adapters. A minimal console helper holds an opened handle to the verified main process and a complete in-memory snapshot before acknowledging readiness. A current-user-only named pipe coordinates readiness and normal restoration. No preference is changed; auto-hide state is read and retained as evidence. CsWin32 is the sole native binding generator; reuse its already approved version.

**Execution:** the coordinator implements Task 1 in the existing checkout as explicitly requested; the neighboring session implements Task 2. No extra agents, worktrees, commits or staging. The four protected files are immutable. The user-supplied requirements are the governing design and execution authorization.

**Spec:** ARCHITECTURE.md section 5 and the user's Task 1 request.

## Ownership and integration

- Coordinator: taskbar models/interfaces/adapters/service, recovery helper, lifecycle test executable, App.xaml.cs, NativeMethods.txt, solution/project wiring and Task 1 documentation.
- Partner: only the two named M4 script fixes, Task 2 report/evidence. Any production bug fix first requires an exact-file handoff.
- Serialize main-project builds, interactive tests and app launches. Independent new harness output directories may be built without writing the main app's output.
- `TESTING.md` is protected: new testing material goes in this plan and the Task 1 delivery document, linked from architecture.

## Plan

- [x] Audit existing docs/tests and package references; record protected-file hashes and the actual clean baseline. Initial inventory: `docs/start-search-delivery.md` plus ShellTests csproj/Program.cs. No test-framework package; main references only the existing WindowsAppSDK 2.7.0 and CsWin32 0.3.371. Partner also performs the Task 2 audit.
- [x] Run a real process-termination probe proving whether a finally block survives forced termination. Result: forced termination bypassed finally; helper required. Evidence `.diagnostics/R1-TaskbarLifecycle/Spike002.txt`.
- [x] Add behavioral-red lifecycle tests for helper refusal, partial acquisition rollback, restoration failure, idempotence and loss of recovery protection. Implement the lifecycle service. 28 component checks pass; red and green logs retained.
- [x] Add identity-checked visibility snapshots and reversible CsWin32 window operations. Exercise real surrogate windows, never native taskbar windows.
- [x] Implement and test helper ready-before-hide, pinned main-process identity, normal completion, crash during acquisition/restoration, helper failure, stale handles and retry. 26 HWND/process checks passed, including three actual forced-termination points and competing-helper refusal.
- [x] Integrate an explicit `--native-taskbar` startup mode. Ordinary prototype startup remains safe for Task 2. Refuse takeover when capture/helper/readiness/verification fails; never report ownership after failed restoration.
- [x] Build Debug/Release x64 (both zero warnings/errors), run all 70 lifecycle/IPC/native-process checks, and verify protected-file hashes. Task 2 independently ran the eight existing suites; its desktop checks/report remain separately coordinated. Final local evidence: `.diagnostics/R1-TaskbarLifecycle/Evidence.Final.json`.
- [x] Publish separate Task 1 evidence/report, manual recovery and supervised native-shell acceptance procedure. Distinguish surrogate proof from unexecuted real-shell validation. Delivery: `docs/task1-native-taskbar-delivery.md`. Cross-review request remains available for the partner after Task 2 desktop completion.

## Review focus

- Main dies between readiness and the first/last hide: helper already has every original state.
- Main dies partway through restore: helper reapplies the full original snapshot idempotently.
- Helper fails or exits: acquisition fails closed; an owned session restores and reports ownership loss.
- Main and helper both retain the named ownership object, so one process's death cannot permit a competing acquisition while the other is still restoring.
- A handle is destroyed/reused: validate process start time, class/thread identity and an acquisition-specific window property before any write.
- A hidden original window remains hidden; auto-hide flags are never written or approximated by a test that changes the user's preferences.

## Acceptance limits

The user's actual Windows taskbar must not be hidden during implementation. Surrogate validation proves the Windows visibility primitive and helper transaction, not Explorer's long-term behavior. SPIKE-001/native-shell acceptance remains explicitly limited until a separately authorized supervised desktop test. The opt-in mode is a safety boundary for this deliverable, not a claim that default preview fulfills the one-visible-taskbar acceptance criterion.
