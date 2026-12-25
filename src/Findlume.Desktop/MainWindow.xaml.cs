using Microsoft.Extensions.DependencyInjection;
using System.Windows;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;
using System.IO;
using Findlume.UI;

namespace Findlume.Desktop;

public partial class MainWindow : Window
{
    readonly NotifyIcon tray;
    readonly IIndexCoordinator indexer;
    HwndSource? source;
    bool exiting;
    const int HotkeyId = 0x464C;
    const int WmHotkey = 0x0312;
    const uint ModAlt = 0x0001, ModControl = 0x0002, ModShift = 0x0004, ModWin = 0x0008, ModNoRepeat = 0x4000;
    uint activeModifiers, activeKey;
    string shortcut = "Ctrl+Alt+Space";
    readonly string shortcutFile;
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(nint hWnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UnregisterHotKey(nint hWnd, int id);
    public MainWindow(IServiceProvider services, IIndexCoordinator indexer)
    {
        InitializeComponent();
        this.indexer = indexer;
        var testProfile = Environment.GetEnvironmentVariable("FINDLUME_TEST_PROFILE");
        var profile = string.IsNullOrWhiteSpace(testProfile)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Findlume")
            : Path.GetFullPath(testProfile);
        shortcutFile = Path.Combine(profile, "Settings", "hotkey.txt");
        Resources.Add("services", services);
        tray = new NotifyIcon { Text = "Findlume local search", Icon = System.Drawing.SystemIcons.Application, Visible = true };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Findlume", null, (_, _) => ShowWindow());
        menu.Items.Add("Pause indexing", null, (_, _) => indexer.Pause());
        menu.Items.Add("Resume indexing", null, (_, _) => indexer.Resume());
        var autostart = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true, Checked = IsAutostartEnabled() };
        autostart.CheckedChanged += (_, _) => SetAutostart(autostart.Checked);
        menu.Items.Add(autostart);
        menu.Items.Add("Configure global shortcut…", null, (_, _) => ConfigureShortcut());
        menu.Items.Add("Exit", null, async (_, _) => await ExitApplication());
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => ShowWindow();
        Closing += (_, args) => { if (!exiting) { args.Cancel = true; Hide(); } };
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) Hide(); };
        Closed += (_, _) => { tray.Visible = false; tray.Dispose(); };
        SourceInitialized += (_, _) => RegisterQuickSearch();
        Closed += (_, _) => { if (source is not null) UnregisterHotKey(source.Handle, HotkeyId); };
    }
    void RegisterQuickSearch()
    {
        var handle = new WindowInteropHelper(this).Handle;
        source = HwndSource.FromHwnd(handle);
        source?.AddHook(WindowMessage);
        if (File.Exists(shortcutFile)) shortcut = File.ReadAllText(shortcutFile).Trim();
        if (!TryParseShortcut(shortcut, out activeModifiers, out activeKey) || !RegisterHotKey(handle, HotkeyId, activeModifiers | ModNoRepeat, activeKey))
        {
            shortcut = "Ctrl+Alt+Space";
            TryParseShortcut(shortcut, out activeModifiers, out activeKey);
            if (!RegisterHotKey(handle, HotkeyId, activeModifiers | ModNoRepeat, activeKey))
                System.Windows.MessageBox.Show("The global shortcut Ctrl+Alt+Space is already in use. Open Findlume from the system tray instead.", "Findlume shortcut unavailable", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
    nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam.ToInt32() == HotkeyId) { ShowWindow(); handled = true; }
        return 0;
    }
    void ShowWindow() { Show(); WindowState = WindowState.Normal; Activate(); }
    public void ActivateFromExternal() { ShowWindow(); Topmost = true; Topmost = false; }
    void ConfigureShortcut()
    {
        using var form = new Form { Text = "Findlume global shortcut", Width = 390, Height = 155, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen, MaximizeBox = false, MinimizeBox = false };
        var label = new System.Windows.Forms.Label { Left = 14, Top = 14, Width = 345, Text = "Enter a shortcut such as Ctrl+Alt+Space or Ctrl+Shift+F8:" };
        var input = new System.Windows.Forms.TextBox { Left = 14, Top = 42, Width = 345, Text = shortcut };
        var save = new System.Windows.Forms.Button { Left = 202, Top = 78, Width = 75, Text = "Save", DialogResult = System.Windows.Forms.DialogResult.OK };
        var cancel = new System.Windows.Forms.Button { Left = 284, Top = 78, Width = 75, Text = "Cancel", DialogResult = System.Windows.Forms.DialogResult.Cancel };
        form.Controls.AddRange([label, input, save, cancel]); form.AcceptButton = save; form.CancelButton = cancel;
        if (form.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        var requested = input.Text.Trim();
        if (!TryParseShortcut(requested, out var modifiers, out var key))
        {
            System.Windows.MessageBox.Show("Use one key with at least one modifier: Ctrl, Alt, Shift or Win. Example: Ctrl+Alt+Space.", "Invalid shortcut", MessageBoxButton.OK, MessageBoxImage.Information); return;
        }
        var handle = new WindowInteropHelper(this).Handle;
        UnregisterHotKey(handle, HotkeyId);
        if (!RegisterHotKey(handle, HotkeyId, modifiers | ModNoRepeat, key))
        {
            RegisterHotKey(handle, HotkeyId, activeModifiers | ModNoRepeat, activeKey);
            System.Windows.MessageBox.Show("Windows could not register that shortcut because another application is using it.", "Shortcut unavailable", MessageBoxButton.OK, MessageBoxImage.Information); return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutFile)!);
        File.WriteAllText(shortcutFile, requested);
        shortcut = requested; activeModifiers = modifiers; activeKey = key;
    }
    static bool TryParseShortcut(string value, out uint modifiers, out uint key)
    {
        modifiers = 0; key = 0;
        var parts = value.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        foreach (var part in parts[..^1])
            switch (part.ToLowerInvariant())
            {
                case "ctrl": case "control": modifiers |= ModControl; break;
                case "alt": modifiers |= ModAlt; break;
                case "shift": modifiers |= ModShift; break;
                case "win": case "windows": modifiers |= ModWin; break;
                default: return false;
            }
        if (parts[..^1].Distinct(StringComparer.OrdinalIgnoreCase).Count() != parts.Length - 1) return false;
        if (!Enum.TryParse<Keys>(parts[^1], true, out var parsed) || parsed == Keys.None || (parsed & Keys.KeyCode) is Keys.ControlKey or Keys.Menu or Keys.ShiftKey or Keys.LWin or Keys.RWin) return false;
        key = (uint)(parsed & Keys.KeyCode);
        return key != 0 && modifiers != 0;
    }
    static bool IsAutostartEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run", false);
        var configured = key?.GetValue("Findlume") as string;
        return string.Equals(configured, $"\"{Environment.ProcessPath}\"", StringComparison.OrdinalIgnoreCase);
    }
    static void SetAutostart(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run", true);
        if (enabled) key.SetValue("Findlume", $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue("Findlume", false);
    }
    async Task ExitApplication()
    {
        exiting = true;
        tray.Visible = false;
        await ((App)System.Windows.Application.Current).ExitAsync();
    }
}
