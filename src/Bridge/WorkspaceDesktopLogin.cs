using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class WorkspaceHost
{
    // Explicit opt-in for a direct connection. No account or password is passed on the
    // command line, serialized into an .rdp file, or sent to the renderer.
    internal static string[] DesktopInput(ServerProfile server, string? password)
    {
        server.ValidateForConnection();
        if (server.Protocol != ProtocolKind.Rdp || server.Route is { Kind: not RouteKind.Direct } ||
            server.Forwards?.Length > 0 || server.Host.Any(char.IsControl) || string.IsNullOrWhiteSpace(server.Username))
            throw new ArgumentException("请选择已设置用户名的直连远程桌面。");
        if (string.IsNullOrEmpty(password) || password.Any(char.IsControl))
            throw new ArgumentException("请先在工作区为这条连接保存有效密码。");
        var display = server.RdpDisplay ?? new();
        var lines = new List<string> { "/v:" + server.Endpoint, "/u:" + server.Username, "/cert:deny" };
        if (display.FullScreen) lines.Add("/f");
        else if (display.Width != null) lines.Add($"/size:{display.Width}x{display.Height}");
        lines.Add("/p:" + password);
        if (lines.Any(line => Encoding.UTF8.GetByteCount(line) > 1023))
            throw new ArgumentException("登录信息过长，请使用默认客户端。");
        return [.. lines];
    }

    internal static ProcessStartInfo ClientStartInfo(string path)
    {
        var info = new ProcessStartInfo(path) {
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false, true),
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)!
        };
        info.ArgumentList.Add("/args-from:stdin");
        return info;
    }

    public async Task<object> OpenSavedDesktopAsync(JsonElement args, CancellationToken token)
    {
        if (!Flag(args, "confirmed") || Text(args, "expectedVersion") == null)
            throw new InvalidOperationException("请核对并确认远程桌面连接。");
        CheckConnectionVersion(args);
        var server = Workspace.Servers.Single(s => s.Id == Id(args, "serverId"));
        string[] candidates = OperatingSystem.IsLinux()
            ? ["/usr/bin/sdl-freerdp3", "/usr/bin/xfreerdp3", "/usr/bin/sdl-freerdp"]
            : OperatingSystem.IsMacOS()
            ? ["/opt/homebrew/bin/sdl-freerdp", "/usr/local/bin/sdl-freerdp",
               "/opt/homebrew/bin/xfreerdp3", "/usr/local/bin/xfreerdp3"]
            : [];
        var client = candidates.FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("未找到 FreeRDP 3。可双击连接，使用默认的远程桌面客户端。");
        var lines = DesktopInput(server, Credentials.Read(server));
        await LaunchDesktopAsync(ClientStartInfo(client), lines, token);
        return new { started = true };
    }

    // The client may outlive the IPC request. Keep both streams drained and independent
    // of the JSON protocol, and never forward diagnostic output to the renderer.
    private static async Task<int> ObserveClientAsync(Process process)
    {
        using (process)
        {
            try
            {
                await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null),
                    process.StandardError.BaseStream.CopyToAsync(Stream.Null), process.WaitForExitAsync());
                return process.ExitCode;
            }
            catch { return -1; }
        }
    }

    internal static async Task LaunchDesktopAsync(ProcessStartInfo info, string[] lines, CancellationToken token)
    {
        try
        {
            var process = Process.Start(info) ?? throw new IOException();
            var done = ObserveClientAsync(process);
            using (var input = process.StandardInput)
            {
                input.NewLine = "\n";
                foreach (var line in lines) await input.WriteLineAsync(line.AsMemory(), token);
            }
            var completed = await Task.WhenAny(done, Task.Delay(900, token));
            token.ThrowIfCancellationRequested();
            if (completed == done && await done != 0) throw new IOException();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new InvalidOperationException("无法启动远程桌面，请检查 FreeRDP 版本、证书和登录设置。");
        }
    }
}
