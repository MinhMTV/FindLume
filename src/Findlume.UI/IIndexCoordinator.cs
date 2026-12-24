using Findlume.Core;

namespace Findlume.UI;

public interface IIndexCoordinator
{
    IndexJob[] Jobs { get; }
    bool IsPaused { get; }
    IndexJob Queue(string collection);
    void Pause();
    void Resume();
}

public interface IFileActions
{
    bool IsSupported { get; }
    void Open(Hit hit);
    void Reveal(Hit hit);
    void CopyPath(Hit hit);
}

public interface ISourceManager
{
    bool IsSupported { get; }
    Task ManageAsync();
}

public interface ISourceReconfigurator
{
    Task ApplySourcesAsync(IEnumerable<Collection> collections, CancellationToken token = default);
}

public interface ILocalRagAssistant
{
    bool IsConfigured { get; }
    Task<RagReply> AskAsync(string question, CancellationToken token = default);
}

public interface IRagModelManager
{
    bool IsSupported { get; }
    string ModelDescription { get; }
    string Recommendation { get; }
    bool SelectModel();
}
