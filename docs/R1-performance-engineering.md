# US-028 targeted performance engineering

Measured December 5, 2026; target assessment updated December 6 under user direction through C1. **A specific measurement-probe retention defect was reproduced and fixed. Post-use total working set improved in both matched benchmark reruns, but still exceeds 150 MB. Observed idle CPU averages meet the numerical total-capacity target; US-028 remains unaccepted.** The original [baseline](R1-performance-baseline.md) retains its historical measurements, with a dated update to their target interpretation.

Evidence root: `.diagnostics/R1-Performance/targeted-20261205/`. Production change: `IslandWindow.xaml.cs`, confined to row-measurement probe ownership/reuse. Regression: `tests/IslandTaskbar.PerformanceTests/`, using .NET BCL and actual WinUI/SOS evidence; no new test framework.

## Candidate and environment

- Investigation source HEAD: `55cf0127e96acc8e8bbe52c70d7759bcfd39aa25`. Comparing the original runs' tracked production-source hashes against the investigation start found no production-source drift. The original baseline DLL was still SHA-256 `16364503447F2DA8191E5632751A3D2CA23671058A876C07ACA1D12D41DA79A5`.
- Fixed actual Release x64 build: `dotnet build src/IslandTaskbar/IslandTaskbar.csproj -c Release -p:Platform=x64 --no-restore`, **zero warnings/errors**, 24.83 s; `build-reuse-release.txt`. DLL SHA-256 **`80D7038681B35196CC52906575CE1F1078BC795B0ED05B2F58B46CF6955A3AE9`**; EXE SHA-256 **`7E8217326B1D49F6E5BC2188ED0ACE7CB282FAAE4D5C379C30F54501960E17DA`**. The same fixed binaries were used for both uninstrumented reruns.
- Same existing Windows desktop: Windows 11 Pro 26H2 **26300.10075**, SDK 10.0.404/runtime 10.0.15, Windows App SDK 2.7.0, i5-8365U (4 cores/8 logical processors), 16.98 GB RAM, Intel UHD 620, physical 1920×1080/120 Hz. Screen-observer logical bounds remain virtualized; no scaling-setting change was made. Standard/non-elevated user, AC, Balanced scheme. Other desktop applications remained running. See each `environment.json`; this is not an isolated laboratory workload.
- `TESTING.md` specifies OS build **26300.9974**. Its December 6 clarification defines CPU normalization and the memory metric; measurement/tool approval, standard observation conditions and process-mode coverage remain qualified. No exact-build or release acceptance is inferred.
- Every preview launch used no arguments. No native-taskbar takeover/helper was enabled. All measured resources belong to the main preview; helper contribution was zero, not estimated from takeover mode.

## Proven cause and implementation

`MeasureItemRow` created a fresh title-measurement TextBlock on every call. When a list had no materialized item containers, it also called `ItemTemplate.LoadContent()` to create a temporary item tree. For the empty pinned list that tree includes another TextBlock, compiled bindings and flyout items. The method runs again during ordinary expansion and layout changes.

This was isolated from animation and input: the diagnostic hook invoked the **real** method on the UI dispatcher, once to warm up, then in two batches of 30 calls. Each batch was followed by full diagnostic collections and an SOS heap census. No expand/collapse was needed to reproduce the defect.

| Isolated lifetime regression | Warmed once | After 30 more calls | After 60 more calls |
|---|---:|---:|---:|
| Before: TextBlock instances | 7 | 67 | 127 |
| Before: pinned-template binding instances | 1 | 31 | 61 |
| Fixed: TextBlock instances | 8 | 8 | 8 |
| Fixed: pinned-template binding instances | 1 | 1 | 1 |

All **61 returned row heights were 50 DIPs**, both before and after. Thus the original method retained two TextBlocks and one compiled pinned-template binding per call despite full collection; the fixed method no longer accumulates them. The retained binding's generated `dataRoot` type was verified as `PinnedAppItemViewModel` in the generated XAML source. This is stronger evidence than correlating total working set with animation.

The fix gives each of the window's two ListViews one reusable title probe and, only if needed, one reusable empty-list template sample. Probes remain owned by that window instead of being created repeatedly. Each measurement refreshes title text/style/line count and current XamlRoot, invalidates measurement, and measures using current available widths. The fallback sample's subtree is invalidated before remeasurement so cached layout does not replace current text/display measurement. Real materialized items continue to use their existing path. No dimensions, tokens, animation timing, polling cadence, pin behavior or settings were changed.

