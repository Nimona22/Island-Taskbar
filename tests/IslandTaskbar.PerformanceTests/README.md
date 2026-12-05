# US-028 real WinUI row-measurement retention regression

Auto-eligible / Safe (S). Runs on the target Windows desktop against the actual Release x64 preview. It never enables native-taskbar ownership. The console checker uses only .NET BCL and consumes actual debugger evidence; it does not simulate WinUI or infer retention from source text.

The supporting harness in `.diagnostics/R1-Performance/Measure-RowRegression.ps1` starts the owned preview with the diagnostic HeapHook, warms its real empty pinned-list row measurement once, calls the existing measurement method 30 times twice on the UI dispatcher, and takes full-GC/SOS snapshots after each batch. Existing local CDB/SOS and CsWin32 memory-probe paths are explicit in the harness. If these prerequisites are missing, the desktop collection cannot be reported as passing. Diagnostic forced GC/debugger pauses are not resource-baseline samples.

After collecting to a fresh directory, run:

```powershell
dotnet run --project tests/IslandTaskbar.PerformanceTests -c Release -- .diagnostics/R1-Performance/targeted-20261205/row-reuse .diagnostics/R1-Performance/targeted-20261205/row-red
```

The pre-fix run fails because each measurement leaves two TextBlocks and one pinned-template binding alive after full GC. The post-fix run must keep both counts equal to the warmed count, and all 61 measured row heights must equal the pre-fix height. This is a lifetime/geometry invariant, not a new CPU or memory acceptance threshold. The generated binding type name is intentionally tied to this XAML template; update the diagnostic if the template generator changes.

Baseline methodology, environment, before/after results and preservation are recorded in `docs/R1-performance-engineering.md`. No NuGet test framework or other runtime is required.
