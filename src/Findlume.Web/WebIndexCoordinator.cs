using Findlume.Core;
using Findlume.UI;

namespace Findlume.Web;

public sealed class WebIndexCoordinator(Worker worker) : IIndexCoordinator
{
    public bool IsPaused => worker.IsPaused;
    public IndexJob[] Jobs => worker.Jobs.Select(j => new IndexJob(j.Id, j.Collection, j.State, j.Progress, j.Result, j.ErrorCode, j.CreatedUtc ?? DateTimeOffset.UtcNow, j.Total)).ToArray();
    public IndexJob Queue(string collection)
    {
        var job = worker.Queue(collection);
        return new IndexJob(job.Id, job.Collection, job.State, job.Progress, job.Result, job.ErrorCode, job.CreatedUtc ?? DateTimeOffset.UtcNow, job.Total);
    }
    public void Pause() => worker.Pause();
    public void Resume() => worker.Resume();
}

public sealed class WebFileActions : IFileActions
{
    public bool IsSupported => false;
    public void Open(Hit hit) { }
    public void Reveal(Hit hit) { }
    public void CopyPath(Hit hit) { }
}

public sealed class WebSourceManager : ISourceManager
{
    public bool IsSupported => false;
    public Task ManageAsync() => Task.CompletedTask;
}
