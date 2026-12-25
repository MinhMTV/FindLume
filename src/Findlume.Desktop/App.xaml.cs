using Findlume.Core;
using Findlume.UI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.IO;
using MessageBox = System.Windows.MessageBox;

namespace Findlume.Desktop;

public partial class App : System.Windows.Application
{
    Mutex? instanceMutex;
    EventWaitHandle? activationEvent;
    CancellationTokenSource? activationStop;
    IHost? host;
    MainWindow? window;
    bool activationRequested;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var identity = Environment.UserDomainName + "\\" + Environment.UserName;
        var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..20];
        var instanceName = "Local\\Findlume-" + suffix;
        instanceMutex = new Mutex(true, instanceName, out var first);
        if (!first)
        {
            SignalExistingInstance(instanceName + "-Activate");
            Shutdown();
            return;
        }
        activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + "-Activate");
        activationStop = new CancellationTokenSource();
        _ = Task.Run(() => WaitForActivation(activationEvent, activationStop.Token));

        try
        {
            var testProfile = Environment.GetEnvironmentVariable("FINDLUME_TEST_PROFILE");
            var data = string.IsNullOrWhiteSpace(testProfile)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Findlume")
                : Path.GetFullPath(testProfile);
            Directory.CreateDirectory(data);
            Directory.CreateDirectory(Path.Combine(data, "Data"));
            Directory.CreateDirectory(Path.Combine(data, "Models"));
            var settingsPath = Path.Combine(data, "Settings", "desktop-roots.txt");
            var legacySettingsPath = Path.Combine(data, "Settings", "desktop-root.txt");
            var legacyRoot = File.Exists(legacySettingsPath) ? Path.GetFullPath(File.ReadAllText(legacySettingsPath).Trim()) : null;
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            var roots = File.Exists(settingsPath)
                ? File.ReadAllLines(settingsPath).Select(x => x.Trim()).Where(x => x.Length != 0).ToList()
                : File.Exists(legacySettingsPath) ? [File.ReadAllText(legacySettingsPath).Trim()] : [];
            roots = roots.Where(x => x.Length != 0).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (roots.Count == 0)
            {
                var picker = new OpenFolderDialog { Title = "Choose folders for the first Findlume index", Multiselect = true };
                if (picker.ShowDialog() != true) { Shutdown(); return; }
                roots = picker.FolderNames.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var root in roots)
                {
                    var relative = Path.GetRelativePath(root, data);
                    if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar))
                    {
                        MessageBox.Show("Choose folders that do not contain Findlume's private application data.", "Findlume", MessageBoxButton.OK, MessageBoxImage.Warning);
                        Shutdown(); return;
                    }
                }
                File.WriteAllLines(settingsPath, roots, new UTF8Encoding(false));
            }
            else if (!File.Exists(settingsPath)) File.WriteAllLines(settingsPath, roots, new UTF8Encoding(false));

            var selectedRoots = roots.ToArray();
            var indexPolicy = DesktopSettings.ReadPolicy(data);
            DesktopSettings.WritePolicy(data, indexPolicy);
            host = Host.CreateDefaultBuilder()
                .ConfigureServices(services =>
                {
                    IEmbeddingProvider? model = null;
                    var modelPath = Path.Combine(data, "Models");
                    if (File.Exists(Path.Combine(modelPath, "model.onnx"))) model = new E5(modelPath);
                    var collections = selectedRoots.Select(root => new Collection(
                        legacyRoot is not null && string.Equals(root, legacyRoot, StringComparison.OrdinalIgnoreCase) ? "selected" : SourceId(root), root, indexPolicy)).ToArray();
                    var engine = new Engine(Path.Combine(data, "Data", "findlume.db"), collections, model);
                    services.AddSingleton(engine);
                    services.AddSingleton<IIndexCoordinator, DesktopIndexCoordinator>();
                    services.AddSingleton<ISourceReconfigurator>(sp => (ISourceReconfigurator)sp.GetRequiredService<IIndexCoordinator>());
                    services.AddHostedService<DesktopIndexCoordinator>(sp => (DesktopIndexCoordinator)sp.GetRequiredService<IIndexCoordinator>());
                    services.AddSingleton<IFileActions, DesktopFileActions>();
                    services.AddSingleton<ISourceManager, DesktopSourceManager>();
                    services.AddSingleton<ILocalRagAssistant>(_ => new LocalRagAssistant(engine, data));
                    services.AddSingleton<IRagModelManager>(_ => new DesktopRagModelManager(data));
                    services.AddSingleton<MainWindow>();
                    services.AddWpfBlazorWebView();
                }).Build();
            await host.StartAsync();
            window = host.Services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();
            if (activationRequested) window.ActivateFromExternal();
        }
        catch (Exception ex)
        {
            var diagnostics = Environment.GetEnvironmentVariable("FINDLUME_STARTUP_DIAGNOSTICS");
            if (!string.IsNullOrWhiteSpace(diagnostics)) File.WriteAllText(diagnostics, ex.ToString(), new UTF8Encoding(false));
            MessageBox.Show($"Findlume could not start. {ex.Message}", "Findlume startup error", MessageBoxButton.OK, MessageBoxImage.Error);
            await StopAsync();
        }
    }

    async Task StopAsync()
    {
        activationStop?.Cancel();
        activationStop?.Dispose(); activationStop = null;
        activationEvent?.Dispose(); activationEvent = null;
        if (host is not null) { await host.StopAsync(); host.Dispose(); host = null; }
        instanceMutex?.ReleaseMutex(); instanceMutex?.Dispose(); instanceMutex = null;
        Shutdown();
    }

    public async Task ExitAsync() => await StopAsync();

    static string SourceId(string root) => "source-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant())))[..12].ToLowerInvariant();

    void SignalExistingInstance(string name)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try { using var signal = EventWaitHandle.OpenExisting(name); signal.Set(); return; }
            catch (WaitHandleCannotBeOpenedException) { Thread.Sleep(50); }
            catch (UnauthorizedAccessException) { return; }
        }
    }

    void WaitForActivation(EventWaitHandle? signal, CancellationToken token)
    {
        if (signal is null) return;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (!signal.WaitOne(500)) continue;
                Dispatcher.BeginInvoke(() =>
                {
                    if (window is null) activationRequested = true;
                    else window.ActivateFromExternal();
                });
            }
            catch (ObjectDisposedException) { return; }
        }
    }
}
