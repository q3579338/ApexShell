using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal static class RemoteDesktop
{
    private static readonly ConcurrentDictionary<string, bool> LaunchFiles = new();
    internal static bool HasActiveTunnels => LaunchFiles.Any(file => file.Value);

    internal static void RemoveLaunchFilesOnExit()
    {
        foreach (var path in LaunchFiles.Keys) TryRemove(path);
    }

    internal static string Configuration(ServerProfile server, int? localPort = null)
    {
        server.ValidateForConnection();
        if (server.Protocol != ProtocolKind.Rdp) throw new ArgumentException(Ui.T("请选择远程桌面连接。"));
        bool viaNode = server.Route?.Kind == RouteKind.Vless;
        if (viaNode != localPort.HasValue || localPort is < 1 or > 65535)
            throw new ArgumentException(Ui.T("远程桌面代理端口不可用。"));
        var lines = new List<string>
        {
            "full address:s:" + (viaNode ? $"127.0.0.1:{localPort}" : server.Endpoint),
            "server port:i:" + (localPort ?? server.Port),
            // Distinct destinations share the loopback name. Do not reuse credentials for it.
            viaNode ? "prompt for credentials:i:1" : "prompt for credentials:i:0",
            "authentication level:i:2",
            server.RdpDisplay?.FullScreen == true ? "screen mode id:i:2" : "screen mode id:i:1",
            "smart sizing:i:1",
            "redirectclipboard:i:1"
        };
        if (server.RdpDisplay is { Width: int width, Height: int height })
        {
            lines.Add($"desktopwidth:i:{width}");
            lines.Add($"desktopheight:i:{height}");
            lines.Add("dynamic resolution:i:0");
        }
        if (server.Username.Length > 0) lines.Add("username:s:" + server.Username);
        return string.Join("\r\n", lines) + "\r\n";
    }

    public static void Open(ServerProfile server, string directory) =>
        Open(server, directory, Process.Start);

    internal static void Open(ServerProfile server, string directory, Func<ProcessStartInfo, Process?> start) =>
        Launch(directory, server.Name, Configuration(server), start, null);

    internal static async Task OpenViaNodeAsync(ServerProfile server, string directory, PortableVault? vault,
        Func<ProcessStartInfo, Process?> start, CancellationToken token)
    {
        var tunnel = await XrayProxy.StartDesktopAsync(server, vault, token);
        try
        {
            token.ThrowIfCancellationRequested();
            Launch(directory, server.Name, Configuration(server, tunnel.Port), start, tunnel);
        }
        catch { tunnel.Dispose(); throw; }
    }

    // mstsc uses the file stem in its title. Keep uniqueness in the parent directory.
    internal static string DesktopFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var stem = new StringBuilder();
        foreach (var rune in name.Trim().EnumerateRunes())
        {
            if (stem.Length + rune.Utf16SequenceLength > 80) break;
            if (Rune.IsControl(rune) || rune.IsBmp && invalid.Contains((char)rune.Value))
                stem.Append('_');
            else if (Rune.GetUnicodeCategory(rune) != System.Globalization.UnicodeCategory.Format)
                stem.Append(rune.ToString());
        }
        var title = stem.ToString().Trim(' ', '.');
        if (title.EndsWith(".rdp", StringComparison.OrdinalIgnoreCase)) title = title[..^4].TrimEnd(' ', '.');
        if (title.Length == 0) title = "ApexShell";
        try { return RemoteFiles.LocalChild("", title + ".rdp"); }
        catch (IOException) { return "_" + title + ".rdp"; } // Windows device name
    }

    private static void Launch(string directory, string name, string content, Func<ProcessStartInfo, Process?> start, IDisposable? tunnel)
    {
        var folder = Path.Combine(directory, "rdp", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, DesktopFileName(name));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(path, content, Encoding.Unicode);
            var process = start(LaunchConfiguration(path)) ?? throw new IOException(Ui.T("无法启动 Windows 远程桌面。"));
            LaunchFiles.TryAdd(path, tunnel != null);
            _ = CleanupAsync(process, path, tunnel);
        }
        catch
        {
            TryRemove(path);
            throw;
        }
    }

    internal static ProcessStartInfo LaunchConfiguration(string path) => new(Path.Combine(Environment.SystemDirectory, "mstsc.exe"))
    {
        UseShellExecute = false,
        ArgumentList = { path }
    };

    private static async Task CleanupAsync(Process process, string path, IDisposable? tunnel)
    {
        using (tunnel)
        using (process)
        {
            try { await process.WaitForExitAsync().ConfigureAwait(false); }
            finally
            {
                TryRemove(path);
            }
        }
    }

    private static void TryRemove(string path)
    {
        LaunchFiles.TryRemove(path, out _);
        try
        {
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
