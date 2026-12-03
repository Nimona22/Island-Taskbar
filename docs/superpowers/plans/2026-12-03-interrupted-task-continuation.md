# Interrupted Task 1 and Task 2 Continuation Plan

**Goal:** Finish the original safe implementation/review and Phase 5.3 verification assignments using the two existing Codex sessions; report both separately.
**Architecture:** Preserve the existing native adapters and recovery helper. Coordinator owns Task 2 desktop input and integration; peer owns Task 1 review and confirmed core fixes. Build and desktop leases serialize shared resources.
**Tech stack:** C#, .NET 10, WinUI 3 / Windows App SDK 2.7.0, existing CsWin32, dependency-free console suites, existing PowerShell desktop harnesses.
**Spec:** Original user Task 1/Task 2 prompt in thread 01a23a2e-a2f9-74f1-b085-c350b0afba3d; docs/task1-native-taskbar-delivery.md; .diagnostics/coordination/Task2.Request.md (original assignment; old ownership superseded).

## Constraints

No actual native taskbar hiding, new packages, handwritten P/Invoke, unrelated topmost changes, commits or destructive Git operations. Preserve four protected files byte-for-byte and leave Island-HC-Test alone. Preserve previous evidence; all new runs use .diagnostics/Resume-20261203. Source changes for Task 2 require an observed defect. Existing two-script edits remain limited to receiver ordering and focus alignment.

## Review focus

- Recovery/helper failure while acquiring or restoring: never silently claim ownership without recovery.
- Stale window/process identities: never act on a recycled handle.
- Real pointer and keyboard targeting: distinguish harness races from product failures.
- Native Start/Search handoff: observe actual shell surface and stable focus, not only accepted SendInput.
- Cleanup and persistence: restore exact initial pins state and close only processes created by verification.

## Execution

- [ ] Audit current docs/tests/packages, protected hashes, source status, environment and initial processes; capture evidence before modifications.
- [ ] Peer reviews Task 1 complete source including untracked files; sends findings; fixes only reproducible defects with red/green evidence and coordinates shared-file edits.
- [ ] Coordinator builds current Debug/Release x64 and runs eight baseline console suites; retains fresh logs.
- [ ] Reproduce media and Start failures in fresh archives. Identify exact target/foreground/input state and compare failure evidence with production paths before changing code.
- [ ] Add meaningful regression coverage for any demonstrated Start/Search defect, implement the smallest adapter/UI fix, and obtain peer review after Task 1 review.
- [ ] Run fresh safe Task 1 surrogate verification under a granted slot, recording environment/hashes and confirming native visibility/preferences unchanged.
- [ ] Run Release media routing once successfully and three consecutive Remaining runs; stop each sequence on any failure and preserve FailureControls/PointOwner before diagnosis.
- [ ] Verify real pointer/keyboard Start and Search, island dismissal and stable focus. Record accessibility/DPI gaps accurately without changing global desktop settings without need.
- [ ] Check cleanup, protected hashes and final build/source provenance. Update Task 1 and Task 2 reports separately with executed outcomes and explicit remaining limits.

Current lease: coordinator owns builds and all desktop activity; peer starts with read-only review. New explicit queue messages supersede stale prior-session lease files. No new implementation design or feature scope is introduced by this continuation.
