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
            server.Forwards?.Length > 0 || server.Host.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(server.Username) || server.Username.Any(char.IsControl))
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

    // Paths come from the installation, never from a profile, backup, renderer or PATH.
    internal sealed record DesktopClient(string Path, bool Bundled, bool PrivateLibraries = false);

    internal static DesktopClient? FindDesktopClient(string platform, string root, Func<string, bool> executable)
    {
        var linux = platform == "linux";
        if (!linux && platform != "osx") return null;
        var packaged = Path.Combine(root, "freerdp", linux ? "xfreerdp3" : "sdl-freerdp");
        if (executable(packaged)) return new(packaged, true, linux);
        string[] system = linux
            ? ["/usr/bin/sdl-freerdp3", "/usr/bin/xfreerdp3", "/usr/bin/sdl-freerdp", "/usr/bin/xfreerdp"]
            : ["/opt/homebrew/bin/sdl-freerdp", "/usr/local/bin/sdl-freerdp",
               "/opt/homebrew/bin/xfreerdp3", "/usr/local/bin/xfreerdp3"];
        return system.FirstOrDefault(executable) is string path ? new(path, false) : null;
    }

    private static bool Executable(string file)
    {
        try
        {
            return !OperatingSystem.IsWindows() && File.Exists(file) &&
                (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static DesktopClient? CurrentDesktopClient() => FindDesktopClient(
        OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "osx" : "",
        AppContext.BaseDirectory, Executable);

    public static object DesktopClientInfo()
    {
        var client = CurrentDesktopClient();
        return new { available = client != null, bundled = client?.Bundled == true };
    }

    internal static ProcessStartInfo ClientStartInfo(string path, bool privateLibraries = false)
    {
        var info = new ProcessStartInfo(path) {
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false, true),
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)!
        };
        if (privateLibraries)
            info.Environment["LD_LIBRARY_PATH"] = info.WorkingDirectory;
        info.ArgumentList.Add("/args-from:stdin");
        return info;
    }

    // Recent Debian and Ubuntu switched to an unsuffixed binary. Avoid passing
    // credentials to an unrelated or older system client with the same name.
    private static async Task CheckSystemVersionAsync(string path, CancellationToken token)
    {
        using var process = new Process { StartInfo = ClientStartInfo(path) };
        process.StartInfo.ArgumentList.Clear();
        process.StartInfo.ArgumentList.Add("/version");
        try
        {
            if (!process.Start()) throw new IOException();
            process.StandardInput.Close();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(limit.Token);
                var error = process.StandardError.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                if (System.Text.RegularExpressions.Regex.IsMatch(await output + " " + await error,
                        @"(?i)\bFreeRDP version (?:\[[^\]\r\n]+\] )?3\.")) return;
            }
            finally { if (!process.HasExited) process.Kill(); }
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception ||
            e is OperationCanceledException && !token.IsCancellationRequested) { }
        throw new InvalidOperationException("未找到 FreeRDP 3。可双击连接，使用默认的远程桌面客户端。");
    }

    public async Task<object> OpenDesktopClientAsync(JsonElement args, bool saved, CancellationToken token)
    {
        if (!Flag(args, "confirmed") || Text(args, "expectedVersion") == null)
            throw new InvalidOperationException("请核对并确认远程桌面连接。");
        var client = CurrentDesktopClient()
            ?? throw new InvalidOperationException("未找到 FreeRDP 3。可双击连接，使用默认的远程桌面客户端。");
        if (!client.Bundled) await CheckSystemVersionAsync(client.Path, token);
        CheckConnectionVersion(args);
        var server = Workspace.Servers.Single(s => s.Id == Id(args, "serverId"));
        var lines = DesktopInput(server, saved ? Credentials.Read(server) : Text(args, "password"));
        await LaunchDesktopAsync(ClientStartInfo(client.Path, client.PrivateLibraries), lines, token);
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
