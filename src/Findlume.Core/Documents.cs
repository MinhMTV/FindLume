using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Findlume.Core;

public record Collection(string Id, string Root, IndexPolicy? Policy = null);
public record SourceFiles(IReadOnlyList<string> Paths, bool Complete);
public sealed record IndexPolicy(string[] ContentExtensions, long MaxFileBytes, int MaxContentFiles, int MaxCatalogEntries, int MaxDepth)
{
    public static IndexPolicy Default => new([".md", ".txt", ".pdf", ".cs", ".docx", ".pptx", ".xlsx"], 16 * 1024 * 1024, 25_000, 100_000, 32);
    public IndexPolicy Validate()
    {
        if (ContentExtensions is null) throw new ArgumentException("Content extensions are required.");
        var extensions = ContentExtensions.Select(x => x.Trim().ToLowerInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (extensions.Length == 0 || extensions.Any(x => !Sources.Types.Contains(x))) throw new ArgumentException("Choose at least one supported content extension.");
        if (MaxFileBytes is < (1024 * 1024) or > (64L * 1024 * 1024)) throw new ArgumentOutOfRangeException(nameof(MaxFileBytes));
        if (MaxContentFiles is < 100 or > 100_000) throw new ArgumentOutOfRangeException(nameof(MaxContentFiles));
        if (MaxCatalogEntries is < 1_000 or > 500_000) throw new ArgumentOutOfRangeException(nameof(MaxCatalogEntries));
        if (MaxDepth is < 1 or > 48) throw new ArgumentOutOfRangeException(nameof(MaxDepth));
        return this with { ContentExtensions = extensions };
    }
}
public record CatalogItem(string RelativePath, bool IsDirectory, long? Length, DateTimeOffset LastWriteUtc);
public record Section(string Text, string Location);
public interface IContentExtractor
{
    IEnumerable<Section> Read(string extension, byte[] bytes, CancellationToken token);
}
public interface IOcrProvider
{
    Task<IReadOnlyList<Section>> ReadPageAsync(ReadOnlyMemory<byte> image, int page, CancellationToken token);
}

public static class Sources
{
    public const int Limit = 16 * 1024 * 1024;
    public static readonly string[] Types = [".md", ".txt", ".pdf", ".cs", ".docx", ".pptx", ".xlsx"];
    public static bool Allowed(string name) =>
        !name.StartsWith('.') && !new[] { "obj", "bin", "node_modules", "secrets", "private" }
            .Contains(name, StringComparer.OrdinalIgnoreCase) &&
        !name.EndsWith(".key.txt", StringComparison.OrdinalIgnoreCase);

