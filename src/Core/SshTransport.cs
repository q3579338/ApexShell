using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace SshWorkbench.Core;

public sealed class SshTransport(HostPins pins, SshKeyLibrary? keys = null)
{
    public Task<TerminalSession> OpenTerminalAsync(ServerProfile server, string secret,
        Func<HostIdentity, bool> approve, TerminalSize size, CancellationToken cancellationToken,
        string? hostKeyAlgorithm = null, SshRoute? route = null) =>
        OpenTerminalAsync(server, secret, HostPins.FirstUseOnly(approve), size, cancellationToken, hostKeyAlgorithm, route);

    public async Task<TerminalSession> OpenTerminalAsync(ServerProfile server, string secret,
        Func<HostIdentity, string?, HostKeyDecision> approve, TerminalSize size, CancellationToken cancellationToken,
        string? hostKeyAlgorithm = null, SshRoute? route = null)
    {
        var (client, peer) = await ConnectAsync(server, secret, approve, static info => new SshClient(info),
            cancellationToken, hostKeyAlgorithm, route).ConfigureAwait(false);
        try
        {
            var shell = await Task.Run(() =>
            {
                foreach (var rule in server.Forwards ?? [])
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ForwardedPort port = rule.Remote
                        ? new ForwardedPortRemote("127.0.0.1", (uint)rule.Port, rule.Destination, (uint)rule.DestinationPort)
                        : new ForwardedPortLocal("127.0.0.1", (uint)rule.Port, rule.Destination, (uint)rule.DestinationPort);
                    client.AddForwardedPort(port);
                    port.Start();
                }
                // Request the usual PTY interrupt character even when the server has different tty defaults.
                return client.CreateShellStream("xterm-256color", size.Columns, size.Rows, size.Width, size.Height, 65536,
                    new Dictionary<TerminalModes, uint> { [TerminalModes.VINTR] = 3, [TerminalModes.ISIG] = 1 });
            }, cancellationToken).ConfigureAwait(false);
            return new TerminalSession(client, shell, TerminalEncodings.Get(server.Encoding), server.EnableExecChannel, peer);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task<RemoteFiles> OpenSftpAsync(ServerProfile server, string secret, CancellationToken cancellationToken,
        string? hostKeyAlgorithm = null, SshRoute? route = null, TerminalSession? terminal = null)
    {
        var (client, _) = await ConnectAsync(server, secret, null, static info => new SftpClient(info)
        {
            BufferSize = 4 * 1024,
            OperationTimeout = TimeSpan.FromSeconds(60)
        }, cancellationToken, hostKeyAlgorithm, route, terminal).ConfigureAwait(false);
        return new RemoteFiles(client);
    }

    public Task<SshRoute> OpenJumpAsync(ServerProfile destination, ServerProfile jump, string secret,
        Func<HostIdentity, bool> approve, CancellationToken token) =>
        OpenJumpAsync(destination, jump, secret, HostPins.FirstUseOnly(approve), token);

    public async Task<SshRoute> OpenJumpAsync(ServerProfile destination, ServerProfile jump, string secret,
        Func<HostIdentity, string?, HostKeyDecision> approve, CancellationToken token)
    {
        destination.ValidateForConnection();
        if (destination.Route?.JumpId != jump.Id || jump.Protocol != ProtocolKind.Ssh ||
            jump.Route is { Kind: not RouteKind.Direct } || jump.Id == destination.Id)
            throw new ArgumentException(CoreMessages.T("请选择一台可以直连的 SSH 跳板机。"));
        var (client, _) = await ConnectAsync(jump, secret, approve, static info => new SshClient(info), token, null, null).ConfigureAwait(false);
        try
        {
            var port = new ForwardedPortLocal("127.0.0.1", 0, destination.Host, (uint)destination.Port);
            client.AddForwardedPort(port);
            await Task.Run(port.Start, token).ConfigureAwait(false);
            return new SshRoute(client, destination.Id, (int)port.BoundPort);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task<(T Client, HostIdentity Peer)> ConnectAsync<T>(ServerProfile server, string secret,
        Func<HostIdentity, string?, HostKeyDecision>? approve, Func<ConnectionInfo, T> createClient,
        CancellationToken cancellationToken, string? hostKeyAlgorithm, SshRoute? route, TerminalSession? terminal = null)
        where T : BaseClient
    {
        // Keep host checks ahead of authentication for both the terminal and SFTP.
        server.ValidateForConnection();
        using var key = server.Authentication == AuthenticationKind.PrivateKey
            ? await Task.Run(() => LoginKey(server, secret), cancellationToken).ConfigureAwait(false) : null;
        AuthenticationMethod method = key is null
            ? new PasswordAuthenticationMethod(server.Username, secret)
            : new PrivateKeyAuthenticationMethod(server.Username, key);
        if (server.Protocol != ProtocolKind.Ssh) throw new ArgumentException(CoreMessages.T("该连接应使用 Windows 远程桌面。"));
        var info = CreateConnectionInfo(server, method, route);
        info.Timeout = TimeSpan.FromSeconds(15);
        if (hostKeyAlgorithm is not null)
        {
            var algorithms = info.HostKeyAlgorithms.Keys.Where(x => !x.Equals(hostKeyAlgorithm, StringComparison.Ordinal)).ToArray();
            foreach (var algorithm in algorithms) info.HostKeyAlgorithms.Remove(algorithm);
        }

        var client = createClient(info);
        client.KeepAliveInterval = TimeSpan.FromSeconds(35);
        HostPinException? pinError = null;
        HostIdentity? verified = null;
        client.HostKeyReceived += (_, args) =>
        {
            var identity = new HostIdentity(server.Host, server.Port, args.HostKeyName, HostIdentity.Sha256(args.HostKey));
            args.CanTrust = false;
            // SFTP and rekeys must present exactly the peer approved for this SSH connection.
            if (cancellationToken.IsCancellationRequested) return;
            bool trusted = verified != null ? verified.Fingerprint == identity.Fingerprint :
                terminal != null ? terminal.MatchesPeer(identity) :
                pins.VerifyInteractive(identity, approve, cancellationToken);
            if (trusted && !cancellationToken.IsCancellationRequested)
            {
                verified = identity;
                args.CanTrust = true;
            }
            else pinError = new HostPinException(identity, verified?.Fingerprint ?? terminal?.Peer.Fingerprint ?? pins.Get(identity.Host, identity.Port));
        };
        try
        {
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
            return (client, verified ?? throw new IOException(CoreMessages.T("未收到 SSH 主机密钥。")));
        }
        catch
        {
            client.Dispose();
            if (pinError is not null) throw pinError;
            throw;
        }
    }
    private PrivateKeyFile LoginKey(ServerProfile server, string secret)
    {
        if (server.ManagedKeyId is Guid id)
            return keys?.Open(id) ?? throw new IOException(CoreMessages.T("请在密钥管理器中重新选择私钥。"));
        try { return new PrivateKeyFile(server.KeyPath!, string.IsNullOrEmpty(secret) ? null : secret); }
        catch (Exception ex) when (ex is Renci.SshNet.Common.SshException or System.Security.Cryptography.CryptographicException or ArgumentException or FormatException or InvalidDataException)
        { throw new Renci.SshNet.Common.SshAuthenticationException(CoreMessages.T("无法解锁 SSH 私钥。请核对文件或口令。"), ex); }
    }

    private static ConnectionInfo CreateConnectionInfo(ServerProfile server, AuthenticationMethod method, SshRoute? route)
    {
        string host = ServerProfile.NormalizeHost(server.Host);
        if (server.Route is null or { Kind: RouteKind.Direct })
            return new ConnectionInfo(host, server.Port, server.Username, method);
        var settings = server.Route;
        // The user-operated relay must already forward raw TCP to this specific target.
        // Host key checks remain bound to the original SSH endpoint in ConnectAsync.
        if (settings.Kind == RouteKind.TcpRelay)
            return new ConnectionInfo(ServerProfile.NormalizeHost(settings.Host), settings.Port, server.Username, method);
        if (settings.Kind == RouteKind.Vless)
        {
            if (route is null || !route.IsLocalProxyFor(server.Id)) throw new IOException(CoreMessages.T("当前会话的 VLESS 代理尚未就绪。"));
            return new ConnectionInfo(host, server.Port, server.Username, ProxyTypes.Socks5,
                "127.0.0.1", route.Port, route.LocalUser!, route.ProxyPassword!, method);
        }
        if (settings.Kind == RouteKind.Jump)
        {
            if (route is null || !route.IsAvailableFor(server.Id)) throw new IOException(CoreMessages.T("跳板机连接已断开，请重新连接。"));
            return new ConnectionInfo("127.0.0.1", route.Port, server.Username, method);
        }
        var proxy = settings.Kind switch
        {
            RouteKind.Http => ProxyTypes.Http,
            RouteKind.Socks4 => ProxyTypes.Socks4,
            RouteKind.Socks5 => ProxyTypes.Socks5,
            _ => throw new ArgumentException(CoreMessages.T("未知的代理类型。"))
        };
        return new ConnectionInfo(host, server.Port, server.Username, proxy,
            ServerProfile.NormalizeHost(settings.Host), settings.Port, settings.User, route?.ProxyPassword ?? "", method);
    }
}

public sealed class SshRoute : IDisposable
{
    private readonly SshClient? jump;
    private readonly Guid destination;
    private IDisposable? localProxy;
    internal int Port { get; }
    internal string? LocalUser { get; }
    internal string? ProxyPassword { get; private set; }

    public SshRoute(string proxyPassword) => ProxyPassword = proxyPassword;

    public SshRoute(Guid destinationId, int port, string username, string password, IDisposable proxy)
    {
        destination = destinationId;
        Port = port;
        LocalUser = username;
        ProxyPassword = password;
        localProxy = proxy;
    }

    internal SshRoute(SshClient client, Guid destinationId, int port)
    {
        jump = client;
        destination = destinationId;
        Port = port;
    }

    internal bool IsAvailableFor(Guid id) => jump?.IsConnected == true && destination == id;
    internal bool IsLocalProxyFor(Guid id) => localProxy != null && destination == id;

    public void Dispose()
    {
        ProxyPassword = null;
        Interlocked.Exchange(ref localProxy, null)?.Dispose();
        jump?.Dispose();
    }
}

public readonly record struct TerminalSize(uint Columns, uint Rows, uint Width, uint Height)
{
    public static TerminalSize Default => new(100, 30, 0, 0);
}

public sealed partial class TerminalSession : IDisposable
{
    private readonly SshClient client;
    private readonly ShellStream shell;
    private readonly Encoding encoding;
    private readonly bool execChannelEnabled;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TerminalInputQueue input = new();
    private readonly Task writer;
    private readonly object sampleGate = new();
    private readonly CancellationToken sessionToken;
    private Task<SystemSnapshot>? sampleRequest;
    private SystemSnapshot? lastSample;
    public SystemSnapshot? LastSystemSample => Volatile.Read(ref lastSample);
    private int closed;
    private int started;

    internal HostIdentity Peer { get; }
    internal bool MatchesPeer(HostIdentity identity) => Volatile.Read(ref closed) == 0 && client.IsConnected &&
        Peer.Host.Equals(identity.Host, StringComparison.OrdinalIgnoreCase) && Peer.Port == identity.Port &&
        Peer.Fingerprint == identity.Fingerprint;

    internal TerminalSession(SshClient client, ShellStream shell, Encoding encoding, bool execChannelEnabled, HostIdentity peer)
    {
        Peer = peer;
        this.client = client;
        this.shell = shell;
        this.encoding = encoding;
        this.execChannelEnabled = execChannelEnabled;
        sessionToken = lifetime.Token;
        writer = Task.Run(WriteInputAsync);
    }

    private volatile ZModem? transfer;
    internal bool Transferring => transfer?.Active == true;
    internal void CancelTransfer() => transfer?.Abort();

    private async Task WriteFrameAsync(byte[] bytes)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!input.TryBinary(bytes, done)) throw new OperationCanceledException(sessionToken);
        // A stalled write cannot be unsent. End this session if the frame cannot
        // drain after cancellation, instead of interleaving it with normal typing.
        var start = Environment.TickCount64;
        while (true)
        {
            try { await done.Task.WaitAsync(TimeSpan.FromSeconds(2), sessionToken).ConfigureAwait(false); return; }
            catch (TimeoutException) when (!done.Task.IsCompleted && transfer?.Stopping == false &&
                                            Environment.TickCount64 - start < 60000) { }
        }
    }

    public Task ReadAsync(Func<ReadOnlyMemory<byte>, Task> output, CancellationToken cancellationToken) =>
        ReadAsync(output, cancellationToken, null);

    internal Task ReadAsync(Func<ReadOnlyMemory<byte>, Task> output, CancellationToken cancellationToken, ZDialogs? dialogs)
    {
        if (Interlocked.Exchange(ref started, 1) != 0) throw new InvalidOperationException(CoreMessages.T("该终端已开始读取。"));
        return Task.Run(async () =>
        {
            using var cancel = cancellationToken.Register(Dispose);
            var buffer = new byte[32768];
            var needsConversion = encoding.CodePage != Encoding.UTF8.CodePage;
            var decoder = needsConversion ? encoding.GetDecoder() : null;
            var chars = needsConversion ? new char[encoding.GetMaxCharCount(buffer.Length)] : null;
            Task Display(ReadOnlyMemory<byte> bytes)
            {
                if (decoder == null) return output(bytes);
                // An unrecognized handshake may include bytes retained from the previous read.
                int capacity = encoding.GetMaxCharCount(bytes.Length);
                if (capacity > chars!.Length) chars = new char[capacity];
                int n = decoder.GetChars(bytes.Span, chars, flush: false);
                return n == 0 ? Task.CompletedTask : output(Encoding.UTF8.GetBytes(chars!, 0, n));
            }
            using var protocol = dialogs == null ? null : new ZModem(dialogs, WriteFrameAsync, Display, sessionToken);
            transfer = protocol;
            // SSH.NET 2026.0.1 inherits Stream.ReadAsync, which blocks a worker for each
            // idle shell. Use events as wakeups only; ShellStream owns the buffered bytes.
            var readable = new SemaphoreSlim(0, 1);
            void Notify(object? sender, EventArgs args)
            {
                lock (readable)
                    if (readable.CurrentCount == 0) readable.Release();
            }
            shell.DataReceived += Notify;
            shell.Closed += Notify;
            try
            {
                while (Volatile.Read(ref closed) == 0)
                {
                    // Subscribe before probing to include data received during login.
                    // A transport disconnect can dispose the stream without raising Closed.
                    if (shell.CanWrite && !shell.DataAvailable)
                    {
                        int wait = protocol?.WaitingPrefix == true ? 150 : protocol?.Active == true ? 250 : 2000;
                        if (!await readable.WaitAsync(wait, sessionToken).ConfigureAwait(false) && protocol != null)
                            await protocol.TickAsync().ConfigureAwait(false);
                        continue;
                    }
                    int count = shell.Read(buffer, 0, buffer.Length);
                    if (count == 0) break;
                    if (closed != 0) break;
                    var block = buffer.AsMemory(0,count);
                    await (protocol == null ? Display(block) : protocol.FeedAsync(block)).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (closed != 0 && error is IOException or ObjectDisposedException or OperationCanceledException) { }
            finally
            {
                transfer = null;
                shell.DataReceived -= Notify;
                shell.Closed -= Notify;
                Dispose();
            }
        });
    }

    public async Task<double> MeasureDownloadAsync(CancellationToken token)
    {
        // Read a fixed amount from a synthetic source, never a user's file.
        const int bytes = 1024 * 1024;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await ExecuteAsync("LC_ALL=C head -c 1048576 /dev/zero", token).ConfigureAwait(false);
        if (result.Length != bytes || result.AsSpan().ContainsAnyExcept('\0')) throw new IOException(CoreMessages.T("未收到完整的 SSH 测试数据。"));
        return Math.Max(.001, watch.Elapsed.TotalSeconds);
    }

    public Task<SystemSnapshot> ReadSystemAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (sampleGate)
        {
            sessionToken.ThrowIfCancellationRequested();
            if (sampleRequest == null || sampleRequest.IsCompleted)
                sampleRequest = Task.Run(async () =>
                {
                    var output = await ExecuteAsync(LinuxMonitor.Probe, sessionToken).ConfigureAwait(false);
                    var sample = LinuxMonitor.Parse(output);
                    Volatile.Write(ref lastSample, sample);
                    return sample;
                }, sessionToken);
            return sampleRequest.WaitAsync(token);
        }
    }

    public async Task TerminateAsync(ProcessInfo process, CancellationToken token)
    {
        await ExecuteAsync(LinuxMonitor.TerminateCommand(process), token).ConfigureAwait(false);
    }

    private async Task<string> ExecuteAsync(string command, CancellationToken token)
    {
        if (!execChannelEnabled) throw new InvalidOperationException(CoreMessages.T("此连接已关闭 Exec Channel。"));
        using var request = client.CreateCommand(command);
        request.CommandTimeout = TimeSpan.FromSeconds(12);
        await request.ExecuteAsync(token).ConfigureAwait(false);
        if (request.ExitStatus != 0)
            throw new IOException(string.IsNullOrWhiteSpace(request.Error) ? CoreMessages.T("服务器没有返回有效的运行信息。") : request.Error.Trim());
        return request.Result;
    }

    // Admission is all-or-nothing and never waits for the remote peer.
    public bool TrySend(string text) => Volatile.Read(ref closed) == 0 && !Transferring && input.TryEnqueue(text);

    public void Send(string text)
    {
        if (!TrySend(text) && Volatile.Read(ref closed) == 0)
            throw new InvalidOperationException(CoreMessages.T("终端输入队列已满，本次输入未发送。"));
    }

    // A completed write is not an acknowledgement from the remote process.
    public Task SendControlAsync(char control)
    {
        if (control is not ('\u0003' or '\u0004')) throw new ArgumentOutOfRangeException(nameof(control));
        if (transfer is { Active: true } current) { current.Abort(); return Task.CompletedTask; }
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Volatile.Read(ref closed) != 0 || !input.TryEnqueue(control.ToString(), written))
            return Task.FromCanceled(new CancellationToken(true));
        return written.Task.WaitAsync(sessionToken);
    }

    public void Resize(TerminalSize size) => input.Resize(size);

    private async Task WriteInputAsync()
    {
        try
        {
            while (await input.TakeAsync(sessionToken).ConfigureAwait(false) is { } item)
            {
                if (item.Size is { } size)
                {
                    try { shell.ChangeWindowSize(size.Columns, size.Rows, size.Width, size.Height); }
                    // A rejected PTY resize is advisory; input and the shell reader handle a lost connection.
                    catch (Exception error) when (error is IOException or Renci.SshNet.Common.SshException or ObjectDisposedException) { }
                }
                if (item.Text is null && item.Binary == null) continue;
                try
                {
                    var bytes = item.Binary ?? encoding.GetBytes(item.Text!);
                    await shell.WriteAsync(bytes, sessionToken).ConfigureAwait(false);
                    await shell.FlushAsync(sessionToken).ConfigureAwait(false);
                    item.Written?.TrySetResult();
                }
                finally { input.Finish(item); }
            }
        }
        catch (Exception error) when (closed != 0 && error is IOException or ObjectDisposedException or OperationCanceledException) { }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        input.Close();
        lifetime.Cancel();
        shell.Dispose();
        client.Dispose();
        _ = writer.ContinueWith(task =>
        {
            _ = task.Exception;
            lifetime.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
