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
        using var desktops = new DesktopRoutes();
        var inFlight = new ConcurrentDictionary<long, Task>();

        async Task Dispatch(long id, string method, JsonElement fields)
        {
            try
            {
                object? result;
                if (method is "session.open" or "rdp.file") workspace.CheckConnectionVersion(fields);
                if (method.StartsWith("session.", StringComparison.Ordinal) || method.StartsWith("sftp.", StringComparison.Ordinal))
                    result = await sessions.HandleAsync(method, fields, stop.Token);
                else if (method == "rdp.client") result = WorkspaceHost.DesktopClientInfo();
                else if (method is "rdp.saved" or "rdp.manual")
                    result = await workspace.OpenDesktopClientAsync(fields, method == "rdp.saved", stop.Token);
                else if (method == "rdp.file")
                    result = await desktops.OpenAsync(workspace, fields, stop.Token);
                else if (method == "rdp.list") result = desktops.List();
                else if (method == "rdp.close") result = desktops.Close(fields.GetProperty("leaseId").GetString());
                else
                {
                    if ((method is "workspace.lock" or "workspace.create" or "workspace.unlock" or "workspace.switch" or "workspace.restore")
                        && (desktops.HasSessions || sessions.HasSessions || !inFlight.IsEmpty))
                        throw new InvalidOperationException("请先关闭 SSH 标签和远程桌面代理，并等待传输结束。");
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
