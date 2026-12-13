using System.Text.Json;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

// External desktop clients can reuse an existing process. Track the relay's actual TCP clients,
// not a guessed process id or the time it takes the OS to accept an .rdp file.
internal sealed class DesktopRoutes : IDisposable
{
    private sealed record Lease(string Id, string Name, string Host, int Port, NodeProxy Proxy)
    {
        public long LastUse { get; set; } = Environment.TickCount64;
    }

    private readonly Dictionary<string, Lease> leases = new();
    private readonly Timer reaper;
    private bool disposed;
    public bool HasSessions { get { lock (leases) return leases.Count != 0; } }

    public DesktopRoutes() => reaper = new(_ => Prune(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));

    public async Task<object> OpenAsync(WorkspaceHost workspace, JsonElement args, CancellationToken token)
    {
        var id = args.GetProperty("serverId").GetGuid();
        var server = workspace.Workspace.Servers.FirstOrDefault(s => s.Id == id && s.Protocol == ProtocolKind.Rdp)
            ?? throw new ArgumentException("请选择已保存的 RDP 连接。");
        server.ValidateForConnection();
        if (server.Host.Any(char.IsControl) || server.Forwards?.Length > 0)
            throw new ArgumentException("请检查远程桌面的地址及网络配置。");
        string? leaseId = null;
        var address = server.Endpoint;
        int port = server.Port;
        if (server.Route?.Kind == RouteKind.Vless)
        {
            var proxy = await NodeProxy.StartDesktopAsync(server, workspace.Vault, token);
            try
            {
                token.ThrowIfCancellationRequested();
                port = proxy.Port;
                address = $"127.0.0.1:{port}";
                leaseId = Guid.NewGuid().ToString("N");
                lock (leases)
                {
                    ObjectDisposedException.ThrowIf(disposed, this);
                    leases.Add(leaseId, new(leaseId, server.Name, server.Host, server.Port, proxy));
                }
            }
            catch { proxy.Dispose(); throw; }
        }
        var settings = server.RdpDisplay ?? new();
        var lines = new List<string> { "full address:s:" + address, "server port:i:" + port,
            "authentication level:i:2", "prompt for credentials:i:1", "redirectdrives:i:0",
            settings.FullScreen ? "screen mode id:i:2" : "screen mode id:i:1" };
        if (!string.IsNullOrWhiteSpace(server.Username)) lines.Add("username:s:" + server.Username);
        if (settings.Width != null && settings.Height != null)
        {
            lines.Add("desktopwidth:i:" + settings.Width);
            lines.Add("desktopheight:i:" + settings.Height);
        }
        return new { content = string.Join("\r\n", lines) + "\r\n", leaseId };
    }

    public object List()
    {
        lock (leases)
            return new { items = leases.Values.Select(l => new
                { leaseId = l.Id, l.Name, l.Host, l.Port, connected = l.Proxy.HasClients }).ToArray() };
    }

    public object Close(string? id)
    {
        Lease? lease;
        lock (leases) leases.Remove(id ?? "", out lease);
        lease?.Proxy.Dispose();
        return new { closed = lease != null };
    }

    private void Prune()
    {
        List<string> stale = [];
        lock (leases)
        {
            long now = Environment.TickCount64;
            foreach (var lease in leases.Values)
            {
                if (lease.Proxy.HasClients) lease.LastUse = now;
                if (!lease.Proxy.IsAlive || now - lease.LastUse >= 180_000) stale.Add(lease.Id);
            }
        }
        foreach (var id in stale) Close(id);
    }

    public void Dispose()
    {
        reaper.Dispose();
        string[] ids;
        lock (leases) { disposed = true; ids = leases.Keys.ToArray(); }
        foreach (var id in ids) Close(id);
    }
}
