using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Renci.SshNet.Common;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class SessionHost(WorkspaceHost workspace, Action<object> emit) : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly object Ok = new { ok = true };
    private readonly object gate = new();
    private readonly Dictionary<string, Tab> sessions = new(StringComparer.Ordinal);
    private bool disposed;

    public bool HasSessions { get { lock (gate) return sessions.Count != 0; } }

    public async Task<object?> HandleAsync(string method, JsonElement args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (method == "session.ping") return await PingAsync(args, token);
        if (method.StartsWith("sftp.", StringComparison.Ordinal))
            return await FilesAsync(method, args, token);

        var id = Identifier(args.GetProperty("sessionId"));
        if (method == "session.open") return await OpenAsync(id, args, token);
        var tab = Find(id);
        switch (method)
        {
            case "session.close":
                if (tab != null)
                {
                    await tab.StopAsync();
                    await tab.Finished.Task.WaitAsync(token);
                }
                break;
            case "session.trust":
                var decision = args.GetProperty("decision").GetString() switch
                {
                    "once" => HostKeyDecision.Once,
                    "save" => HostKeyDecision.Save,
                    "cancel" => HostKeyDecision.Cancel,
                    _ => throw new ArgumentException("请选择如何处理此主机指纹。")
                };
                if (tab == null || !tab.Decide(Identifier(args.GetProperty("requestId")), decision))
                    throw new InvalidOperationException("此指纹确认已失效。");
                break;
            case "session.ack":
                // A final paint callback can arrive after the tab closed.
                tab?.Acknowledge(args.GetProperty("seq").GetInt64());
                break;
            case "session.zUpload":
            case "session.zDownload":
            case "session.zCancel":
                return ZModemReply(tab, method, args);
            case "session.input":
                var terminal = Connected(tab);
                var input = DecodeInput(args.GetProperty("data"));
                if (terminal.Transferring && input == "\x03") return ZModemReply(tab, "session.zCancel", args);
                RememberZModemCommand(tab!, input);
                if (!terminal.TrySend(input))
                {
                    ForgetZModemCommand(tab!);
                    throw new InvalidOperationException("终端已关闭或输入队列已满，本次输入未发送。");
                }
                break;
            case "session.resize":
                Connected(tab).Resize(Size(args, required: true));
                break;
            case "session.speed":
            {
                var session = Connected(tab);
                if (!tab!.Server.EnableExecChannel) throw new InvalidOperationException("此连接已关闭 Exec Channel。");
                if (Interlocked.Exchange(ref tab.SpeedTestRunning, 1) != 0)
                    throw new InvalidOperationException("此会话正在测速。");
                try
                {
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, tab.Token);
                    stop.CancelAfter(TimeSpan.FromSeconds(12));
                    var seconds = await session.MeasureDownloadAsync(stop.Token);
                    return new { Seconds = seconds, Bytes = 1024 * 1024 };
                }
                catch { throw new IOException("测速失败，请检查连接和远端的 head 命令。"); }
                finally { Volatile.Write(ref tab.SpeedTestRunning, 0); }
            }
            case "session.stopProcess":
            {
                var session = Connected(tab);
                if (!tab!.Server.EnableExecChannel || !args.GetProperty("confirmed").GetBoolean())
                    throw new InvalidOperationException("未确认结束进程。");
                var pid = args.GetProperty("pid").GetInt32();
                var started = args.GetProperty("startTime").GetString();
                var name = args.GetProperty("name").GetString();
                // Only a process present in the last sample is eligible. The shared
                // Windows implementation rechecks its start time at the remote end.
                var process = session.LastSystemSample?.Processes.FirstOrDefault(p =>
                    p.Id > 1 && p.Id == pid && p.StartTime == started && p.Name == name);
                if (process == null) throw new InvalidOperationException("进程已变化，请刷新列表。");
                try { await session.TerminateAsync(process, tab.Token); }
                catch { throw new IOException("请求失败，请检查进程是否变化或当前用户是否有权限。"); }
                return Ok;
            }
            case "session.monitor":
                var target = Connected(tab);
                if (!tab!.Server.EnableExecChannel) throw new InvalidOperationException("此连接已关闭 Exec Channel。");
                // The sidebar and a detached panel can ask for one session at almost the same time.
                if ((!args.TryGetProperty("force", out var refresh) || !refresh.GetBoolean()) &&
                    target.LastSystemSample is { } previous &&
                    (DateTime.UtcNow - previous.Sampled).TotalMilliseconds is >= 0 and < 2200) return previous;
                try { return await target.ReadSystemAsync(token); }
                catch (OperationCanceledException) { throw; }
                catch { throw new IOException("无法读取 Linux 系统信息，请检查服务器及执行通道。"); }
            default:
                throw new ArgumentException("不支持该终端操作。");
        }
        return Ok;
    }

    private Tab? Find(string id)
    {
        lock (gate) return sessions.GetValueOrDefault(id);
    }

    private static TerminalSession Connected(Tab? tab) =>
        tab?.Terminal is { } terminal && !tab.Token.IsCancellationRequested
            ? terminal : throw new InvalidOperationException("该 SSH 标签尚未连接或已关闭。");

    private string LoginSecret(ServerProfile server, JsonElement args, string field)
    {
        if (server.Protocol != ProtocolKind.Ssh) throw new ArgumentException("请选择 SSH 连接。");
        // Reject external key paths before validation can even probe the local filesystem.
        if (server.Authentication == AuthenticationKind.PrivateKey)
        {
            if (server.ManagedKeyId is not Guid key || !workspace.Keys.Entries.ContainsKey(key))
                throw new InvalidOperationException("请在密钥管理器中导入私钥，再为此连接选择托管密钥。");
        }
        else if (server.Authentication != AuthenticationKind.Password)
            throw new InvalidOperationException("当前客户端不支持此认证方式。");
        server.ValidateForConnection();
        if (server.Authentication == AuthenticationKind.PrivateKey) return string.Empty;
        return (args.TryGetProperty(field, out var input) ? input.GetString() : null)
            ?? workspace.Credentials.Read(server)
            ?? throw new InvalidOperationException(field == "jumpSecret" ? "请先输入跳板机登录密码。" : "请先输入 SSH 登录密码。");
    }

    private async Task<object> OpenAsync(string id, JsonElement args, CancellationToken token)
    {
        var serverId = args.GetProperty("serverId").GetGuid();
        var size = Size(args, required: false);
        var server = workspace.Workspace.Servers.FirstOrDefault(item => item.Id == serverId)
            ?? throw new ArgumentException("未找到这条连接，请刷新连接列表。");
        var secret = LoginSecret(server, args, "secret");
        // Resolve both identities before yielding. A later profile edit must not redirect this tab.
        ServerProfile? jump = null;
        string? jumpSecret = null, proxyPassword = null;
        if (server.Route is { Kind: RouteKind.Jump } settings)
        {
            jump = workspace.Workspace.Servers.FirstOrDefault(item => item.Id == settings.JumpId);
            if (jump == null || jump.Route is { Kind: not RouteKind.Direct } || jump.RequiresProxy)
                throw new InvalidOperationException("请选择一台可以直连的 SSH 跳板机。");
            jumpSecret = LoginSecret(jump, args, "jumpSecret");
        }
        else if (server.Route is { Kind: RouteKind.Http or RouteKind.Socks5, User.Length: > 0 })
        {
            proxyPassword = (args.TryGetProperty("proxyPassword", out var input) ? input.GetString() : null)
                ?? throw new InvalidOperationException("请先输入代理密码。");
        }
        Tab tab;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (sessions.ContainsKey(id)) throw new InvalidOperationException("此标签已在连接。");
            // Reserve the ID before yielding, so close and trust can find a pending connection.
            tab = new Tab(id, server, secret, workspace.Transport, emit);
            sessions.Add(id, tab);
        }
        using var cancel = token.Register(() => _ = tab.StopAsync());
        try
        {
            await Task.Yield();
            tab.Token.ThrowIfCancellationRequested();
            if (jump != null)
                tab.Route = await tab.Transport.OpenJumpAsync(server, jump, jumpSecret!, tab.Approve, tab.Token);
            else if (server.Route?.Kind == RouteKind.Vless)
                tab.Route = await NodeProxy.StartSshAsync(server, workspace.Vault, tab.Token);
            else if (proxyPassword != null)
                tab.Route = new SshRoute(proxyPassword);
            tab.Token.ThrowIfCancellationRequested();
            tab.Terminal = await tab.Transport.OpenTerminalAsync(server, secret, tab.Approve, size, tab.Token, route: tab.Route);
            tab.Token.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            bool cancelled = tab.Token.IsCancellationRequested;
            await FinishAsync(tab);
            if (cancelled || error is OperationCanceledException) throw new OperationCanceledException();
            // Never surface server-provided authentication errors or private key details over IPC.
            throw new IOException(error switch
            {
                HostPinException => "主机指纹未确认，已停止连接。",
                NodeProxyException => error.Message,
                ProxyException => "无法通过代理连接，请核对代理地址和认证信息。",
                SshAuthenticationException when jump != null && tab.Route == null => "跳板机认证失败，请核对用户名和密码或托管密钥。",
                SshAuthenticationException => "SSH 认证失败，请检查用户名和密码或托管密钥。",
                SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } when server.Forwards is { Length: > 0 }
                    => "端口转发的监听端口已占用，请更换端口。",
                SocketException => "无法连接 SSH 服务器，请检查地址、端口及网络。",
                SshOperationTimeoutException or TimeoutException => "SSH 连接超时，请稍后重试。",
                _ => "无法建立 SSH 会话，请检查服务器和连接设置。"
            });
        }
        _ = ReadAsync(tab);
        var identity = JsonSerializer.SerializeToUtf8Bytes(new { Host = server.Host.ToLowerInvariant(), server.Port, server.Username, server.Route });
        var batchKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(identity));
        var entry = jump?.Host ?? (server.Route is { Kind: not RouteKind.Direct } route ? route.Host : server.Host);
        return new { sessionId = id, batchKey, entry, target = new { server.Id, server.Name, server.Host, server.Port, server.Username, server.EnableExecChannel } };
    }

    private async Task ReadAsync(Tab tab)
    {
        string? error = null;
        try { await tab.Terminal!.ReadAsync(tab.OutputAsync, tab.Token, ZModemDialogs(tab)); }
        catch { if (!tab.Token.IsCancellationRequested) error = "SSH 会话意外中断。"; }
        finally
        {
            await FinishAsync(tab, new { @event = "session.closed", sessionId = tab.Id, error });
        }
    }

    private async Task FinishAsync(Tab tab, object? closed = null)
    {
        try
        {
            await tab.CleanupAsync();
            // Deliver the old tab's final event before its ID can be reused.
            if (closed != null) emit(closed);
        }
        finally
        {
            lock (gate) sessions.Remove(tab.Id);
            ReleaseTransferQueue(tab);
            tab.Finished.TrySetResult();
        }
    }

    private static string Identifier(JsonElement field) =>
        field.ValueKind == JsonValueKind.String && field.GetString() is { Length: > 0 and <= 128 } value &&
        !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl)
            ? value : throw new ArgumentException("请求标识无效。");

    private static TerminalSize Size(JsonElement args, bool required)
    {
        uint Read(string name, uint fallback)
        {
            if (!args.TryGetProperty(name, out var value)) return fallback;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out var size) && size <= 65535) return size;
            throw new ArgumentException("终端尺寸无效。");
        }
        var cols = Read("cols", required ? 0 : TerminalSize.Default.Columns);
        var rows = Read("rows", required ? 0 : TerminalSize.Default.Rows);
        if (cols == 0 || rows == 0) throw new ArgumentException("终端行数和列数必须大于零。");
        return new TerminalSize(cols, rows, Read("width", 0), Read("height", 0));
    }

    private static string DecodeInput(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.String || !data.TryGetBytesFromBase64(out var bytes))
            throw new ArgumentException("终端输入格式无效。");
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { throw new ArgumentException("终端输入必须是有效的 UTF-8。"); }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            foreach (var tab in sessions.Values) _ = tab.StopAsync();
            foreach (var operation in operations.Values) _ = operation.CancelAsync();
        }
    }
}
