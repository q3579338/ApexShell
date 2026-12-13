using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

// The desktop parent owns stdin/stdout. No local HTTP server or listening port.
internal static class Program
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);
    private static readonly object OutputLock = new();
    private static void Emit(object message)
    {
        var line = JsonSerializer.Serialize(message, Wire);
        lock (OutputLock) Console.WriteLine(line);
    }

    private static object DesktopFile(WorkspaceHost workspace, JsonElement args)
    {
        var id = args.GetProperty("serverId").GetGuid();
        var server = workspace.Workspace.Servers.FirstOrDefault(s => s.Id == id && s.Protocol == ProtocolKind.Rdp)
            ?? throw new ArgumentException("请选择已保存的 RDP 连接。");
        server.ValidateForConnection();
        if (server.Route is { Kind: not RouteKind.Direct } || server.RequiresProxy || server.Host.Any(char.IsControl) || server.Username.Any(char.IsControl))
            throw new InvalidOperationException("当前桌面客户端仅支持 RDP 直连，未启用此连接的代理。");
        var settings = server.RdpDisplay ?? new();
        // Do not put a password in a file, URI, environment variable, or process argument.
        var lines = new List<string> { "full address:s:" + server.Endpoint, "server port:i:" + server.Port,
            "authentication level:i:2", "prompt for credentials:i:1", "redirectdrives:i:0",
            settings.FullScreen ? "screen mode id:i:2" : "screen mode id:i:1" };
        if (!string.IsNullOrWhiteSpace(server.Username)) lines.Add("username:s:" + server.Username);
        if (settings.Width != null && settings.Height != null)
        {
            lines.Add("desktopwidth:i:" + settings.Width);
            lines.Add("desktopheight:i:" + settings.Height);
        }
        return new { content = string.Join("\r\n", lines) + "\r\n" };
    }

    private static async Task<int> Main(string[] args)
    {
        if (args is not [string root] || !Path.IsPathFullyQualified(root)) return 2;
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Directory.CreateDirectory(root);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var stop = new CancellationTokenSource();
        using var workspace = new WorkspaceHost(root);
        using var sessions = new SessionHost(workspace, Emit);
        var inFlight = new ConcurrentDictionary<long, Task>();

        async Task Dispatch(long id, string method, JsonElement fields)
        {
            try
            {
                object? result;
                if (method.StartsWith("session.", StringComparison.Ordinal) || method.StartsWith("sftp.", StringComparison.Ordinal))
                    result = await sessions.HandleAsync(method, fields, stop.Token);
                else if (method == "rdp.file")
                    result = DesktopFile(workspace, fields);
                else
                {
                    if ((method is "workspace.lock" or "workspace.create" or "workspace.unlock" or "workspace.switch" or "workspace.restore")
                        && (sessions.HasSessions || !inFlight.IsEmpty))
                        throw new InvalidOperationException("请先关闭 SSH 标签并等待传输结束，再切换工作区。");
                    result = workspace.Handle(method, fields);
                }
                Emit(new { id, result });
            }
            catch (Exception e)
            {
                string message = e switch
                {
                    OperationCanceledException => "操作已取消。",
                    CryptographicException => "密码不正确，或数据已损坏。",
                    UnauthorizedAccessException => "没有权限访问此文件或目录。",
                    JsonException or KeyNotFoundException => "数据格式不正确。",
                    _ => e.Message
                };
                Emit(new { id, error = message });
            }
        }

        while (await Console.In.ReadLineAsync() is { } line)
        {
            long id = 0;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var request = doc.RootElement;
                id = request.GetProperty("id").GetInt64();
                var method = request.GetProperty("method").GetString() ?? "";
                var fields = request.GetProperty("args").Clone();
                if (id < 1 || fields.ValueKind != JsonValueKind.Object || inFlight.ContainsKey(id))
                    throw new InvalidDataException();
                // Start in order. A host key prompt must never block its own trust reply.
                var job = Dispatch(id, method, fields);
                if (job.IsCompleted) await job;
                else
                {
                    inFlight[id] = job;
                    _ = job.ContinueWith(t => inFlight.TryRemove(id, out _), CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
            }
            catch (Exception e) when (e is InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            { Emit(new { id, error = "无效的请求。" }); }
        }
        await stop.CancelAsync();
        await Task.WhenAny(Task.WhenAll(inFlight.Values), Task.Delay(3000));
        return 0;
    }
}