An initial cleanup hypothesis—clearing temporary controls' XamlRoot after measurement—was executed and **failed** the same regression (7 → 67 → 127). It was removed completely; no ineffective cleanup change remains. Reusing the measurement objects is the validated production change. SOS establishes the retained managed/native-wrapper graph and controlled allocation source; it does not establish the complete internal WinUI native reference chain, so no undocumented native release API was introduced.

## Allocation/native/resource evidence

Two completed diagnostic runs, `profile-2` before and `profile-reuse` after, used the same workload: warm up, diagnostic full-GC baseline, one expansion/collapse, ten further cycles, then fifty more cycles. Each checkpoint records GC information, observed geometry-wrapper weak references, private/resident address-space categories, module names and GDI/USER counts. Existing local CDB/SOS collected `!dumpheap -stat`, `!eeheap -gc`, `!finalizequeue` and `!heap -s`, then detached. Native observations use CsWin32-generated `VirtualQueryEx`, `QueryWorkingSetEx`, `GetMappedFileName` and `GetGuiResources` in a separate process.

**These instrumented runs are attribution evidence, not idle-target measurements.** Forced collections, debugger pauses, reflection, metadata page-ins and the diagnostic hook affect their resource totals. No forced GC, working-set trimming or debugger was used in either uninstrumented benchmark rerun.

| Post-GC SOS census during actual UI churn | Before, after 10 cycles | Before, after 60 | Fixed, after 10 | Fixed, after 60 |
|---|---:|---:|---:|---:|
| TextBlocks | 83 | 389 | 15 | 15 |
| Empty pinned-template bindings | 36 | 189 | 1 | 1 |
| MenuFlyoutItems | 150 | 762 | 10 | 10 |
| GC allocated heap span, MB | 2.383 | 5.049 | 1.847 | 2.004 |
| Process LFH committed, KiB (`!heap -s`) | 30,940 | 48,372 | 28,080 | 30,928 |

The controlled row regression identifies the unnecessary object creation; actual churn reproduces the same accumulating classes; the reuse change removes that accumulation in both tests. Native heap commitment after sixty cycles was about **17.9 MB lower** in the matched instrumented run. This is process-heap evidence supporting the managed/native-backed UI retention diagnosis, not a claim that every LFH byte belongs to one XAML class. Heap free lists/caches and other UI work remain included.

Other findings distinguish costs that the original working-set-only result could not separate:

- **Geometry is allocated transiently.** Before the fix, `ApplyProgress` still produced many geometry wrappers, but all **824 observed geometry wrappers** were dead after the sixty-cycle diagnostic full collection. The corresponding fixed run likewise cleared its observed wrappers. These weak observations are about managed wrappers, not a complete native-object census; they do not prove a geometry leak or justify rewriting geometry/animation.
- **Managed live data is much smaller than private bytes.** Before the fix, the after-sixty settled hook sample reported roughly **4.94 MB managed estimate / 80.63 MB private bytes**. Fixed: **1.80 MB / 60.82 MB**. Runtime committed GC segments were about **10.81 MB before / 8.67 MB fixed**. Heap span, live estimate, fragmentation and GC segment commitment are distinct; none is the entire process-private footprint.
- **Native private regions account for much of the retained commitment.** From post-GC baseline to settled sixty-cycle endpoint, pre-fix committed MEM_PRIVATE regions rose **31.42 → 69.86 MB**; fixed **31.13 → 50.11 MB**. Resident MEM_PRIVATE rose **27.00 → 58.65 MB** before and **26.81 → 44.04 MB** fixed. The reduction agrees with the object/heap evidence; private bytes also include categories not identical to this region classification.
- **Image residency is a separate working-set component.** The instrumented pre-fix process's resident MEM_IMAGE pages rose **91.94 → 115.78 MB**, with unchanged commitment for those image mappings. Named contributors included Microsoft.Windows.SDK.NET.dll (+13.55 MB resident), Microsoft.WinUI.dll (+2.29 MB), Microsoft.ui.xaml.dll (+1.55 MB), D3DCompiler_47.dll (+1.09 MB) and CoreLib (+1.08 MB). The debugger/reflection can page metadata/code in, so these are not asserted to be the uninstrumented UI's component costs. Such page-ins do not by themselves demonstrate leaked private allocations; Windows controls their later residency.
- **Mapped/cached assets remain.** Unnamed mapped resident memory rose **22.56 → 26.07 MB** pre-fix and **22.22 → 25.75 MB** fixed. Named mapping records include Windows font-cache mappings. Unnamed mappings are not conclusively attributed to DWM/GPU/font assets by this probe, and no GPU-allocation trace was collected. Loaded modules included text input and WinUI components; no unbounded icon or media-asset cache was demonstrated.
- **No comparable GDI-handle accumulation was observed.** Pre-fix GDI object count was **54 initially, 57 after ten and sixty cycles**; USER objects 42 → 50 → 52. Fixed GDI 54 → 57 → 57; USER 42 → 49 → 49 at the corresponding native endpoints. GUI counts cannot exclude all native leaks. Region code also transfers successful `SetWindowRgn` ownership to Windows and deletes untransferred regions; that source inspection alone is not a leak test.

