using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

// US-028: verify actual WinUI/SOS evidence produced by the safe row-measurement
// harness; no simulated heap, test framework or product instrumentation is used.
if (args.Length is < 1 or > 2)
    throw new ArgumentException("Provide the executed row-retention run directory and optionally the pre-fix run directory.");

string run = Path.GetFullPath(args[0]);
int Count(string stage, string type)
{
    string log = File.ReadAllText(Path.Combine(run, stage + "-debugger.txt"));
    if (!log.Contains("Total ", StringComparison.Ordinal) || !log.Contains("GC Allocated Heap Size:", StringComparison.Ordinal) || !log.Contains("Detached", StringComparison.Ordinal))
        throw new InvalidDataException("A completed SOS heap snapshot is required: " + stage);
    var match = Regex.Match(log, @"(?m)^[0-9a-fA-F]{16}\s+(\d+)\s+\d+\s+" + Regex.Escape(type) + @"\r?$");
    return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
}

foreach (string type in new[] { "Microsoft.UI.Xaml.Controls.TextBlock", "IslandTaskbar.Presentation.Windows.IslandWindow+IslandWindow_obj40_Bindings" })
{
    int warm = Count("warm", type), after30 = Count("after30", type), after60 = Count("after60", type);
    Console.WriteLine($"{type}: warm={warm}, after30={after30}, after60={after60}");
    if (warm == 0)
        throw new InvalidDataException("The warmed measurement probe is missing from the heap evidence: " + type);
    if (after30 != warm || after60 != warm)
        throw new InvalidOperationException("Temporary row-measurement objects survived full collections and accumulated: " + type);
}

double ReadWarmHeight(string directory)
{
    using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "measure-1-warm.json")));
    return json.RootElement.GetProperty("Heights")[0].GetDouble();
}
double expected = ReadWarmHeight(args.Length == 2 ? Path.GetFullPath(args[1]) : run);
foreach (string command in new[] { "measure-1-warm", "measure-30-a", "measure-30-b" })
{
    using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(run, command + ".json")));
    int expectedCount = command == "measure-1-warm" ? 1 : 30;
    var heights = json.RootElement.GetProperty("Heights");
    if (heights.GetArrayLength() != expectedCount || heights.EnumerateArray().Any(height => height.GetDouble() != expected))
        throw new InvalidOperationException("Measured row height changed: " + command);
}
Console.WriteLine($"PASS: 61 real row measurements retained no additional probe TextBlocks/template bindings; row height remains {expected} DIPs.");
