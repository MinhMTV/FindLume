using Findlume.Core;
using System.IO;
using System.Text.Json;

namespace Findlume.Desktop;

public static class DesktopSettings
{
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public static string PolicyPath(string profile) => Path.Combine(profile, "Settings", "index-policy.json");
    public static string RagModelPath(string profile) => Path.Combine(profile, "Settings", "rag-model.txt");
    public static IndexPolicy ReadPolicy(string profile)
    {
        var path = PolicyPath(profile);
        if (!File.Exists(path)) return IndexPolicy.Default;
        try { return (JsonSerializer.Deserialize<IndexPolicy>(File.ReadAllText(path), JsonOptions) ?? IndexPolicy.Default).Validate(); }
        catch (Exception ex) when (ex is JsonException or IOException or ArgumentException or NullReferenceException) { return IndexPolicy.Default; }
    }
    public static void WritePolicy(string profile, IndexPolicy policy)
    {
        policy = policy.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(PolicyPath(profile))!);
        File.WriteAllText(PolicyPath(profile), JsonSerializer.Serialize(policy, JsonOptions));
    }
    public static string? ReadRagModel(string profile)
    {
        var path = RagModelPath(profile);
        if (!File.Exists(path)) return null;
        try { var model = File.ReadAllText(path).Trim(); return model.Length == 0 ? null : Path.GetFullPath(model); }
        catch (IOException) { return null; }
    }
    public static void WriteRagModel(string profile, string model)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RagModelPath(profile))!);
        File.WriteAllText(RagModelPath(profile), Path.GetFullPath(model));
    }
}