`profile-comparison.json`, raw `*-native.json`, debugger transcripts, hook snapshots and `profile-2/managed-diff.json` preserve the detail. An earlier `profile-1` address-space debugger command stalled the owned preview. It was timed out and the owned debugger/preview were force-cleaned; that partial run is excluded from comparisons. Its failure and `forced-owned-cleanup.json` remain recorded. The successful collector removed that command and used detach-on-exit debugging. Native-taskbar ownership was never active.

## Matched uninstrumented before/after benchmarks

Before: original `verified-1` and `verified-2`. After: `targeted-20261205/postfix-1` and `postfix-2`. The original scripts were rerun unchanged: **30 s collapsed warm-up, 120 s idle, 60 s expanded, 30 s recollapsed, ten further expansion/collapse cycles with 300 ms pauses, then 30 s or 180 s collapsed recovery**. Pointer placement holds the expanded panel open. Phase-end UIA trees and actual expand/collapse control outcomes are preserved.

Each shorter run has **270 samples**, each extended run **420 samples**, nominal **1 Hz**. Fixed sampled windows total **270.066 s / 420.044 s**, with **286.981 s / 437.137 s** total harness time. Actual fixed intervals span **0.980–1.019 s** (shorter) and **0.972–1.026 s** (extended). Startup and action gaps are excluded from phase averages; phase starts include ordinary settling. CPU means are elapsed-time weighted; memory means are arithmetic sample means. The diagnostic hook and global startup-hook environment were not enabled for these runs.

### Mean memory comparison, decimal MB

| Phase | Before short WS / private bytes | Fixed short WS / private bytes | Before extended WS / private bytes | Fixed extended WS / private bytes |
|---|---:|---:|---:|---:|
| Warm-up | 136.699 / 41.654 | 133.574 / 39.561 | 135.545 / 42.398 | 133.103 / 39.051 |
| Initial idle | 139.971 / 43.549 | 135.188 / 40.447 | 136.425 / 43.049 | 132.869 / 38.348 |
| Expanded | 161.378 / 56.480 | 150.678 / 48.483 | 157.772 / 56.010 | 147.381 / 46.935 |
| Recollapsed | 165.122 / 59.134 | 150.476 / 48.471 | 161.780 / 58.705 | 148.858 / 48.110 |
| Post-churn idle | **175.571 / 69.849** | **159.252 / 55.294** | **168.947 / 65.644** | **153.630 / 52.130** |

Post-churn working-set mean fell **16.319 MB / 9.3%** in the shorter comparison and **15.317 MB / 9.1%** in the extended comparison. Private-byte means fell **14.555 MB / 20.8%** and **13.514 MB / 20.6%**. Ambient conditions were not randomized or isolated; not every byte of this absolute difference is assigned to the fix. The shorter run's within-process private-byte increase from initial idle to post-churn fell **26.300 → 14.847 MB**, alongside the direct object-retention regression evidence.

### Fixed-run memory minimum / average / sampled peak, decimal MB