    public static bool Safe(string root, string relative, IReadOnlyCollection<string>? extensions = null)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
            !(extensions ?? Types).Contains(Path.GetExtension(relative).ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)) return false;
        try
        {
            var inputParts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.None);
            if (inputParts.Any(part => part is "" or "." or "..")) return false;
            var basePath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(basePath)) basePath = Path.GetPathRoot(Path.GetFullPath(root))!;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var rootAttributes = File.GetAttributes(basePath);
            if (!rootAttributes.HasFlag(FileAttributes.Directory) || rootAttributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            for (var directory = new DirectoryInfo(basePath).Parent; directory is not null; directory = directory.Parent)
                if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;

            var fullPath = Path.GetFullPath(Path.Combine(basePath, relative));
            var rootPrefix = basePath.EndsWith(Path.DirectorySeparatorChar) ? basePath : basePath + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(rootPrefix, comparison)) return false;

            var path = basePath;
            var parts = Path.GetRelativePath(basePath, fullPath)
                .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                if (!Allowed(part)) return false;
                path = Path.Combine(path, part);
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return false;
            }
            return File.Exists(path) && !Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    public static SourceFiles Files(string root, IndexPolicy policy, CancellationToken token)
    {
        var basePath = Path.GetFullPath(root);
        var rootAttributes = File.GetAttributes(basePath);
        if (!rootAttributes.HasFlag(FileAttributes.Directory) || rootAttributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Collection root is unavailable or uses a reparse point.");
        var pending = new Stack<(string Path, int Depth)>();
        var files = new List<string>(Math.Min(policy.MaxContentFiles, 4096));
        var complete = true;
        pending.Push((basePath, 0));
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(current.Path))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var attributes = File.GetAttributes(entry);
                        var name = Path.GetFileName(entry);
                        if (!Allowed(name) || attributes.HasFlag(FileAttributes.ReparsePoint) ||
                            attributes.HasFlag(FileAttributes.Hidden) || attributes.HasFlag(FileAttributes.System)) continue;

                        if (attributes.HasFlag(FileAttributes.Directory))
                        {
                            if (current.Depth < policy.MaxDepth) pending.Push((entry, current.Depth + 1));
                            else complete = false;
                            continue;
                        }

                        var relative = Path.GetRelativePath(basePath, entry);
                        if (!policy.ContentExtensions.Contains(Path.GetExtension(relative).ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)) continue;
                        files.Add(relative);
                        if (files.Count >= policy.MaxContentFiles)
                        {
                            complete = false;
                            return new SourceFiles(files, complete);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { complete = false; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { complete = false; }
        }
        return new SourceFiles(files, complete);
    }

    public static (IReadOnlyList<CatalogItem> Items, bool Complete) Catalog(string root, CancellationToken token, IndexPolicy policy)
    {
        var items = new List<CatalogItem>();
        var complete = true;
        var basePath = Path.GetFullPath(root);
        var pending = new Stack<(string Path, int Depth)>();
        var attrs = File.GetAttributes(basePath);
        if (!attrs.HasFlag(FileAttributes.Directory) || attrs.HasFlag(FileAttributes.ReparsePoint)) return (items, false);
        pending.Push((basePath, 0));
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(current.Path))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var childAttrs = File.GetAttributes(child);
                        var name = Path.GetFileName(child);
                        if (!Allowed(name) || childAttrs.HasFlag(FileAttributes.ReparsePoint) || childAttrs.HasFlag(FileAttributes.Hidden) || childAttrs.HasFlag(FileAttributes.System)) continue;
                        var isDirectory = childAttrs.HasFlag(FileAttributes.Directory);
                        var relative = Path.GetRelativePath(basePath, child);
                        if (isDirectory)
                        {
                            var info = new DirectoryInfo(child);
                            items.Add(new(relative, true, null, info.LastWriteTimeUtc));
                            if (current.Depth < policy.MaxDepth) pending.Push((child, current.Depth + 1));
                            else complete = false;
                        }
                        else
                        {
                            var info = new FileInfo(child);
                            items.Add(new(relative, false, info.Length, info.LastWriteTimeUtc));
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { complete = false; }
                    if (items.Count >= policy.MaxCatalogEntries) return (items, false);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { complete = false; }
        }
        return (items, complete);
    }

    public static bool SafeCatalogPath(string root, string relative, bool directory)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) return false;
        try
        {
            var parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.None);
            if (parts.Any(p => p is "" or "." or ".." || !Allowed(p))) return false;
            var basePath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rootAttributes = File.GetAttributes(basePath);
            if (!rootAttributes.HasFlag(FileAttributes.Directory) || rootAttributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            for (var parent = new DirectoryInfo(basePath).Parent; parent is not null; parent = parent.Parent)
                if (parent.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            var full = Path.GetFullPath(Path.Combine(basePath, relative));
            var prefix = basePath + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return false;
            var path = basePath;
            FileAttributes attrs = 0;
            for (var i = 0; i < parts.Length; i++)
            {
                path = Path.Combine(path, parts[i]);
                attrs = File.GetAttributes(path);
                if (attrs.HasFlag(FileAttributes.ReparsePoint)) return false;
                if (i < parts.Length - 1 && !attrs.HasFlag(FileAttributes.Directory)) return false;
            }
            return attrs.HasFlag(FileAttributes.Directory) == directory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }
}

