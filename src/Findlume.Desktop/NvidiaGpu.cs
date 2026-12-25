using System.Diagnostics;
using System.IO;
using System.Globalization;

namespace Findlume.Desktop;

internal sealed record NvidiaGpu(string Name, ulong TotalMemoryBytes, ulong FreeMemoryBytes)
{
    public static NvidiaGpu? Detect()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                ArgumentList = { "--query-gpu=name,memory.total,memory.free", "--format=csv,noheader,nounits" },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (process is null || !process.WaitForExit(3000))
            {
                process?.Kill(entireProcessTree: true);
                return null;
            }
            if (process.ExitCode != 0) return null;
            var fields = process.StandardOutput.ReadToEnd().Trim().Split(',', 3);
            if (fields.Length != 3 || !ulong.TryParse(fields[1].Trim(), CultureInfo.InvariantCulture, out var totalMiB) ||
                !ulong.TryParse(fields[2].Trim(), CultureInfo.InvariantCulture, out var freeMiB)) return null;
            const ulong bytesPerMiB = 1024 * 1024;
            return new(fields[0].Trim(), totalMiB * bytesPerMiB, freeMiB * bytesPerMiB);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return null;
        }
    }
}
