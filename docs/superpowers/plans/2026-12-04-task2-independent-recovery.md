# Task 2 independent emergency recovery plan

**Goal:** Restore the exact saved taskbar visibility after both main and watcher processes are unavailable, using surrogate-only verification.
**Authority:** The user's complete Task2 reliability assignment explicitly authorizes securely persisted recovery data. This adds a recovery journal contract, not settings or first-run fields.
**Architecture:** The watcher validates the complete snapshot and persists an atomic, current-user-DPAPI-protected JSON envelope before READY. The standalone `--restore-saved` mode refuses live ownership and preflights every original identity/transaction marker before any visibility write. A verified-restored phase makes cleanup retryable; stale records are retained and never authorize replacement-window changes.
**Constraints:** Existing CsWin32; no new packages, actual taskbar manipulation, Explorer operations, registry/display changes, administrator requirement, staging, commits, or Island-HC-Test changes. Preserve all four protected files. Do not modify App.xaml.cs or TaskbarLifecycleService.cs.

- [x] Prove the existing mechanism lacks independently available captured-state data with a behavioral failing surrogate test.
- [x] Add the secure journal and strict standalone recovery, including durable-before-ready and verify-before-delete ordering.
- [x] Cover both processes unavailable, exact visible/hidden restoration, stale/marker-invalid rejection, tampering, failed commit retention, successful cleanup and safe repeat.
- [x] Build Release x64 and execute the complete lifecycle suite. Retain unique logs and process evidence.
- [x] Update recovery/storage documentation, review the complete changes and verify protected hashes and cleanup.

Security decisions: per-user LocalApplicationData recovery directory; protected owner/System ACL; current-user DPAPI with application-specific entropy; versioned encrypted JSON; bounded reads; atomic flush/replace; reparse-point refusal. One journal per transaction prevents overwriting unresolved data. Fully retired stale-window records remain encrypted for diagnosis; they cannot authorize any new window writes.

Verification complete: Release x64 0 warnings/errors, complete lifecycle suite 159 PASS assertions, exit 0, standard non-administrator token. Actual taskbar visibility/AppBar flags were unchanged. Three encrypted surrogate failure records are retained; no native journal was created. Source/cleanup/protected-hash checks are complete; existing-session read-only review completed with no blocking findings.

Final independent read-only review: ACK — no blocking findings. Evidence: `.diagnostics/Task2-EmergencyRecovery-20261204/Review.md`. All five implementation/verification steps are complete.
