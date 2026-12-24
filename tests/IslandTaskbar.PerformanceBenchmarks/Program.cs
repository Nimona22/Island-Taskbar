using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using BenchmarkDotNet.Running;

namespace IslandTaskbar.PerformanceBenchmarks
{
    /// <summary>
    /// Entry point: runs benchmarks and compares results against a committed baseline.
    /// Usage: dotnet run -c Release -- [--baseline path] [--tolerance 1.5] [--update-baseline]
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            string? baselinePath = null;
            double tolerance = 1.5;
            bool updateBaseline = false;
            var benchmarkArgs = new List<string>();

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--baseline" when i + 1 < args.Length:
                        baselinePath = args[++i];
                        break;
                    case "--tolerance" when i + 1 < args.Length:
                        if (!double.TryParse(args[++i], System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out tolerance) || tolerance <= 0)
                        {
                            Console.Error.WriteLine("Invalid --tolerance value.");
                            return 2;
                        }
                        break;
                    case "--update-baseline":
                        updateBaseline = true;
                        break;
                    default:
                        benchmarkArgs.Add(args[i]);
                        break;
                }
            }

            if (benchmarkArgs.Count == 0)
            {
                benchmarkArgs.Add("--filter");
                benchmarkArgs.Add("*");
            }

            var summary = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(benchmarkArgs.ToArray());
            string artifacts = Path.Combine(Directory.GetCurrentDirectory(), "BenchmarkDotNet.Artifacts");
            string? resultsFile = Directory.Exists(artifacts)
                ? Directory.EnumerateFiles(artifacts, "*-report-github.md", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;
            if (resultsFile is null)
            {
                Console.Error.WriteLine("No BenchmarkDotNet report found; benchmarks may have failed.");
                return 1;
            }

            string report = File.ReadAllText(resultsFile);
            var results = ParseReport(report);
            if (results.Count == 0)
            {
                Console.Error.WriteLine("Could not parse benchmark results from " + resultsFile);
                return 1;
            }

            Console.WriteLine("Parsed benchmark results:");
            foreach (var (name, meanNs) in results.OrderBy(r => r.Key))
                Console.WriteLine($"  {name}: {meanNs:F2} ns");

            if (updateBaseline)
            {
                string outPath = baselinePath ?? "baseline.json";
                File.WriteAllText(outPath, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"Baseline written to {outPath}");
                return 0;
            }

            if (baselinePath is null || !File.Exists(baselinePath))
            {
                Console.WriteLine("No baseline supplied; reporting only.");
                return 0;
            }

            var baseline = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(baselinePath)) ?? new();
            bool failed = false;
            const double NoiseFloorNs = 1_000.0;
            foreach (var (name, meanNs) in results)
            {
                if (!baseline.TryGetValue(name, out double baseNs))
                {
                    Console.WriteLine($"  [NEW] {name}: {meanNs:F2} ns (no baseline entry)");
                    continue;
                }

                if (baseNs < NoiseFloorNs)
                {
                    Console.WriteLine($"  [info] {name}: {meanNs:F2} ns vs baseline {baseNs:F2} ns (below noise floor; not enforced)");
                    continue;
                }

                double ratio = meanNs / baseNs;
                string status = ratio > tolerance ? "REGRESSION" : "ok";
                Console.WriteLine($"  [{status}] {name}: {meanNs:F2} ns vs baseline {baseNs:F2} ns (x{ratio:F2}, tolerance x{tolerance:F2})");
                if (ratio > tolerance) failed = true;
            }

            return failed ? 1 : 0;
        }

        private static Dictionary<string, double> ParseReport(string markdown)
        {
            var results = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (string line in markdown.Split('\n'))
            {
                string trimmed = line.Trim();
                if (!trimmed.StartsWith('|') || trimmed.Contains("Method", StringComparison.Ordinal) || trimmed.Contains("---", StringComparison.Ordinal))
                    continue;

                string[] cells = trimmed.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (cells.Length < 2) continue;
                string method = cells[0].Trim('`');
                if (!TryParseTime(cells[1], out double ns)) continue;
                results[method] = ns;
            }

            return results;
        }

        private static bool TryParseTime(string cell, out double ns)
        {
            ns = 0;
            string[] parts = cell.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !double.TryParse(parts[0].Replace(",", string.Empty, StringComparison.Ordinal),
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value))
                return false;

            ns = parts[1] switch
            {
                "ns" => value,
                "μs" or "us" => value * 1_000,
                "ms" => value * 1_000_000,
                "s" => value * 1_000_000_000,
                _ => 0,
            };
            return ns > 0;
        }
    }
}
