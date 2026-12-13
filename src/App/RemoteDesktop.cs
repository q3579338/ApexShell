using System.Diagnostics;
using System.IO;
using System.Text;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal static class RemoteDesktop
{
    internal static string Configuration(ServerProfile server)
    {
        server.ValidateForConnection();
        if (server.Protocol != ProtocolKind.Rdp) throw new ArgumentException(Ui.T("请选择远程桌面连接。"));
        var lines = new List<string>
        {
            "full address:s:" + server.Endpoint,
            "server port:i:" + server.Port,
            "prompt for credentials:i:0",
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

    public static void Open(ServerProfile server, string directory)
    {
        var content = Configuration(server);
        var folder = Directory.CreateDirectory(Path.Combine(directory, "rdp")).FullName;
        var path = Path.Combine(folder, $"{Guid.NewGuid():N}.rdp");
        try
        {
            File.WriteAllText(path, content, Encoding.Unicode);
            var process = Process.Start(LaunchConfiguration(path)) ?? throw new IOException(Ui.T("无法启动 Windows 远程桌面。"));
            _ = CleanupAsync(process, path);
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

    private static async Task CleanupAsync(Process process, string path)
    {
        using (process)
        {
            try { await process.WaitForExitAsync().ConfigureAwait(false); }
            finally { TryRemove(path); }
        }
    }

    private static void TryRemove(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
