# Task 1 Completion Implementation Plan

**Goal:** Close the previously reported Explorer-replacement implementation gap and prepare real-shell acceptance without weakening recovery safeguards.
**Architecture:** Finish the existing ownership transaction before acquiring newly discovered taskbar windows. Every new snapshot must have an independently ready helper before hiding. Suspend the island while ownership is being replaced; cancel the transition on shutdown.
**Tech stack:** Existing .NET 10, WinUI 3, Windows App SDK 2.7.0 and CsWin32 0.3.371; no new packages.
**Spec:** User's request to complete Task 1, following the two gaps reported in this conversation; ARCHITECTURE section 5; TESTING section 6.

## Constraints and rulings

- Continue in the existing checkout; preserve existing uncommitted work, four protected files, and Task 2 ownership. No commits, staging, new agents or worktrees.
- The user authorized completion of the specifically identified Explorer-replacement gap. This does not authorize unrelated Release 2 features.
- D-012 still requires an attended, individually authorized native hiding run. Prepare the candidate, tests and recovery procedure before requesting that authorization.
- Record actual outcomes; do not label surrogate evidence native-shell acceptance.
- Use direct source inspection: this checkout has no graphify graph.

## Review focus

- Old helper exit must not invalidate a newer transaction.
- Restoration failure must retain protection and prevent reacquisition.
- New windows must never be hidden using stale original visibility or an unready helper.
- Missing Explorer windows are transient; cancellation and bounded discovery must stop safely.
- The island must not remain shown while ownership is suspended.

## Steps

- [x] Add behavioral restart tests and observe the existing implementation fail.
- [x] Implement identity-based replacement detection, serialized reacquisition and bounded discovery; preserve fail-closed behavior for unchanged-window reappearance.
- [x] Integrate suspension/resume and shutdown cancellation behind the window adapter, with periodic validation as a fallback to WinEvents.
- [x] Run lifecycle components, IPC, surrogate process coverage and existing console suites; build Debug/Release x64. Preserve logs in a fresh evidence directory.
- [x] Review the complete diff and protected hashes; update delivery/recovery documents with actual safe outcomes.
- [ ] Request authorization for a concrete attended native-shell run with the verified build and recovery plan. Native acceptance stays incomplete until executed.

## Progress

Implementation begins with restart behavioral coverage. Existing evidence is retained under its original paths; new evidence uses `.diagnostics/Task1-Completion-20261203/`.

Safe implementation and regression verification completed. Native acceptance remains pending. Ruling: preserve the original task restriction on extra agents/worktrees; perform a separate self-review rather than spawning another agent. No native hiding was executed.
