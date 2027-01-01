using System.Diagnostics;
using BetterUninstaller.Inventory;

const int runs = 7;
const int syntheticCount = 10_000;
var scanTimes = new List<double>(runs);
var firstIndexTimes = new List<double>(runs);
var warnings = new HashSet<string>();
InventoryResult desktop = null!;
InventoryResult packaged = null!;

Console.WriteLine("Read-only inventory benchmark");
Console.WriteLine("Run   Desktop ms   Store / MSIX ms   First index ms   Full index ms");
for (int run = 1; run <= runs; run++)
{
    var timer = Stopwatch.StartNew();
    var desktopTask = InventoryReader.ReadDesktopAsync();
    var packagedTask = InventoryReader.ReadPackagedAsync();
    InventoryResult firstResult = await await Task.WhenAny(desktopTask, packagedTask);
    _ = new AppIndex(firstResult.Apps);
    double first = timer.Elapsed.TotalMilliseconds;
    desktop = await desktopTask;
    packaged = await packagedTask;
    _ = new AppIndex(desktop.Apps.Concat(packaged.Apps));
    double elapsed = timer.Elapsed.TotalMilliseconds;
    firstIndexTimes.Add(first);
    scanTimes.Add(elapsed);
    warnings.UnionWith(desktop.Warnings);
    warnings.UnionWith(packaged.Warnings);
    Console.WriteLine(
        $"{run,3} {desktop.Elapsed.TotalMilliseconds,12:F2} {packaged.Elapsed.TotalMilliseconds,17:F2} {first,17:F2} {elapsed,15:F2}");
}

Console.WriteLine();
Console.WriteLine($"{desktop.Apps.Count} desktop entries, {packaged.Apps.Count} Store / MSIX entries");
Console.WriteLine($"First index median (runs 2–{runs}): {Percentile(firstIndexTimes.Skip(1), 0.5):F2} ms");
Console.WriteLine($"Full index median (runs 2–{runs}): {Percentile(scanTimes.Skip(1), 0.5):F2} ms");

var installed = desktop.Apps.Concat(packaged.Apps).ToArray();
Console.WriteLine($"{installed.Count(app => app.Drive != InstalledApp.UnknownDrive):N0} entries have a drive letter; " +
    $"{installed.Count(app => app.SizeBytes is not null):N0} report an estimated size");
if (installed.Length > 0)
{
    MeasureSearch(new AppIndex(installed), "Installed");
    var synthetic = Enumerable.Range(0, syntheticCount).Select(i =>
        installed[i % installed.Length] with
        {
            Id = $"synthetic/{i}",
            Name = $"{installed[i % installed.Length].Name} {i}"
        });
    MeasureSearch(new AppIndex(synthetic), "Synthetic");
}

foreach (string warning in warnings)
    Console.Error.WriteLine(warning);

return warnings.Count == 0 && installed.Length > 0 ? 0 : 1;

static void MeasureSearch(AppIndex index, string label)
{
    string[] queries = ["micro", "microsoft", "visual studio", "edge", "zz-no-match", "1"];
    foreach (string query in queries)
        _ = index.Search(query);

    var samples = new double[120];
    for (int i = 0; i < samples.Length; i++)
    {
        long start = Stopwatch.GetTimestamp();
        _ = index.Search(queries[i % queries.Length]);
        samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    Console.WriteLine($"{label} search ({index.Count:N0} rows): median {Percentile(samples, 0.5):F2} ms, " +
        $"p95 {Percentile(samples, 0.95):F2} ms");
}

static double Percentile(IEnumerable<double> samples, double percentile)
{
    double[] sorted = samples.Order().ToArray();
    return sorted[(int)Math.Ceiling(sorted.Length * percentile) - 1];
}