| Run / phase | Working set | Private working set | Private bytes |
|---|---:|---:|---:|
| Short warm-up | 133.022 / 133.574 / 134.140 | 27.509 / 28.031 / 28.725 | 39.383 / 39.561 / 39.739 |
| Short idle | 134.226 / 135.188 / 137.535 | 27.525 / 28.612 / 30.896 | 39.408 / 40.447 / 42.181 |
| Short expanded | 148.976 / 150.678 / 152.338 | 35.062 / 36.779 / 38.449 | 47.055 / 48.483 / 49.996 |
| Short recollapsed | 149.926 / 150.476 / 151.613 | 35.066 / 35.776 / 37.040 | 47.981 / 48.471 / 48.828 |
| Short post-churn | 153.747 / 159.252 / 163.856 | 38.244 / 43.749 / 48.357 | 50.278 / 55.294 / 59.498 |
| Extended warm-up | 131.920 / 133.103 / 133.816 | 26.477 / 27.778 / 28.549 | 37.970 / 39.051 / 39.473 |
| Extended idle | 131.949 / 132.869 / 133.628 | 23.499 / 25.986 / 27.189 | 37.868 / 38.348 / 38.621 |
| Extended expanded | 146.219 / 147.381 / 148.517 | 30.704 / 31.740 / 33.128 | 45.732 / 46.935 / 48.144 |
| Extended recollapsed | 146.932 / 148.858 / 149.504 | 30.519 / 32.445 / 33.096 | 47.157 / 48.110 / 48.234 |
| Extended post-churn | 152.236 / 153.630 / 161.587 | 34.804 / 35.972 / 44.372 | 49.824 / 52.130 / 59.007 |

### CPU comparison

Entries are **weighted mean / sampled peak**; all fixed phase minima were zero. Eight logical processors were observed throughout.

| Phase | Before short one-core % | Fixed short one-core % | Before extended one-core % | Fixed extended one-core % |
|---|---:|---:|---:|---:|
| Warm-up | 0.885 / 4.682 | 0.625 / 6.320 | 1.041 / 6.230 | 0.364 / 3.127 |
| Idle | 1.445 / 18.998 | 0.391 / 9.439 | 0.508 / 9.382 | 0.299 / 6.178 |
| Expanded | 4.868 / 82.167 | 2.916 / 32.737 | 4.218 / 71.790 | 2.838 / 33.843 |
| Recollapsed | 1.822 / 32.733 | 1.145 / 21.748 | 1.718 / 37.378 | 0.677 / 9.353 |
| Post-churn | 0.781 / 6.229 | 0.416 / 7.798 | 0.512 / 10.781 | 0.312 / 7.840 |

Divide each one-core figure by 8 for its total-machine basis. Fixed initial-idle total-machine averages were **0.049% / 0.037%**, peaks **1.180% / 0.772%**; fixed post-churn averages **0.052% / 0.039%**, peaks **0.975% / 0.980%**. Lower observed CPU is reported, not attributed wholly to allocation reuse or declared a statistically isolated CPU fix.

Neither fixed run reported a false sampled `Process.Responding` value. Each completed 11 expansions and 11 collapses. Maximum expand-to-control observations were 298/303 ms, collapse-to-control 25/26 ms. These are UIA control-availability observations, not frame pacing or subjective responsiveness. App-launch/window-switch workloads were not rerun for this row-measurement-only change; the original baseline's results remain historical, not new acceptance evidence.

## Metric definitions and TESTING.md targets

- **Working set:** resident private plus shared pages for the process (`WorkingSet64`), including code, mapped files and resident heaps. It can remain elevated after objects die because pages/caches/allocator segments remain resident. Summing processes can double-count shared pages; report main and helper scopes separately.
- **Private working set:** resident private pages, from the PID-matched Windows `Process/Working Set - Private` counter. It excludes shared resident pages; it is not private commitment.
- **Private bytes:** process-private committed memory (`PrivateMemorySize64`), including nonresident private commitment; not managed heap size and not a physical-memory measurement.
- **Managed metrics:** live estimate, allocated heap span, committed GC segments, fragmentation and cumulative allocated bytes are reported independently. `GetTotalAllocatedBytes` is cumulative allocation traffic, not surviving objects. Full diagnostic collections were controls for attribution, not a production memory policy.
- **CPU:** `100 × Δprocess CPU seconds / actual monotonic wall seconds` is percent of one logical processor; divide by 8 for percent of total machine capacity. Peaks describe individual sampled intervals, not instantaneous maxima. Do not substitute one favorable sample for the full-window mean.
- **Units:** decimal MB = 1,000,000 bytes in report tables; raw bytes remain in evidence. Native heap transcript KiB = 1,024 bytes. No 150 MB versus 150 MiB reinterpretation is used to manufacture a pass.

User direction on December 6 selects PRF-02 **total process working set <150 MB** and PRF-04 full-window average CPU **<1% of total logical-processor capacity**. The one-core figure, private working set and private committed bytes remain separate diagnostics. PRF-02 still requires main-process and all-app-process reporting; the measured main-only preview has no helper, so it cannot establish takeover/helper costs. A combined working-set sum can double-count shared resident pages. MiB is 1,048,576 bytes; the selected comparison is **150,000,000 bytes**, not 150 MiB. Standard idle/window definitions and tool/method approval remain open under TOD-04/OD-003. No threshold was raised, and no additional benchmark was run for this documentation update.

