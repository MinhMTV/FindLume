using Findlume.Core;

namespace Findlume.UI;

public sealed class DisabledRagAssistant : ILocalRagAssistant
{
    public bool IsConfigured => false;
    public Task<RagReply> AskAsync(string question, CancellationToken token = default) =>
        Task.FromException<RagReply>(new InvalidOperationException("Local answer generation is available only in the Windows desktop host."));
}

public sealed class DisabledRagModelManager : IRagModelManager
{
    public bool IsSupported => false;
    public string ModelDescription => "Local answer generation is available in the Windows desktop app.";
    public string Recommendation => string.Empty;
    public bool SelectModel() => false;
}
