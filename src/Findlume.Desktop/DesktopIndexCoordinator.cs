using Findlume.Core;
using Findlume.UI;
using Microsoft.Extensions.Hosting;
using System.Threading.Channels;
using System.IO;

namespace Findlume.Desktop;

public sealed class DesktopIndexCoordinator(Engine engine) : BackgroundService, IIndexCoordinator, ISourceReconfigurator
{
    readonly Channel<string> queue = Channel.CreateBounded<string>(16);
    readonly Dictionary<string, IndexJob> jobs = new(StringComparer.Ordinal);
    readonly HashSet<string> dirty = new(StringComparer.Ordinal);
    readonly HashSet<string> running = new(StringComparer.Ordinal);
    readonly object watcherGate = new();
    readonly Dictionary<string, (string Path, FileSystemWatcher Watcher)> watchers = new(StringComparer.Ordinal);
    readonly object gate = new();
    volatile bool paused;
    public bool IsPaused => paused;
    public IndexJob[] Jobs { get { lock (gate) return jobs.Values.ToArray(); } }
    public IndexJob Queue(string collection)
    {
        lock (gate)
        {
            if (!engine.Roots.ContainsKey(collection)) throw new ArgumentException("Unknown source.", nameof(collection));
            if (jobs.TryGetValue(collection, out var active) && active.State is "queued" or "running")
            {
                if (running.Contains(collection)) dirty.Add(collection);
                return active;
            }
            var job = new IndexJob(Guid.NewGuid(), collection, "queued", 0, null, null, DateTimeOffset.UtcNow);
            jobs[collection] = job; engine.SaveJob(job);
            if (!queue.Writer.TryWrite(collection)) { job = job with { State = "failed", ErrorCode = "QueueFull" }; jobs[collection] = job; engine.SaveJob(job); }
            return job;
        }
    }
    public void Pause() => paused = true;
    public void Resume() => paused = false;
    public async Task ApplySourcesAsync(IEnumerable<Collection> collections, CancellationToken token = default)
    {
        var next = collections.Select(c => c with { Policy = (c.Policy ?? IndexPolicy.Default).Validate(), Root = Path.GetFullPath(c.Root) }).ToArray();
        var previousRoots = engine.Roots.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var previousPolicies = engine.Policies.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var changed = next.Where(collection =>
            !previousRoots.TryGetValue(collection.Id, out var oldRoot) ||
            !string.Equals(oldRoot, collection.Root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
            !previousPolicies.TryGetValue(collection.Id, out var oldPolicy) || !SamePolicy(oldPolicy, collection.Policy!))
            .Select(collection => collection.Id).ToArray();

        await engine.ReconfigureCollectionsAsync(next, token);
        lock (gate)
            foreach (var removed in jobs.Keys.Where(id => !engine.Roots.ContainsKey(id)).ToArray()) jobs.Remove(removed);
        SyncWatchers();
        foreach (var id in changed) Queue(id);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var reconciliation = new PeriodicTimer(TimeSpan.FromMinutes(5));
        var poll = Task.Run(async () =>
        {
            while (await reconciliation.WaitForNextTickAsync(stoppingToken))
                foreach (var id in engine.Roots.Keys) Queue(id);
        }, stoppingToken);
        var filePump = Task.Run(() => ProcessFileChanges(stoppingToken), stoppingToken);
        foreach (var id in engine.Roots.Keys) Queue(id);
        SyncWatchers();
        try
        {
          await foreach (var id in queue.Reader.ReadAllAsync(stoppingToken))
          {
            if (!engine.Roots.ContainsKey(id)) { lock (gate) jobs.Remove(id); continue; }
            while (paused) await Task.Delay(250, stoppingToken);
            IndexJob job;
            lock (gate) { running.Add(id); job = jobs[id] with { State = "running" }; jobs[id] = job; engine.SaveJob(job); }
            try
            {
                var scan = await engine.Reconcile(id, stoppingToken, (progress, total) =>
                {
                    while (paused)
                    {
                        stoppingToken.ThrowIfCancellationRequested();
                        Thread.Sleep(100);
                    }
                    lock (gate)
                    {
                        var next = jobs[id] with { Progress = progress, Total = total };
                        jobs[id] = next;
                        if (progress % 25 == 0 || progress == total) engine.SaveJob(next);
                    }
                });
                if (!engine.Roots.ContainsKey(id)) { lock (gate) jobs.Remove(id); continue; }
                lock (gate) { var next = jobs[id] with { State = scan.Failed == 0 && scan.Complete ? "ready" : "partial", Progress = scan.Checked, Total = scan.Checked, Result = scan, ErrorCode = scan.Complete ? null : "ScanLimitOrTraversalIncomplete" }; jobs[id] = next; engine.SaveJob(next); }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                lock (gate)
                {
                    if (!engine.Roots.ContainsKey(id)) jobs.Remove(id);
                    else { var next = job with { State = "failed", ErrorCode = "SourceScanFailed" }; jobs[id] = next; engine.SaveJob(next); }
                }
            }
            finally
            {
                lock (gate)
                {
                    running.Remove(id);
                    if (dirty.Remove(id)) queue.Writer.TryWrite(id);
                }
            }
          }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { DisposeWatchers(); }
        try { await Task.WhenAll(poll, filePump); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    void SyncWatchers()
    {
        var roots = engine.Roots.ToArray();
        lock (watcherGate)
        {
            foreach (var (id, current) in watchers.ToArray())
            {
                var match = roots.FirstOrDefault(root => root.Key == id);
                if (match.Key is not null && string.Equals(match.Value, current.Path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
                current.Watcher.Dispose();
                watchers.Remove(id);
            }
            foreach (var (id, path) in roots)
            {
                if (watchers.ContainsKey(id)) continue;
                try
                {
                    var watcher = new FileSystemWatcher(path) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite, InternalBufferSize = 32 * 1024 };
                    FileSystemEventHandler changed = (_, args) => QueuePathChange(id, args.FullPath);
                    RenamedEventHandler renamed = (_, args) => { QueuePathChange(id, args.OldFullPath); QueuePathChange(id, args.FullPath); };
                    watcher.Created += changed; watcher.Changed += changed; watcher.Deleted += changed; watcher.Renamed += renamed; watcher.Error += (_, _) => Queue(id);
                    watcher.EnableRaisingEvents = true;
                    watchers[id] = (path, watcher);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
        }
    }

    void DisposeWatchers()
    {
        lock (watcherGate)
        {
            foreach (var item in watchers.Values) item.Watcher.Dispose();
            watchers.Clear();
        }
    }

    static bool SamePolicy(IndexPolicy left, IndexPolicy right) => left.MaxFileBytes == right.MaxFileBytes &&
        left.MaxContentFiles == right.MaxContentFiles && left.MaxCatalogEntries == right.MaxCatalogEntries &&
        left.MaxDepth == right.MaxDepth && left.ContentExtensions.Order(StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(right.ContentExtensions.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

    void QueuePathChange(string collection, string fullPath)
    {
        if (!engine.Roots.TryGetValue(collection, out var root)) return;
        try
        {
            var relative = Path.GetRelativePath(root, fullPath);
            if (Directory.Exists(fullPath) || engine.IsKnownDirectory(collection, relative)) { Queue(collection); return; }
            engine.QueueFileChange(collection, relative);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or KeyNotFoundException)
        {
            if (engine.Roots.ContainsKey(collection)) Queue(collection);
        }
    }

    async Task ProcessFileChanges(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (paused) { await Task.Delay(250, token); continue; }
            var pending = engine.GetPendingFileChanges();
            if (pending.Length == 0) { await Task.Delay(250, token); continue; }
            foreach (var change in pending)
            {
                token.ThrowIfCancellationRequested();
                if (paused) break;
                try
                {
                    if (Directory.Exists(Path.Combine(engine.Roots[change.Collection], change.RelativePath))) Queue(change.Collection);
                    else await engine.ReconcileFile(change.Collection, change.RelativePath, token);
                    engine.CompleteFileChange(change.Collection, change.RelativePath);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception)
                {
                    if (change.Attempts >= 7)
                    {
                        Queue(change.Collection);
                        engine.CompleteFileChange(change.Collection, change.RelativePath);
                    }
                    else engine.RetryFileChange(change, "FileChangeRetry");
                }
            }
        }
    }
}
