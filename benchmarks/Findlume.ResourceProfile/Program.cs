using System.Diagnostics;
using System.Text.Json;
using Findlume.Core;
using Microsoft.Data.Sqlite;

var count = args.Length > 0 && int.TryParse(args[0], out var parsed) ? Math.Clamp(parsed, 10, 10_000) : 250;
var output = args.Length > 1 ? Path.GetFullPath(args[1]) : Path.Combine("artifacts", "resource-profile.json");
var root = Directory.CreateTempSubdirectory("findlume-resource-");
var database = Path.Combine(root.FullName, "profile.db");
var source = Path.Combine(root.FullName, "synthetic");
Directory.CreateDirectory(source);
var block = "Local search profile evidence: the synthetic planning record describes quarterly procurement, staff training, invoice status, and retention. ";
for (var index = 0; index < count; index++)
    await File.WriteAllTextAsync(Path.Combine(source, $"record-{index:D5}.md"), $"# Synthetic record {index}\n\n{string.Concat(Enumerable.Repeat(block, 12))}\n");

IEmbeddingProvider? embedding = null;
var modelPath = Environment.GetEnvironmentVariable("FINDLUME_TEST_MODEL");
if (!string.IsNullOrWhiteSpace(modelPath)) embedding = new E5(modelPath);
try
{
    var process = Process.GetCurrentProcess();
    var engine = new Engine(database, [new Collection("synthetic", source)], embedding);
    var beforeCpu = process.TotalProcessorTime;
    var timer = Stopwatch.StartNew();
    var scan = await engine.Reconcile("synthetic");
    timer.Stop();
    var indexingCpu = (process.TotalProcessorTime - beforeCpu).TotalSeconds;
    var queries = new List<double>();
    foreach (var query in new[] { "procurement quarterly", "invoice status", "staff training", "retention record", "planning evidence" })
    {
        var q = Stopwatch.StartNew();
        _ = engine.Search(new Request(query, embedding is null ? "keyword" : "hybrid", TopK: 10, Collection: "synthetic"));
        queries.Add(q.Elapsed.TotalMilliseconds);
    }
    queries.Sort();
    var result = new
    {
        createdUtc = DateTimeOffset.UtcNow,
        os = Environment.OSVersion.ToString(),
        framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
        processorCount = Environment.ProcessorCount,
        model = embedding?.Revision ?? "keyword-only",
        generatedFiles = count,
        scan,
        indexingWallSeconds = Math.Round(timer.Elapsed.TotalSeconds, 3),
        indexingCpuSeconds = Math.Round(indexingCpu, 3),
        queryP50Milliseconds = Math.Round(queries[queries.Count / 2], 2),
        queryP95Milliseconds = Math.Round(queries[(int)Math.Ceiling(queries.Count * .95) - 1], 2),
        peakWorkingSetMiB = Math.Round(process.PeakWorkingSet64 / 1024d / 1024d, 1),
        databaseMiB = Math.Round(new FileInfo(database).Length / 1024d / 1024d, 2),
        corpusBytes = Directory.EnumerateFiles(source).Sum(path => new FileInfo(path).Length),
        note = "Synthetic selected folder only. Peak working set includes process startup and optional model loading; it is not a hard limit."
    };
    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    await File.WriteAllTextAsync(output, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
}
finally
{
    if (embedding is IDisposable disposable) disposable.Dispose();
    SqliteConnection.ClearAllPools();
    Directory.Delete(root.FullName, recursive: true);
}