## December 6 target assessment and US-028 coverage

The following table restates existing uninstrumented evidence. CPU values are elapsed-time-weighted averages of total logical-processor capacity; memory values are arithmetic means in decimal MB. Memory means are descriptive statistics: the normative memory acceptance statistic (mean versus peak) and process aggregation/scope remain unresolved under TOD-04. No additional acceptance decision is inferred from this table. Initial idle contains 120 nominal 1 Hz samples per run; post-churn idle contains 30 samples in short runs and 180 in extended runs. Each run uses the same empty-pin preview workload described above. One-core CPU, sampled CPU peaks and all memory minima/peaks remain available in the preceding tables and raw files.

| Run | Initial idle CPU % | Post-churn idle CPU % | Initial idle total WS MB | Post-churn total WS MB | Post-churn private WS MB | Post-churn private committed MB |
|---|---:|---:|---:|---:|---:|---:|
| Before short, `verified-1` | 0.1806 | 0.0976 | 139.971 | 175.571 | 57.177 | 69.849 |
| Fixed short, `postfix-1` | 0.0488 | 0.0521 | 135.188 | 159.252 | 43.749 | 55.294 |
| Before extended, `verified-2` | 0.0635 | 0.0640 | 136.425 | 168.947 | 48.881 | 65.644 |
| Fixed extended, `postfix-2` | 0.0374 | 0.0391 | 132.869 | 153.630 | 35.972 | 52.130 |

Evidence paths are relative to the repository root:

- Before short: `.diagnostics/R1-Performance/verified-1/samples.csv`; before extended: `.diagnostics/R1-Performance/verified-2/samples.csv`.
- Fixed short: `.diagnostics/R1-Performance/targeted-20261205/postfix-1/samples.csv`; fixed extended: `.diagnostics/R1-Performance/targeted-20261205/postfix-2/samples.csv`.
- Derived comparisons: `.diagnostics/R1-Performance/targeted-20261205/benchmark-comparison.json` and `benchmark-summary.txt` in that same directory. Per-run `environment.json`, `measurement.json`, binary hashes and source manifests identify the measured candidates; these historical measurements are not a benchmark of every later HEAD.

**CPU numerical pass, limited to measured preview windows:** initial and post-use idle averages are below 1% of total capacity in all four runs. Fixed initial-idle means round to **0.049% / 0.037%**, and post-churn means to **0.052% / 0.039%**. Fixed initial-idle sampled peaks are 1.180% / 0.772% of total capacity; peaks are disclosed separately and do not replace the average criterion. Lower CPU was observed without an isolated causal CPU-performance experiment.

**Memory unmet:** both fixed post-churn working-set means exceed 150 MB (**159.252 MB / 153.630 MB**), and even their minima are **153.747 MB / 152.236 MB** (peaks **163.856 MB / 161.587 MB**). Every sample in those post-churn windows is over target, so the observed overrun is independent of the unresolved mean-versus-peak acceptance statistic. The 9.3% / 9.1% improvement does not satisfy PRF-02; lower private metrics cannot manufacture a pass.

**Why total WS remains high, within the evidence:** the proven probe-retention defect accounts for a demonstrated avoidable allocation source, and reuse prevents the observed object accumulation. Total working set also contains shared image/code and mapped resident pages, beyond private resident heaps. The instrumented classification above directly observes those categories and a reduction in private residency/commitment after the fix. It does not provide an exact decomposition of the uninstrumented residual overrun: debugger/reflection page-ins affect image residency, unnamed mappings are not conclusively assigned to GPU/font/DWM assets, and remaining allocator/cache/native ownership is unresolved. Cache/allocator retention is a possible contributor, not a proven complete explanation or an exemption from 150 MB. No production GC forcing, working-set trimming, speculative change or threshold relaxation follows from this assessment.

