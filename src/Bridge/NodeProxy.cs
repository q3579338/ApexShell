using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

namespace ApexShell.Bridge;

internal sealed class NodeProxyException(string message) : IOException(message);

// Each route has a private, authenticated SOCKS endpoint. Only Xray sees the node configuration.
internal sealed class NodeProxy : IDisposable
{
    private readonly string user = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
    private readonly string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private readonly Process process = new();
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly int socksPort;
    private TcpListener? desktop;
    private bool disposed;
    private int clients;

    private NodeProxy(int port) => Port = socksPort = port;

    public int Port { get; private set; }
    public bool IsAlive { get { lock (gate) return !disposed && !process.HasExited; } }
    public bool HasClients => Volatile.Read(ref clients) != 0;

    internal static async Task<SshRoute> StartSshAsync(ServerProfile server, PortableVault vault, CancellationToken token)
    {
        if (server.Protocol != ProtocolKind.Ssh || server.Route is not { Kind: RouteKind.Vless } route)
            throw new ArgumentException("请选择使用 VLESS 的 SSH 连接。");
        var proxy = await StartAsync(route, vault, token);
        return new SshRoute(server.Id, proxy.Port, proxy.user, proxy.password, proxy);
    }

    public static async Task<NodeProxy> StartDesktopAsync(ServerProfile server, PortableVault vault, CancellationToken token)
    {
        server.ValidateForConnection();
        if (server.Protocol != ProtocolKind.Rdp || server.Route is not { Kind: RouteKind.Vless } route)
            throw new ArgumentException("请选择使用 VLESS 的远程桌面连接。");
        var request = ConnectRequest(server);
        var proxy = await StartAsync(route, vault, token);
        try
        {
            token.ThrowIfCancellationRequested();
            // Own this socket for the entire lease. Never hand an external RDP client a
            // port chosen by closing a reservation, or a general-purpose SOCKS endpoint.
            proxy.desktop = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
            proxy.desktop.Start();
            proxy.Port = ((IPEndPoint)proxy.desktop.LocalEndpoint).Port;
            _ = proxy.AcceptAsync(proxy.desktop, request, proxy.lifetime.Token);
            return proxy;
        }
        catch { proxy.Dispose(); throw; }
    }

    private static async Task<NodeProxy> StartAsync(RouteSettings route, PortableVault vault, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var executable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "xray.exe" : "xray");
        if (!File.Exists(executable) || File.GetAttributes(executable).HasFlag(FileAttributes.ReparsePoint))
            throw new NodeProxyException("缺少内置 VLESS 组件，请重新安装完整的 ApexShell。");
        var node = VlessNode.Load(route, vault);
        if (route.Port != node.Port || !node.Host.Equals(route.Host, StringComparison.OrdinalIgnoreCase))
            throw new NodeProxyException("VLESS 节点地址不一致，请重新保存节点。");

        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        var proxy = new NodeProxy(port);
        using var ready = CancellationTokenSource.CreateLinkedTokenSource(token);
        ready.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var config = JsonSerializer.SerializeToUtf8Bytes(new
            {
                log = new { loglevel = "none" },
                inbounds = new[] { new { listen = "127.0.0.1", port, protocol = "socks",
                    settings = new { auth = "password", accounts = new[] { new { proxy.user, pass = proxy.password } }, udp = false } } },
                outbounds = new[] { node.Outbound }
            });
            try
            {
                reservation.Stop();
                proxy.Launch(executable);
                await proxy.process.StandardInput.BaseStream.WriteAsync(config, ready.Token);
                proxy.process.StandardInput.Close();
            }
            finally { CryptographicOperations.ZeroMemory(config); }

