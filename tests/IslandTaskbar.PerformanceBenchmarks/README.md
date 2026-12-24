# Performance benchmarks

Deterministic micro-benchmarks for the pure-logic services. No UI, Win32, or
desktop session is required, so these run on hosted CI and compare against a
committed baseline.

## Targets

- `SystemActivityCalculator` — CPU/GPU/transfer calculations and formatters.
- `AudioSpectrumAnalyzer` — 512-sample FFT and band processing (no allocations in steady state).
- `TaskbarRowSizing` — viewport budget and row-height math.

## Run locally

```powershell
dotnet run --project tests/IslandTaskbar.PerformanceBenchmarks -c Release -- `
  --baseline tests/IslandTaskbar.PerformanceBenchmarks/baseline.json --tolerance 2.5
```

Pass `--update-baseline` to rewrite `baseline.json` after an intentional change:

```powershell
dotnet run --project tests/IslandTaskbar.PerformanceBenchmarks -c Release -- `
  --update-baseline --baseline tests/IslandTaskbar.PerformanceBenchmarks/baseline.json
```

Benchmarks below a 1,000 ns noise floor are reported but not enforced; tiny
operations are dominated by measurement noise on shared CI runners.

## CI

`.github/workflows/perf.yml` runs on PRs and pushes touching the benchmarked
sources or the benchmark project, and on manual dispatch. It fails the job when
an enforced benchmark exceeds the tolerance relative to `baseline.json` and
uploads the full BenchmarkDotNet artifacts.
