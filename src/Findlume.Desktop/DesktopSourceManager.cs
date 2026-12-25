using Findlume.Core;
using Findlume.UI;
using Microsoft.Win32;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Findlume.Desktop;

public sealed class DesktopSourceManager(Engine engine, ISourceReconfigurator reconfigurator) : ISourceManager
{
    readonly string settingsFile = Path.Combine(
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FINDLUME_TEST_PROFILE"))
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Findlume")
            : Path.GetFullPath(Environment.GetEnvironmentVariable("FINDLUME_TEST_PROFILE")!),
        "Settings", "desktop-roots.txt");
    readonly string profile = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FINDLUME_TEST_PROFILE"))
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Findlume")
        : Path.GetFullPath(Environment.GetEnvironmentVariable("FINDLUME_TEST_PROFILE")!);

    public bool IsSupported => true;

    public async Task ManageAsync()
    {
        var roots = File.Exists(settingsFile)
            ? File.ReadAllLines(settingsFile).Where(x => !string.IsNullOrWhiteSpace(x)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : engine.Roots.Values.ToList();
        var oldPolicy = DesktopSettings.ReadPolicy(profile);
        var newPolicy = oldPolicy;
        var policyChanged = false;
        using var form = new Form { Text = "Findlume folders", Width = 650, Height = 410, StartPosition = FormStartPosition.CenterScreen, MinimumSize = new(520, 330) };
        var label = new Label { Left = 14, Top = 14, Width = 600, Height = 36, Text = "Select folders to add or remove from the live index." };
        var list = new ListBox { Left = 14, Top = 55, Width = 600, Height = 250, SelectionMode = SelectionMode.MultiExtended, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
        list.Items.AddRange(roots.Cast<object>().ToArray());
        var add = new Button { Left = 14, Top = 320, Width = 125, Text = "Add folders…", Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        var remove = new Button { Left = 145, Top = 320, Width = 125, Text = "Remove selected", Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        var options = new Button { Left = 276, Top = 320, Width = 155, Text = "Content and limits…", Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        var save = new Button { Left = 458, Top = 320, Width = 75, Text = "Save", DialogResult = System.Windows.Forms.DialogResult.OK, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
        var cancel = new Button { Left = 539, Top = 320, Width = 75, Text = "Cancel", DialogResult = System.Windows.Forms.DialogResult.Cancel, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
        add.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = "Add folders to the Findlume index", Multiselect = true };
            if (picker.ShowDialog() != true) return;
            foreach (var path in picker.FolderNames.Select(Path.GetFullPath))
            {
                var appData = Path.GetDirectoryName(Path.GetDirectoryName(settingsFile)!)!;
                var relative = Path.GetRelativePath(path, appData);
                if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar))
                {
                    System.Windows.Forms.MessageBox.Show(form, "Findlume's private profile folder cannot be indexed as a source.", "Findlume folders", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    continue;
                }
                if (!list.Items.Cast<string>().Contains(path, StringComparer.OrdinalIgnoreCase)) list.Items.Add(path);
            }
        };
        remove.Click += (_, _) =>
        {
            var selected = list.SelectedItems.Cast<object>().ToArray();
            foreach (var item in selected) list.Items.Remove(item);
        };
        options.Click += (_, _) =>
        {
            var edited = EditPolicy(form, newPolicy);
            if (edited is null) return;
            newPolicy = edited;
            policyChanged = !SamePolicy(oldPolicy, newPolicy);
        };
        form.Controls.AddRange([label, list, add, remove, options, save, cancel]); form.AcceptButton = save; form.CancelButton = cancel;
        if (form.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        var updated = list.Items.Cast<string>().ToArray();
        var rootsChanged = !updated.SequenceEqual(roots, StringComparer.OrdinalIgnoreCase);
        if (!rootsChanged && !policyChanged) return;
        if (rootsChanged && updated.Length == 0)
        {
            System.Windows.Forms.MessageBox.Show(form, "Keep at least one folder configured. This avoids an accidental empty desktop profile.", "Findlume folders", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var nextCollections = updated.Select(root => new Collection(SourceId(root), root, newPolicy)).ToArray();
        try
        {
            await reconfigurator.ApplySourcesAsync(nextCollections);
            if (rootsChanged)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(settingsFile)!);
                File.WriteAllLines(settingsFile, updated, new UTF8Encoding(false));
            }
            if (policyChanged) DesktopSettings.WritePolicy(profile, newPolicy);
            System.Windows.Forms.MessageBox.Show(form, "Source changes are active. New or updated folders are queued for indexing now.", "Findlume folders", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            System.Windows.Forms.MessageBox.Show(form, $"The source changes could not be applied: {ex.Message}", "Findlume folders", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    static IndexPolicy? EditPolicy(IWin32Window owner, IndexPolicy current)
    {
        using var form = new Form { Text = "Findlume indexing limits", Width = 520, Height = 430, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
        var typesLabel = new Label { Left = 14, Top = 12, Width = 450, Text = "Extract content from these supported types (filenames are always catalogued):" };
        var types = new CheckedListBox { Left = 14, Top = 38, Width = 200, Height = 100, CheckOnClick = true };
        foreach (var ext in Sources.Types) types.Items.Add(ext, current.ContentExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase));
        var size = NumberBox(1, 64, (decimal)Math.Ceiling(current.MaxFileBytes / (1024d * 1024d)), 1, 237);
        var files = NumberBox(100, 100_000, current.MaxContentFiles, 100, 275);
        var entries = NumberBox(1_000, 500_000, current.MaxCatalogEntries, 1_000, 313);
        var depth = NumberBox(1, 48, current.MaxDepth, 1, 351);
        var labels = new Control[]
        {
            new Label { Left = 230, Top = 239, Width = 265, Text = "Maximum file size (MiB)" },
            new Label { Left = 230, Top = 277, Width = 265, Text = "Maximum content files per scan" },
            new Label { Left = 230, Top = 315, Width = 265, Text = "Maximum metadata entries per source" },
            new Label { Left = 230, Top = 353, Width = 265, Text = "Maximum folder depth" }
        };
        var note = new Label { Left = 14, Top = 150, Width = 480, Height = 78, Text = "These limits bound file reads and scan scope; they are not hard CPU or memory guarantees. A source at a count/depth cap stays marked partial; Findlume keeps prior index rows instead of pruning unseen files. Increase limits only when the machine and index size allow it." };
        var save = new Button { Left = 340, Top = 378, Width = 75, Text = "Save" };
        var cancel = new Button { Left = 421, Top = 378, Width = 75, Text = "Cancel", DialogResult = System.Windows.Forms.DialogResult.Cancel };
        form.Controls.AddRange([typesLabel, types, note, .. labels, size, files, entries, depth, save, cancel]);
        form.CancelButton = cancel;
        save.Click += (_, _) =>
        {
            var selected = types.CheckedItems.Cast<string>().ToArray();
            if (selected.Length == 0)
            {
                System.Windows.Forms.MessageBox.Show(form, "Choose at least one content type.", "Findlume indexing limits", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            form.Tag = new IndexPolicy(selected, (long)size.Value * 1024 * 1024, decimal.ToInt32(files.Value), decimal.ToInt32(entries.Value), decimal.ToInt32(depth.Value)).Validate();
            form.DialogResult = System.Windows.Forms.DialogResult.OK;
            form.Close();
        };
        form.AcceptButton = save;
        return form.ShowDialog(owner) == System.Windows.Forms.DialogResult.OK ? (IndexPolicy?)form.Tag : null;
    }

    static NumericUpDown NumberBox(decimal min, decimal max, decimal value, decimal increment, int top) => new()
    {
        Left = 300, Top = top, Width = 195, Minimum = min, Maximum = max,
        Value = Math.Clamp(value, min, max), Increment = increment
    };

    static bool SamePolicy(IndexPolicy left, IndexPolicy right) => left.MaxFileBytes == right.MaxFileBytes &&
        left.MaxContentFiles == right.MaxContentFiles && left.MaxCatalogEntries == right.MaxCatalogEntries &&
        left.MaxDepth == right.MaxDepth && left.ContentExtensions.Order(StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(right.ContentExtensions.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

    static string SourceId(string root) => "source-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
        root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant())))[..12].ToLowerInvariant();
}
