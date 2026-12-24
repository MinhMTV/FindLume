using Findlume.Core;
using Findlume.UI;
using System.Diagnostics;
using System.Windows;
using System.IO;

namespace Findlume.Desktop;

public sealed class DesktopFileActions(Engine engine) : IFileActions
{
    public bool IsSupported => true;
    string Resolve(Hit hit)
    {
        if (!engine.Roots.TryGetValue(hit.Collection, out var root) || !Sources.SafeCatalogPath(root, hit.Path, Directory.Exists(Path.Combine(root, hit.Path))))
            throw new InvalidOperationException("The selected file is no longer available or permitted.");
        return Path.GetFullPath(Path.Combine(root, hit.Path));
    }
    public void Open(Hit hit)
    {
        var path = Resolve(hit);
        var ext = Path.GetExtension(path);
        if (new[] { ".exe", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".lnk", ".scr", ".msi" }.Contains(ext, StringComparer.OrdinalIgnoreCase)) { Reveal(hit); return; }
        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
    }
    public void Reveal(Hit hit)
    {
        var path = Resolve(hit);
        var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        start.ArgumentList.Add("/select,"); start.ArgumentList.Add(path);
        Process.Start(start);
    }
    public void CopyPath(Hit hit) => System.Windows.Clipboard.SetText(Resolve(hit));
}
