using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal static class RemoteDesktop
{
    private static readonly ConcurrentDictionary<string, byte> ActiveTunnels = new();
    internal static bool HasActiveTunnels => !ActiveTunnels.IsEmpty;

    internal static void RemoveTunnelFilesOnExit()
    {
        foreach (var path in ActiveTunnels.Keys) TryRemove(path);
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
        Launch(directory, Configuration(server), Process.Start, null);

    internal static async Task OpenViaNodeAsync(ServerProfile server, string directory, PortableVault? vault,
        Func<ProcessStartInfo, Process?> start, CancellationToken token)
    {
        var tunnel = await XrayProxy.StartDesktopAsync(server, vault, token);
        try
        {
            token.ThrowIfCancellationRequested();
            Launch(directory, Configuration(server, tunnel.Port), start, tunnel);
        }
        catch { tunnel.Dispose(); throw; }
    }

    private static void Launch(string directory, string content, Func<ProcessStartInfo, Process?> start, IDisposable? tunnel)
    {
        var folder = Directory.CreateDirectory(Path.Combine(directory, "rdp")).FullName;
        var path = Path.Combine(folder, $"{Guid.NewGuid():N}.rdp");
        try
        {
            File.WriteAllText(path, content, Encoding.Unicode);
            var process = start(LaunchConfiguration(path)) ?? throw new IOException(Ui.T("无法启动 Windows 远程桌面。"));
            if (tunnel != null) ActiveTunnels.TryAdd(path, 0);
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
                if (tunnel != null) ActiveTunnels.TryRemove(path, out _);
            }
        }
    }

    private static void TryRemove(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