| US-028 acceptance criterion | Final evidence status for this delivery |
|---|---|
| Idle CPU <1% and idle memory <150 MB | **Unmet overall:** measured preview CPU averages numerically pass the total-capacity target; post-use total WS fails. Takeover/helper scope and exact target OS acceptance remain unmeasured. |
| Idle and expanded states avoid unnecessary high-frequency work | **Partial / unmeasured for full acceptance:** expanded outside-click polling measured at 19.142509 Hz; collapsed outside-click/transition ticks were zero in diagnostic interiors. The callback serves dismissal, but the exact cadence's necessity, exhaustive wake-ups and total CPU attribution are unproven. No full pass. |
| Monitoring and animation workloads are measured | **Unmeasured for full acceptance:** expansion/collapse resource workload was measured; no frame-rate/dropped-frame result exists. R3 monitoring was not exercised and is outside this R1 run. OD-003 frame-pacing approval remains open. |
| Responsive during ordinary app launching and switching | **Partial / unmeasured for full acceptance:** historical six launches and twelve successful focus switches, with no false sampled Responding result. These were not rerun for the fixed build; human-perceived immediacy, continuous UI latency and full stress coverage were not assessed. |
| Performance targets defined in TESTING.md before release acceptance | **Documentation requirement addressed:** selected metrics, units and unchanged thresholds are explicit in §7.1 and PRF-02/04. Remaining TOD-04/OD-003 method and coverage decisions still qualify release acceptance. |

**Final US-028 status: not Passed / not accepted.** Environment, ambient-load, preview-only process scope, tool approval and observation-duration caveats remain unchanged. No new runtime verification is claimed by this documentation update.

## Expanded outside-click polling

The original diagnostic measured **536 callbacks in 28.000509 s = 19.142509 Hz**. Its source is the **45 ms DispatcherTimer** initialized in `IslandWindow`, started in `OnModeChanged` only for Taskbar Mode and stopped on collapse. `OnOutsideClickTick` samples mouse-button transitions using `GetAsyncKeyState`, then calls `GetCursorPos`/`ScreenToClient` and tests the native surface outline. It maintains pointer-inside state, starts/cancels the 1.5 s auto-dismiss countdown, and collapses on a new outside press.

The existing source explains why it supplements XAML events: the layered/region window does not reliably raise PointerExited when the cursor leaves its region. Thus it serves real dismissal behavior. **The exact 45 ms cadence is not proven necessary** by that explanation or by a 19.1 Hz observation. Dispatch scheduling also means 45 ms nominal is not a guaranteed 22.2 Hz delivery rate. Changing it can alter button-edge detection and leave/dismiss latency; no approved latency bound or attended interaction comparison establishes a safe replacement interval. No excessive callback cost or safe event-only replacement was demonstrated in this investigation, so the polling implementation and cadence were preserved. Its underlying presentation-layer Win32 calls are pre-existing, outside this retention fix.

## Verification, preservation and remaining limits

- Release x64 compiles with zero warnings/errors. The existing shell/high-contrast/display/clock/settings console suite completed **159 checks**; startup registration in those checks is a fake, not a Windows-setting mutation. `shell-regressions.txt` records output.
- The new real-WinUI regression was executed **red** before the fix, **red** for the discarded root-clear attempt, then **green** for reuse. The final checker also verifies a nonempty warmed census, complete SOS evidence, exact call counts and unchanged row heights. It is a native lifetime/geometry invariant, not an invented performance threshold. See `regression-red.txt`, `row-green/` (failed attempt), `row-reuse/`, and `regression-final.txt`.
- The two successful fixed benchmark runs completed normally, with matching fixed binaries, raw CSV, action outcomes, UIA trees and cleanup records. The sixty-cycle fixed diagnostic also detached normally and closed its preview. The earlier stalled diagnostic's separate owned-force-cleanup is recorded explicitly.
- During the December 5 engineering run, source, protected-file, pin/settings and native-taskbar observations were checked before/after. No native-taskbar hiding, Windows-setting change, Explorer restart, unrelated-process termination, Island-HC-Test operation, stage or commit was performed. That run's deliverables outside ignored diagnostics were the intended window source, new regression files and this report; `TESTING.md`, `DESIGN_SYSTEM.md`, protected media files and the baseline report were unchanged then. The December 6 documentation-only update changes `TESTING.md` and the two existing R1 performance reports; it changes no source or evidence artifacts.
- The row-measurement accumulation is fixed and bounded in the executed cases. Residual private/native/cache growth is **not** fully attributed. Native allocation stacks, exact WinUI internal ownership, GPU allocations and very long sessions remain unprofiled. The profiler census is not a perfect count of every native object; GDI/USER counts exclude many native allocations.
- No frame-rate/dropped-frame result, full accessibility/display-setting sweep, human-perceived responsiveness pass, slow/failing-launch stress or takeover/helper performance result is claimed. The unsupported servicing-revision difference and TESTING.md OD-003/TOD-04 caveats remain. Further engineering should target a separately demonstrated residual defect rather than trimming working set, forcing GC or weakening the target.
