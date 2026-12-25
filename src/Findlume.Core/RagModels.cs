namespace Findlume.Core;

public sealed record RagModelOption(string Name, string Quantization, long DownloadBytes, int MinimumRamGiB, int RecommendedVramGiB, string Url)
{
    public string Label => $"{Name} {Quantization} · about {DownloadBytes / 1_000_000_000d:0.0} GB";
}

public static class RagModels
{
    public static readonly RagModelOption Compact = new(
        "Qwen3 4B", "Q4_K_M", 2_500_000_000, 8, 4,
        "https://huggingface.co/Qwen/Qwen3-4B-GGUF/blob/main/Qwen3-4B-Q4_K_M.gguf");

    public static readonly RagModelOption Balanced = new(
        "Qwen3 8B", "Q4_K_M", 5_030_000_000, 16, 7,
        "https://huggingface.co/Qwen/Qwen3-8B-GGUF/blob/main/Qwen3-8B-Q4_K_M.gguf");

    public static readonly RagModelOption[] Options = [Compact, Balanced];

    public static RagModelOption Recommend(ulong systemRamBytes, ulong availableVramBytes)
    {
        var ramGiB = systemRamBytes / (1024UL * 1024 * 1024);
        var vramGiB = availableVramBytes / (1024UL * 1024 * 1024);
        return ramGiB >= (ulong)Balanced.MinimumRamGiB && vramGiB >= (ulong)Balanced.RecommendedVramGiB
            ? Balanced
            : Compact;
    }
}
