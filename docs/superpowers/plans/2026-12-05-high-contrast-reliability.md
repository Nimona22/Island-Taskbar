# High Contrast reliability implementation plan

Assigned scope: implement safe High Contrast startup, live transitions, fallback and cleanup without changing Windows settings, normal product appearance, protected files or existing work. Historical exception 0xc000027b has no diagnosed root cause; these changes close observed implementation gaps, not a proven crash cause.

1. Add package-free regression tests for a platform-independent appearance coordinator: initial enabled/disabled state, transitions, duplicates, failures and pending shutdown. Observe a failing test before implementing it.
2. Add a narrow WinRT High Contrast source and UI-dispatched coordinator. Subscribe before the initial state read; coalesce notifications, read current state when dispatched, suppress stale queued work after shutdown. Log failures and retain an opaque fallback.
3. Keep normal resources intact by capturing existing brush colors/gradient stops and restoring them exactly. In High Contrast detach acrylic first and use Windows Window/WindowText/GrayText/Highlight system colors for the existing named tokens and opaque surface. Keep system keyboard focus visuals and control identities.
4. Guard asynchronous SystemBackdrop target connection and native composition cleanup against managed initialization/transition failures. Release partial controllers and report a connection failure to the appearance coordinator.
5. Run Release x64, shell/display/clock/settings and safe lifecycle regressions. Record evidence and manual preview acceptance for startup, repeated live changes and keyboard usability. No GUI attempts, OS setting mutations, application launches that hide the taskbar, staging or commits.

Implementation choice: retain the current single-window resource instances and recolor them on the UI thread. This updates StaticResource consumers, programmatic waveform/ring brushes and existing running-window indicator bindings together; a second theme palette would leave some cached programmatic brushes stale.
