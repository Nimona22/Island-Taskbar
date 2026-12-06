# R1 Release performance baseline — US-028

Measured December 5, 2026 by Codex; target interpretation updated December 6 under user direction through C1. **This is an executed preview baseline, not Release 1 acceptance or an unconditional performance pass.** Recorded idle CPU averages are below 1% of total logical-processor capacity. One-core CPU and interval peaks remain separate diagnostics. Total working set exceeds 150 MB after ordinary expansion/collapse; private working set and private bytes remaining below 150 MB do not satisfy that target. The actual OS servicing revision also differs from the specified acceptance environment.

The December 6 clarification selects total-capacity average CPU and total process working set in `TESTING.md` §7.1; it does not change any recorded sample, approve the measurement tools or extend preview results to takeover/helpers. Decimal MB is 1,000,000 bytes; MiB is 1,048,576 bytes. The memory comparison remains against 150,000,000 bytes. The [engineering report](R1-performance-engineering.md#december-6-target-assessment-and-us-028-coverage) consolidates pre/post measurements and final unmet/unmeasured criteria. Investigation statements below describe the original pre-fix delivery; the subsequent validated retention fix is documented separately there.

All measurements below are real samples. Evidence, executable scripts, environment/source manifests, build logs, action outcomes and cleanup records are under `.diagnostics/R1-Performance/`. No production source was changed to obtain these results.

## Build and environment

- Primary candidate: HEAD `6495357c1004284a9bb458d9770df8a72c19d68a`; ordinary unpackaged **Release x64** application. Successful command: `dotnet build src/IslandTaskbar/IslandTaskbar.csproj -c Release -p:Platform=x64 --no-restore`. Completed in 25.44 s, zero warnings/errors; see `session-20261205/build-release-verified.txt`.
- Executable: `src/IslandTaskbar/bin/x64/Release/net10.0-windows10.0.26100.0/IslandTaskbar.exe`. SHA-256 `B1164FD5057A9FE5331AF87C34BA79DCF8FB2A80AA2143B12B04B0BD8F3AB84D`; DLL SHA-256 `16364503447F2DA8191E5632751A3D2CA23671058A876C07ACA1D12D41DA79A5`. Per-run environment files retain individual hashes and Git state.
- Windows 11 Pro 26H2, **26300.10075** (WMI caption plus read-only CurrentBuild/UBR observation). `TESTING.md` §3 specifies **26300.9974**; no exact-build acceptance is claimed. SDK 10.0.404, runtime 10.0.15, Windows App SDK package 2.7.0; `dotnet-info.txt` records installed toolchain.
- Intel Core i5-8365U, 4 cores / 8 logical processors; 16,976,740,352 bytes RAM (15.81 GiB); Intel UHD Graphics 620, driver 31.0.101.2135. Physical display observation 1920×1080, 120 Hz, one display. The non-DPI-aware screen observer reports 1536×864 logical bounds; these are virtualized bounds, not a changed resolution or a verified scaling-setting value. No other resolution/scaling was selected.
- Standard, non-elevated user; AC power, Balanced scheme. This was the existing interactive desktop, with Chrome, Antigravity IDE, OneDrive sync, AyuGram and other processes retained. The top-25 process snapshot is ranked by cumulative CPU, **not** concurrent CPU load. This is not an isolated/quiet benchmark and no unrelated application was closed. Power scheme was read; the separate Windows power-mode selector was not independently verified. Shell modification tools were not exhaustively inventoried.
- All application launches used **no command-line arguments**; `--native-taskbar` was never supplied. No recovery helper was running in measured preview. Main-process measurements therefore also represent the observed IslandTaskbar process scope, with zero helper contribution; takeover-mode overhead remains unmeasured.

## Method and runs

Classification: **Auto-eligible / Safe (S)** measurement with programmatic UI Automation input; human-perceived responsiveness remains a **Manual / Safe (S), Not run** assessment. BCL/.NET Process APIs and Windows `Process/Working Set - Private` counters were used with PowerShell and UI Automation; no test framework or external runtime/package was introduced. Tool/method approval under OD-003 is not inferred from executing this baseline.

Primary run `verified-1`:

1. Start the actual Release executable; locate its top-level UI Automation window and collapsed toggle. Launch-to-UIA-window observation was **2,032 ms**. This is one warm launch, not cold boot, first-run acceptance, visible-pixel timing or an interactive-ready proof.
2. Sample **30 s collapsed warm-up**, then **120 s collapsed idle**: no input, no open panel, no test fixture, original empty/missing pins file retained.
3. Invoke the real expand control, move the pointer onto the Start control to prevent normal auto-dismiss, and sample **60 s expanded Taskbar Mode**. Verify visible/offscreen state using phase-end UIA trees. No Music Mode, media playback or R2/R3 panel test was performed.
4. Collapse and sample **30 s**, then perform **ten more expansion/collapse cycles** with 300 ms pauses after each action, then sample **30 s collapsed recovery**. All 11 expansion and 11 collapse observations returned their expected controls.
5. Close the owned preview normally and verify process/native/protected-file state.

There are **270 nominal 1 Hz samples over 270.071 sampled seconds**; total harness time 286.105 s includes setup and actions. Actual intervals range **0.969–1.033 s**. Each phase resets its CPU/time baseline. Startup before window discovery and action gaps are excluded from resource-phase averages. Expansion/collapse phase beginnings include transition/settling work; the expanded steady subset excludes its first five samples.

CPU = `100 × delta TotalProcessorTime seconds / actual monotonic wall seconds`. One-core CPU may exceed 100% when multiple threads run. Total-machine CPU divides by **8 logical processors**. Reported CPU averages are elapsed-time weighted; peaks are the largest sampled interval, not instantaneous peaks. Memory/handle/thread means are arithmetic sample means. Memory is raw bytes in CSV, **decimal MB (1,000,000 bytes)** in this report; no working-set trim or forced GC was used. Working set is resident private plus shared pages, private working set is resident private pages, and private bytes is private committed address-space memory. These are distinct quantities; the counter and Process readings are sequential rather than an atomic snapshot.

Other runs are retained separately:

- `baseline-1` predates this execution and crashed before window discovery. Its old debugger/startup-hook evidence is preserved, but contributes **no performance result**. The current source already contains an event-driven fallback for the failing High Contrast subscription; this delivery does not claim ownership of that change or of its historical crash diagnosis.
- `current-1` collected 270 samples, but preview was accidentally launched before the rebuild finished. The build failed on its locked executable. Its values are diagnostic only, excluded from the primary candidate comparison. The error is retained in `session-20261205/build-release.txt`; the app was then closed, the build completed successfully, and `verified-1` reran the full workload.
- `interaction-1` separately exercises real pinned launching and switching with a temporary test pin; its pin-loaded memory is not pooled with empty-pin idle.
- `activity-1` uses an explicit, per-child-process .NET startup hook to count existing callbacks. It is instrumented evidence about recurring work, **excluded from the uninstrumented resource baseline**. No global environment variable was changed.
- A second uninstrumented candidate run, including extended post-churn idle, is reported in the repeat-results section below.

## Primary CPU measurements

Percentages below are **minimum / weighted average / sampled peak**.

| Phase | Samples / measured seconds | One-core CPU % | Total-machine CPU % |
|---|---:|---:|---:|
| Collapsed warm-up | 30 / 30.017 | 0 / 0.885 / 4.682 | 0 / 0.111 / 0.585 |
| Collapsed idle | 120 / 120.015 | 0 / 1.445 / 18.998 | 0 / 0.181 / 2.375 |
| Expanded, including settling | 60 / 60.021 | 0 / 4.868 / 82.167 | 0 / 0.609 / 10.271 |
| Collapsed after expansion | 30 / 30.013 | 0 / 1.822 / 32.733 | 0 / 0.228 / 4.092 |
| Collapsed after ten more cycles | 30 / 30.005 | 0 / 0.781 / 6.229 | 0 / 0.098 / 0.779 |

Excluding the first five expanded samples leaves **54.997 s / 55 samples**, average **3.154% one core / 0.394% total machine**, peak **27.906% one core / 3.488% machine**. The steady expanded cost is therefore not just the opening transition. Initial idle had nonzero CPU in 58/120 intervals; at this CPU clock granularity those same 58 intervals exceeded 1% of one core. No sampled `Process.Responding` result was false in the primary run. This coarse status is not a continuous UI-thread latency measurement.

## Primary memory and resource measurements

Memory entries are **minimum / average / sampled peak**, decimal MB.

| Phase | Working set MB | Private working set MB | Private bytes MB |
|---|---:|---:|---:|
| Collapsed warm-up | 136.167 / 136.699 / 137.007 | 30.196 / 30.545 / 31.093 | 41.361 / 41.654 / 41.873 |
| Collapsed idle | 137.114 / 139.971 / 146.432 | 29.786 / 32.361 / 38.371 | 40.813 / 43.549 / 49.545 |
| Expanded | 159.113 / 161.378 / 164.299 | 42.713 / 44.848 / 47.690 | 54.116 / 56.480 / 59.351 |
| Collapsed after expansion | 163.963 / 165.122 / 166.302 | 46.096 / 47.259 / 48.447 | 58.274 / 59.134 / 59.806 |
| Collapsed after ten more cycles | 173.351 / 175.571 / 179.778 | 54.952 / 57.177 / 61.387 | 68.076 / 69.849 / 73.724 |

| Phase | Handles min / avg / max | Threads min–max |
|---|---:|---:|
| Collapsed warm-up | 948 / 951.0 / 956 | 36–37 |
| Collapsed idle | 947 / 952.1 / 961 | 25–36 |
| Expanded | 1045 / 1049.4 / 1053 | 27–29 |
| Collapsed after expansion | 1058 / 1060.1 / 1063 | 29–30 |
| Collapsed after ten more cycles | 1058 / 1062.2 / 1067 | 26–30 |

Post-churn means increased from initial idle by **35.600 MB working set**, **26.300 MB private bytes**, and about **110 handles**. This is an observed within-process state/workload increase, not a measured regression against an older commit. It warrants retention/long-run investigation; this short primary run does not distinguish retained visual caches, uncollected allocations and leaked objects.

## Actual launching and switching

`interaction-1` launches the same Release candidate with one temporary pin pointing to the locally built .NET 10 x64 WinForms fixture in `Fixture/`. Existing pin-file bytes/existence are captured before input; the temporary pin is removed after normal app exit (the original pin file was absent). Windows settings and startup registration are untouched. The fixture is only a controlled target application; the IslandTaskbar launcher, resolver, window discovery and switching code are real. Six processes/windows were launched through the pinned button, with ready files written from each fixture's `Shown` event. Twelve switches alternated between the first two fixtures through their actual running-window buttons; success requires UIA focused-process identity to equal the requested fixture PID.

| Observation | Count | Minimum / average / maximum ms | Outcome |
|---|---:|---:|---|
| Pinned invocation → fixture ready observed | 6 | 702.000 / 861.600 / 1354.020 | Six owned processes reached ready |
| Running-window invocation → requested process focused | 12 | 40.545 / 50.487 / 73.904 | 12/12 requested focus identities observed |
| Expand → Start control available, interaction run | 18 | 44.319 / 159.087 / 363.973 | All expected controls found |
| Expand → Start control available, primary run | 11 | 82.796 / 185.383 / 803.340 | All expected controls found |
| Collapse → collapsed toggle available, primary run | 11 | 30.399 / 36.210 / 50.035 | All expected controls found |

Launch latency includes target startup, observation polling (25 ms), process enumeration and file observation; switch latency includes UIA/polling overhead. Control availability can precede animation completion and is **not frame time, input-to-photon latency or proof of perceived immediacy**. The first fixture launch was 1354 ms; later five averaged 763 ms. No timing threshold for these proxy endpoints has been approved.

Interaction CPU was sampled around each individual invocation, not continuously over all intervening expansion/pauses: six launch slices total **5.188 s**, weighted average **90.958% one core / 11.370% machine**, maximum **109.201% / 13.650%**; twelve switch slices total **0.648 s**, average **86.825% / 10.853%**, maximum **143.324% / 17.915%**. Very short switch slices are especially sensitive to CPU-accounting granularity and pending transition work. These are baseline-only observations; do not compare them to idle limits. All 108 samples in this run reported `Responding=true`. Full raw per-action outcomes, per-slice CPU and min/avg/max resource figures are in `actions.json`, `samples.csv` and `summary.json`.

No human-visible lag/hang assessment, failing/slow app target, synthetic CPU-heavy load or controlled 12+ window stress was performed. The successful ordinary launches and switches provide bounded functional/latency evidence, not full PRF-06 acceptance.

## Recurring work and source investigation

The separately instrumented `activity-1` added counters to the existing adapter/service events and the two UI dispatcher timers, then logged cumulative counts at 1 Hz from a diagnostic-only timer. Reflection/startup-hook source and build output are retained. Rates below use the timestamp span between callback-counter snapshots wholly inside each phase, avoiding boundary interpolation.

| Phase interior | Observed seconds | Window notifications / changed snapshots | Outside-click ticks | Transition ticks |
|---|---:|---:|---:|---:|
| Collapsed | 28.026 | 11 / 2 | 0 | 0 |
| Expanded | 28.001 | 9 / 4 | 536 (19.143 Hz) | 0 |
| Recollapsed | 18.003 | 6 / 1 | 0 | 0 |

- **Confirmed expanded recurring source:** `IslandWindow.xaml.cs:175`, `OnModeChanged`, and `OnOutsideClickTick` implement a nominal **45 ms** dispatcher timer for mouse-button/cursor polling. It starts only in Taskbar Mode and stops on collapse. Its existing comment documents unreliable XAML pointer-exit notifications on the layered/region window. Actual steady rate here was 19.143 Hz. This is a measurable review opportunity, not proof that removing it preserves dismissal behavior or that it accounts for all expanded CPU.
- **Confirmed event-triggered background source:** `Win32WindowSystem.OnWindowChanged` raises `WindowsChanged` from global window events, including while collapsed; `WindowManagerService` coalesces these with an **80 ms one-shot** delay and does enumeration on a worker. The diagnostic observed events and changed snapshots at collapsed idle. It does not count every enumeration or provide sampled CPU stacks, so CPU attribution to that path remains a candidate rather than a proven root cause.
- **Observed reduction on collapse:** outside-click and transition ticks were both zero throughout the collapsed diagnostic interiors. `UpdateVisualTimer` gates transition ticking on active transition/visibility. ClockService cancels its one-shot when inactive; the native-taskbar 250 ms watch is inside the opt-in takeover path and does not run in this preview. These latter service/scope conclusions are source inspection, not a complete OS wake-up trace.
- **Retention candidate:** expansion/cycle work reproducibly increases the measured resident/private/handle footprint. `ApplyProgress` constructs outline PathFigure/PathGeometry objects during geometry transitions, and expanded controls/resources remain in the live window. Those are allocation candidates, **not proven owners of the retained delta**. No heap/allocation trace or GDI/USER-object inventory was collected.

At the time of this original baseline, no before/after optimization or validated production fix was claimed; no comparable older-commit baseline established a temporal code regression. Speculatively removing dismissal polling, changing timing, forcing GC, trimming working set or changing visuals would conceal cost or risk behavior. No such change was made. Historical findings were recorded as PERF-R1-001 (one-core idle CPU above 1%) and PERF-R1-002 (post-use idle working set above 150 MB). Under the December 6 definitions, PERF-R1-001 is a diagnostic observation rather than a failed total-capacity-average target; PERF-R1-002 remains an unmet target, including after the later engineering fix. Source ownership remains as qualified above.

## Targets and remaining acceptance

| Test / documented target | Executed result and status |
|---|---|
| PRF-02, idle total working set <150 MB | Initial empty-pin idle is below target. After ordinary use total working set is above 150 MB in both verified runs: **Unmet in measured preview scope**. Private working set/private bytes are diagnostic only. |
| PRF-04, idle average CPU <1% of total capacity | Initial-idle averages are 0.181% / 0.063% total capacity: **Numerical target met for the observed preview windows**. Primary 1.445% one-core average and 2.375% total-capacity interval peak are separate diagnostics. No full release-acceptance pass is inferred. |
| PRF-03, resource growth | Executed expansion/collapse churn; resident/private memory and handles increased. **Baseline/suspected retention**, not proven leak. No pin-edit churn or long-session stability acceptance. |
| PRF-05, CPU during interaction | Executed actual expansion, launch and switching; averages and peaks recorded. **Baseline only**, no invented interaction CPU threshold. |
| PRF-06, responsiveness | Six launches and 12/12 focus switches observed; no false sampled Responding status. **Partial; full manual/stress acceptance Not run**. |
| PRF-07, 60 fps/no dropped frames | **Blocked** by the unapproved frame-pacing method in TESTING.md/OD-003; no fps/dropped-frame result inferred from control timing. |
| PRF-08, unnecessary polling/wake-ups | Measured conditional expanded polling and collapsed suppression; event-triggered work observed. **Partial**; no exhaustive unnecessary-work or OS wake-up pass. |
| PRF-01, startup | One warm launch-to-UIA proxy per run; **baseline only**. Reboot/cold start/first-run behavior Not run. |
| PRF-10, normal cleanup | Owned previews exited normally, owned fixture processes closed, native/source/protected/pin-state comparisons recorded. **Observed safe-preview cleanup**, not takeover recovery acceptance. |
| PRF-11 / PRF-12 | Forced-termination cleanup and long-session leak stability **Not run**; no hiding/recovery scenario exercised. |
| PRF-09, R3 monitoring | **Not applicable to this R1 run**; no R3 monitoring test performed. |

CPU normalization and the memory metric are now defined in `TESTING.md` §7.1. TOD-04 still leaves the memory acceptance statistic (mean versus peak), normative process aggregation/scope, standard observation conditions and process-mode coverage open; exact OS-build and approved-tool/method coverage remain limitations. Reported memory means are descriptive statistics, not a newly selected acceptance rule. All post-churn working-set samples exceed 150 MB in both verified runs, so the observed overrun does not depend on choosing mean versus peak. Short-duration sample peaks are not continuous maxima, UIA is not a render trace, the desktop was not isolated, and normal preview omits takeover/helper costs. US-028 is not marked complete.

## Evidence and safety ledger

- `Measure-CurrentRelease.ps1`, `Measure-ExtendedRelease.ps1`, `Measure-Interactions.ps1`, `Measure-Activity.ps1`: reproducible executed workloads; script paths are relative to `.diagnostics/R1-Performance/`. `Summarize.ps1` derives `summary.json` from raw CSV and action files. `activity-summary.json` and `expanded-steady.json` preserve the filtered calculations.
- Each successful run contains `environment.json`, `startup.json`, `owned-app.json`, `events.txt`, `samples.csv`, phase UIA trees, `actions.json`, `measurement.json`, source/protected manifests, `native.before.json`, `native.final.json` and `cleanup.json`.
- Completed checks for `current-1`, `verified-1`, `interaction-1` and `activity-1` showed **zero source or protected/settings-file differences** within each run; see `session-20261205/preservation-checks.json`. The temporary fixture pin restored the original absent-file state; the existing pins lock file was retained. Fixture binaries/readiness files are intentional supporting evidence, not orphan processes.
- Native observer endpoints retained Explorer PID **11700**, taskbar HWND **65856**, `WasVisible=true`, AppBarState **1**, and the same work-area snapshot. `WasVisible` is native window visibility, not a screenshot or proof of taskbar input responsiveness. Explorer reported Responding=true. No hide call, taskbar-setting change, Explorer restart, Windows-setting change, unrelated-process termination, forced app termination, staging or commit was performed.
- Existing source edits were preserved. No file or process belonging to Island-HC-Test was touched. Design documents and protected media files were hash-checked, not edited. Final repeat/preservation results follow.

## Second uninstrumented run and final verification

`verified-2` used **identical executable/DLL hashes and HEAD**, with no startup hook and the same empty-pin workload. It extended the last collapsed phase to **180 s**. The run completed normally: **420 samples / 420.051 sampled seconds**, 438.971 s total harness time, actual intervals **0.967–1.026 s**. This repeat was not a post-fix build; there was no production change between these two verified runs.

| Phase | N | One-core CPU average / peak % | Total-machine CPU average / peak % | Working set min / avg / peak MB |
|---|---:|---:|---:|---:|
| Collapsed warm-up | 30 | 1.041 / 6.230 | 0.130 / 0.779 | 134.951 / 135.545 / 136.155 |
| Collapsed idle | 120 | 0.508 / 9.382 | 0.063 / 1.173 | 134.439 / 136.425 / 139.923 |
| Expanded, including settling | 60 | 4.218 / 71.790 | 0.527 / 8.974 | 156.422 / 157.772 / 158.949 |
| Collapsed after expansion | 30 | 1.718 / 37.378 | 0.215 / 4.672 | 161.169 / 161.780 / 162.222 |
| Collapsed after ten more cycles | 180 | 0.512 / 10.781 | 0.064 / 1.348 | 167.424 / 168.947 / 175.178 |

CPU minimum was zero in every repeat phase. Repeat memory private metrics and handle counts are also reported without selecting a favorable sample:

| Phase | Private working set min / avg / peak MB | Private bytes min / avg / peak MB | Handles min / avg / peak |
|---|---:|---:|---:|
| Collapsed warm-up | 29.377 / 29.896 / 30.855 | 41.300 / 42.398 / 42.652 | 932 / 934.7 / 938 |
| Collapsed idle | 25.739 / 28.043 / 33.300 | 41.185 / 43.049 / 45.580 | 927 / 932.3 / 937 |
| Expanded | 39.166 / 40.351 / 41.738 | 55.370 / 56.010 / 57.115 | 1025 / 1028.1 / 1034 |
| Collapsed after expansion | 42.148 / 42.741 / 43.164 | 58.601 / 58.705 / 58.790 | 1043 / 1050.0 / 1056 |
| Collapsed after ten more cycles | 47.657 / 48.881 / 55.370 | 64.451 / 65.644 / 71.197 | 1030 / 1045.0 / 1052 |

Excluding the first five expanded samples in this repeat leaves **55.019 s**, average **2.840% one core / 0.355% machine**, one-core peak **17.218%**, average working set **157.789 MB**.

The initial-idle averages across the two verified runs are **0.508–1.445% one core / 0.063–0.181% total machine**. The repeat's one-core average is below 1%, whereas the primary run's is above it; **do not discard either run or call the CPU result deterministic**. The ambient desktop/workload was not controlled sufficiently to attribute that variation.

Post-use idle working set exceeded 150 MB in **both** verified runs. Every sample of the repeat's three-minute post-churn phase exceeded 150 MB, with a minimum of **167.424 MB**. During that phase it nevertheless declined from **173.437 to 168.112 MB**; private bytes declined **69.673 to 64.831 MB**, and handles **1052 to 1047**. This is evidence of some recovery and argues against calling this a demonstrated monotonically growing leak. It fails the selected total-working-set target. No validated causal fix was identified or claimed in this original baseline; the later engineering report documents the demonstrated retention fix and remaining memory overrun.

Final verification of the December 5 baseline checked raw sample counts/intervals, candidate hashes, control-state trees, action identities, normal cleanup, source/protected/pin-state comparisons and the unchanged Git index. Both verified runs had zero false sampled Responding results. All five new runs' owned preview processes exited; the six owned fixture processes were closed normally. Per-run checks include the extended repeat. The session-wide 196-file source/test manifest matched its initial hashes. `docs/R1-performance-baseline.md` was that baseline delivery's only deliverable outside the ignored diagnostics directory; no source change, stage or commit was made by that delivery. See `session-20261205/final-verification.json` and `preservation-checks.json` for machine-readable results. The December 6 interpretation update edits only documentation and reuses this evidence without new runtime execution.
