namespace Findlume.Core;

public sealed record RagSource(int Number, string DocumentId, string Collection, string Path, string Locator, string Text);
public sealed record RagEvidence(string Context, RagSource[] Sources);
public sealed record RagReply(string Answer, RagSource[] Sources, bool ExtractiveFallback = false);

public static class RagContext
{
    static readonly System.Text.RegularExpressions.Regex CitationPattern = new(@"\[(\d+)\]", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static RagEvidence Build(Response response, int maxCharacters = 8_000, int maxPerDocument = 2)
    {
        if (maxCharacters is < 500 or > 32_000) throw new ArgumentOutOfRangeException(nameof(maxCharacters));
        if (maxPerDocument is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(maxPerDocument));
        var sources = new List<RagSource>();
        var context = new System.Text.StringBuilder();
        foreach (var hit in response.Results)
        {
            foreach (var passage in hit.Passages.Take(maxPerDocument))
            {
                var heading = $"[{sources.Count + 1}] {hit.Path} ({passage.Location})\n";
                var remaining = maxCharacters - context.Length - heading.Length;
                if (remaining <= 0) return new(context.ToString(), sources.ToArray());
                var text = passage.Text.Length <= remaining ? passage.Text : passage.Text[..remaining];
                context.Append(heading).AppendLine(text).AppendLine();
                sources.Add(new(sources.Count + 1, hit.DocumentId, hit.Collection, hit.Path, passage.Location, text));
                if (context.Length >= maxCharacters) return new(context.ToString(), sources.ToArray());
            }
        }
        return new(context.ToString(), sources.ToArray());
    }

    public static bool HasValidCitations(string answer, int sourceCount)
    {
        if (sourceCount < 1 || string.IsNullOrWhiteSpace(answer)) return false;
        var matches = CitationPattern.Matches(answer);
        return matches.Count > 0 && matches.All(match => int.TryParse(match.Groups[1].Value, out var number) && number >= 1 && number <= sourceCount);
    }

    public static RagReply UseRetrievedExcerpts(RagEvidence evidence, int maxSources = 3)
    {
        if (maxSources is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(maxSources));
        var sources = evidence.Sources.Take(maxSources).ToArray();
        var answer = "The local model did not return an answer with verifiable citations. Here are the matching excerpts:\n\n" +
            string.Join("\n\n", sources.Select(source => $"[{source.Number}] {source.Text}"));
        return new(answer, sources, ExtractiveFallback: true);
    }
}
