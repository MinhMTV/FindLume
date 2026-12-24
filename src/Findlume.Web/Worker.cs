using Findlume.Core;
using System.Collections.Concurrent;
using System.Threading.Channels;

public record Job(Guid Id,string Collection,string State,int Progress=0,Scan? Result=null,
    string? ErrorCode=null,DateTimeOffset? CreatedUtc=null,int Total=0);

public sealed class Worker(Engine engine) : BackgroundService
{
    readonly ConcurrentDictionary<string,Job> latest=new();
    readonly Channel<string> queue=Channel.CreateBounded<string>(128);
    readonly HashSet<string> dirty=new();
    readonly object gate=new();
    volatile bool paused;
    public bool IsPaused=>paused;
    public void Pause()=>paused=true;
    public void Resume()=>paused=false;
    public Job[] Jobs=>latest.Values.OrderBy(j=>j.Collection).ToArray();

    Job Save(Job job)
    {
        latest[job.Collection]=job;
        engine.SaveJob(new(job.Id,job.Collection,job.State,job.Progress,job.Result,job.ErrorCode,
            job.CreatedUtc??DateTimeOffset.UtcNow,job.Total));
        return job;
    }

    public Job Queue(string id)
    {
        lock(gate)
        {
            if(latest.TryGetValue(id,out var current) && current.State is "queued" or "running")
            {
                if(current.State=="running")dirty.Add(id);
                return current;
            }
            var next=new Job(Guid.NewGuid(),id,"queued",CreatedUtc:DateTimeOffset.UtcNow);
            latest[id]=next;
            if(!queue.Writer.TryWrite(id)) next=next with {State="failed",ErrorCode="QueueFull"};
            Save(next);
            return latest[id];
        }
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var watchers=new List<FileSystemWatcher>();
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(5));
        async Task Poll()
        {
            while(await timer.WaitForNextTickAsync(token))
                foreach(var id in engine.Roots.Keys)Queue(id);
        }
        try
        {
            foreach(var group in engine.GetJobs().Where(j=>engine.Roots.ContainsKey(j.Collection)).GroupBy(j=>j.Collection))
            {
                var previous=group.First();
                var restored=new Job(previous.Id,previous.Collection,previous.State,previous.Progress,previous.Result,
                    previous.ErrorCode,previous.CreatedUtc,previous.Total);
                latest[restored.Collection]=restored;
            }
            foreach(var (id,path) in engine.Roots)
            {
                try
                {
                    var watcher=new FileSystemWatcher(path){IncludeSubdirectories=true, NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.FileName|NotifyFilters.DirectoryName};
                    watcher.Created+=(_,_)=>Queue(id);
                    watcher.Changed+=(_,_)=>Queue(id);
                    watcher.Renamed+=(_,_)=>Queue(id);
                    watcher.Deleted+=(_,_)=>Queue(id);
                    watcher.Error+=(_,_)=>Queue(id);
                    watcher.EnableRaisingEvents=true;
                    watchers.Add(watcher);
                }
                catch(Exception ex) when(ex is IOException or ArgumentException or UnauthorizedAccessException) { }
                if(latest.TryGetValue(id,out var previous) && previous.State=="queued")
                    queue.Writer.TryWrite(id);
                else Queue(id);
            }
            var poll=Poll();
            await foreach(var id in queue.Reader.ReadAllAsync(token))
            {
                while(paused) await Task.Delay(250,token);
                await Task.Delay(350,token);
                var job=Save(latest[id] with {State="running",ErrorCode=null});
                try
                {
                    var scan=await engine.Reconcile(id,token,(n,total)=>
                    {
                        var progress=latest[id] with {Progress=n,Total=total};
                        latest[id]=progress;
                        if(n%20==0) engine.SaveJob(new(progress.Id,progress.Collection,progress.State,progress.Progress,
                            progress.Result,progress.ErrorCode,progress.CreatedUtc??DateTimeOffset.UtcNow, progress.Total));
                    });
                    Save(job with {State=scan.Failed>0 || !scan.Complete?"partial":"ready",Progress=scan.Checked,Total=scan.Checked,Result=scan,ErrorCode=scan.Complete?null:"ScanLimitOrTraversalIncomplete"});
                }
                catch(OperationCanceledException) when(token.IsCancellationRequested)
                { Save(job with {State="cancelled",ErrorCode="HostStopping"}); throw; }
                catch(Exception)
                { Save(job with {State="failed",ErrorCode="CollectionScanFailed"}); }
                lock(gate) if(dirty.Remove(id))Queue(id);
            }
            await poll;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        finally {foreach(var w in watchers)w.Dispose();}
    }
}