            // Authentication alone checks readiness without contacting the destination.
            while (true)
            {
                ready.Token.ThrowIfCancellationRequested();
                using var client = new TcpClient(AddressFamily.InterNetwork);
                try { await proxy.AuthenticateAsync(client, ready.Token); }
                catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionRefused)
                {
                    await Task.Delay(50, ready.Token);
                    continue;
                }
                return proxy;
            }
        }
        catch (Exception error)
        {
            proxy.Dispose();
            token.ThrowIfCancellationRequested();
            // The child's output and configuration must never be sent over IPC.
            throw new NodeProxyException(error is OperationCanceledException
                ? "等待本机 VLESS 组件启动超时。" : "无法启动本机 VLESS 组件，请检查节点设置和安装包。");
        }
    }

    private void Launch(string executable)
    {
        process.StartInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = AppContext.BaseDirectory, RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false), RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "run", "-format", "json", "-config", "stdin:" }
        };
        lock (gate)
        {
            AppDomain.CurrentDomain.ProcessExit += OnExit;
            if (!process.Start()) throw new IOException();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
    }

    private async Task AuthenticateAsync(TcpClient client, CancellationToken token)
    {
        if (!IsAlive) throw new IOException();
        await client.ConnectAsync(IPAddress.Loopback, socksPort, token);
        var stream = client.GetStream();
        var reply = new byte[2];
        await stream.WriteAsync(new byte[] { 5, 1, 2 }, token);
        await stream.ReadExactlyAsync(reply, token);
        if (reply[0] != 5 || reply[1] != 2 || !IsAlive) throw new IOException();
        byte[] auth = [1, (byte)user.Length, .. Encoding.ASCII.GetBytes(user),
            (byte)password.Length, .. Encoding.ASCII.GetBytes(password)];
        try { await stream.WriteAsync(auth, token); }
        finally { CryptographicOperations.ZeroMemory(auth); }
        await stream.ReadExactlyAsync(reply, token);
        if (reply[0] != 1 || reply[1] != 0 || !IsAlive) throw new IOException();
    }

    // Encode the saved target once. Resolve hostnames at the node, never via local DNS.
    private static byte[] ConnectRequest(ServerProfile server)
    {
        string host = ServerProfile.NormalizeHost(server.Host);
        byte[] address;
        if (IPAddress.TryParse(host, out var ip))
            address = [(byte)(ip.AddressFamily == AddressFamily.InterNetwork ? 1 : 4), .. ip.GetAddressBytes()];
        else
        {
            var name = Encoding.ASCII.GetBytes(new IdnMapping().GetAscii(host));
            if (name.Length is < 1 or > 255) throw new ArgumentException("远程桌面主机名无效。");
            address = [3, (byte)name.Length, .. name];
        }
        return [5, 1, 0, .. address, (byte)(server.Port >> 8), (byte)server.Port];
    }

    private async Task AcceptAsync(TcpListener listener, byte[] request, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token);
                Interlocked.Increment(ref clients);
                _ = RelayAsync(client, request, token);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or SocketException or InvalidOperationException)
        {
            if (!token.IsCancellationRequested) Dispose();
        }
    }

    private async Task RelayAsync(TcpClient client, byte[] request, CancellationToken token)
    {
        using var local = client;
        try
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            cancel.CancelAfter(TimeSpan.FromSeconds(15));
            var ct = cancel.Token;
            using var upstream = new TcpClient(AddressFamily.InterNetwork);
            await AuthenticateAsync(upstream, ct);
            var stream = upstream.GetStream();
            await stream.WriteAsync(request, ct);
            var reply = new byte[4];
            await stream.ReadExactlyAsync(reply, ct);
            if (reply[0] != 5 || reply[1] != 0 || reply[2] != 0) return;
            // Consume the bound address and port, leaving the first RDP byte untouched.
            int size = reply[3] switch { 1 => 4, 4 => 16, 3 => 0, _ => throw new IOException() };
            if (size == 0)
            {
                await stream.ReadExactlyAsync(reply.AsMemory(0, 1), ct);
                size = reply[0];
            }
            await stream.ReadExactlyAsync(new byte[size + 2], ct);
            cancel.CancelAfter(Timeout.Infinite);
            var input = local.GetStream();
            var send = input.CopyToAsync(stream, ct);
            var receive = stream.CopyToAsync(input, ct);
            await Task.WhenAny(send, receive);
            await cancel.CancelAsync();
            await Task.WhenAll(send, receive);
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or InvalidOperationException)
        { /* Closing this client signals failure. Never fall back to a direct connection. */ }
        finally { Interlocked.Decrement(ref clients); }
    }

    private void OnExit(object? sender, EventArgs args) => Dispose();

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            lifetime.Cancel();
            desktop?.Stop();
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    process.WaitForExit(1000);
                }
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            finally
            {
                process.Dispose();
                lifetime.Dispose();
                AppDomain.CurrentDomain.ProcessExit -= OnExit;
            }
        }
    }
}