public sealed class Extractor : IContentExtractor
{
    public IEnumerable<Section> Read(string extension, byte[] bytes, CancellationToken token)
    {
        if (extension is ".docx" or ".pptx" or ".xlsx")
        {
            foreach (var section in ReadOffice(extension, bytes, token)) yield return section;
            yield break;
        }
        if (extension == ".pdf")
        {
            using var pdf = PdfDocument.Open(bytes);
            if (pdf.NumberOfPages > 300) throw new InvalidDataException("Page limit");
            foreach (var page in pdf.GetPages())
            {
                token.ThrowIfCancellationRequested();
                var text = ContentOrderTextExtractor.GetText(page);
                foreach (var section in Split(text, $"p. {page.Number}")) yield return section;
            }
        }
        else
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false,true), true);
            var text = reader.ReadToEnd();
            if (text.Contains('\0')) throw new InvalidDataException("Binary file");
            foreach (var section in Split(text, null)) { token.ThrowIfCancellationRequested(); yield return section; }
        }
    }

    static IEnumerable<Section> ReadOffice(string extension, byte[] bytes, CancellationToken token)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var textBudget = 8 * 1024 * 1024;
        var visited = 0;
        if (extension == ".docx")
        {
            using var document = WordprocessingDocument.Open(stream, false);
            var body = document.MainDocumentPart?.Document?.Body ?? throw new InvalidDataException("Word document has no body.");
            foreach (var paragraph in body.Descendants<Paragraph>())
            {
                token.ThrowIfCancellationRequested();
                if (++visited > 100_000) throw new InvalidDataException("Office element limit.");
                var text = string.Concat(paragraph.Descendants<Text>().Select(x => x.Text));
                textBudget -= text.Length;
                if (textBudget < 0) throw new InvalidDataException("Office text limit.");
                if (!string.IsNullOrWhiteSpace(text)) yield return new(text, $"P{visited}");
            }
            yield break;
        }

        if (extension == ".pptx")
        {
            using var document = PresentationDocument.Open(stream, false);
            var presentation = document.PresentationPart?.Presentation ?? throw new InvalidDataException("Presentation has no slides.");
            var ids = presentation.SlideIdList?.Elements<DocumentFormat.OpenXml.Presentation.SlideId>().ToArray() ?? [];
            for (var index = 0; index < ids.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                if (++visited > 100_000) throw new InvalidDataException("Office element limit.");
                if (document.PresentationPart!.GetPartById(ids[index].RelationshipId!) is not SlidePart slide) continue;
                var text = string.Join(" ", slide.Slide?.Descendants<DocumentFormat.OpenXml.Drawing.Text>().Select(x => x.Text) ?? []);
                textBudget -= text.Length;
                if (textBudget < 0) throw new InvalidDataException("Office text limit.");
                if (!string.IsNullOrWhiteSpace(text)) yield return new(text, $"Slide {index + 1}");
            }
            yield break;
        }

        using var workbook = SpreadsheetDocument.Open(stream, false);
        var workbookPart = workbook.WorkbookPart ?? throw new InvalidDataException("Workbook has no workbook part.");
        var shared = workbookPart.SharedStringTablePart?.SharedStringTable;
        foreach (var sheet in workbookPart.Workbook?.Sheets?.Elements<DocumentFormat.OpenXml.Spreadsheet.Sheet>() ?? [])
        {
            token.ThrowIfCancellationRequested();
            if (workbookPart.GetPartById(sheet.Id!) is not WorksheetPart worksheet) continue;
            foreach (var row in worksheet.Worksheet?.Descendants<DocumentFormat.OpenXml.Spreadsheet.Row>() ?? [])
            {
                if (++visited > 100_000) throw new InvalidDataException("Office element limit.");
                var values = new List<string>();
                foreach (var cell in row.Elements<DocumentFormat.OpenXml.Spreadsheet.Cell>())
                {
                    var value = cell.CellValue?.Text ?? cell.InlineString?.InnerText ?? "";
                    if (cell.DataType?.Value == DocumentFormat.OpenXml.Spreadsheet.CellValues.SharedString &&
                        int.TryParse(value, out var stringIndex) && shared is not null && stringIndex >= 0 && stringIndex < shared.ChildElements.Count)
                        value = shared.ElementAt(stringIndex).InnerText;
                    if (!string.IsNullOrWhiteSpace(value)) values.Add($"{cell.CellReference?.Value}: {value}");
                }
                var text = string.Join(" | ", values);
                textBudget -= text.Length;
                if (textBudget < 0) throw new InvalidDataException("Office text limit.");
                if (text.Length > 0) yield return new(text, $"{sheet.Name} R{row.RowIndex}");
            }
        }
    }

    static IEnumerable<Section> Split(string text, string? page)
    {
        var buffer = new StringBuilder();
        int start = 1, line = 0;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } value)
        {
            line++;
            if (buffer.Length > 0 && (buffer.Length + value.Length > 950 || value.StartsWith('#')))
            {
                yield return new(buffer.ToString().Trim(), page ?? $"L{start}–{line-1}");
                buffer.Clear();
            }
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (buffer.Length == 0) start = line;
            for (var i = 0; i < value.Length;)
            {
                int n = Math.Min(950, value.Length - i);
                if (char.IsHighSurrogate(value[i+n-1])) n--;
                if (n == 0) throw new InvalidDataException();
                buffer.AppendLine(value.Substring(i,n));
                i += n;
                if (i < value.Length) {
                    yield return new(buffer.ToString().Trim(), page ?? $"L{line}");
                    buffer.Clear();
                }
            }
        }
        if (buffer.Length > 0) yield return new(buffer.ToString().Trim(), page ?? $"L{start}–{line}");
    }
}
