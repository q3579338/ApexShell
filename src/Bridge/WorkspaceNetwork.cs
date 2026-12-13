using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

namespace ApexShell.Bridge;

internal sealed partial class WorkspaceHost
{
    private static string Digest(object data) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    // Windows shares a node by encrypted route, not just by host:port. Never put that record in UI state.
    private static string NodeId(RouteSettings route) => Digest(route);
    private SavedVlessNode Node(string? id) =>
        Workspace.VlessNodes.Find(n => NodeId(n.Route) == id) ?? throw new ArgumentException("节点不存在或已更改，请重新选择。");

    private static object? NetworkInfo(RouteSettings? route) => route == null ? null : new
    {
        Kind = route.Kind.ToString().ToLowerInvariant(), route.Host, route.Port, route.User, route.JumpId,
        NodeId = route.Kind == RouteKind.Vless ? NodeId(route) : null
    };

    private string ConnectionVersion(ServerProfile server)
    {
        var jump = server.Route is { Kind: RouteKind.Jump, JumpId: Guid id }
            ? Workspace.Servers.Find(s => s.Id == id) : null;
        static object? Identity(ServerProfile? s) => s == null ? null : new
        {
            s.Id, s.Host, s.Port, s.Username, s.Protocol, s.Authentication, s.ManagedKeyId, s.RequiresProxy, s.Route,
            s.Forwards, s.EnableExecChannel, s.Encoding
        };
        return Digest(new { Target = Identity(server), Via = Identity(jump) });
    }

    public void CheckConnectionVersion(JsonElement args)
    {
        if (Text(args, "expectedVersion") is not string version) return;
        var server = Workspace.Servers.Find(s => s.Id == Id(args, "serverId"));
        if (server == null || ConnectionVersion(server) != version)
            throw new InvalidOperationException("连接或网络设置已更改，请从连接列表重新打开。");
    }

    private static int Port(JsonElement obj, string name)
    {
        if (Number(obj, name) is int p && p is > 0 and <= 65535) return p;
        throw new ArgumentException("端口须在 1 到 65535 之间。");
    }

    private RouteSettings? ReadRoute(JsonElement settings, ServerProfile server)
    {
        string kind = Text(settings, "kind") ?? "";
        if (server.Protocol == ProtocolKind.Rdp && kind is not ("direct" or "vless"))
            throw new ArgumentException("远程桌面仅支持直连和 VLESS。");
        switch (kind)
        {
            case "direct": return null;
            case "jump":
                var jumpId = Id(settings, "jumpId");
                if (jumpId == server.Id || !Workspace.Servers.Any(s => s.Id == jumpId && s.Protocol == ProtocolKind.Ssh &&
                    !s.RequiresProxy && s.Route is null or { Kind: RouteKind.Direct }))
                    throw new ArgumentException("请选择另一台可直接连接的 SSH 跳板机。");
                return new(RouteKind.Jump, JumpId: jumpId);
            case "vless":
                if (Text(settings, "link") is { Length: > 0 } link)
                    return VlessNode.Parse(link).Protect(Vault);
                return Node(Text(settings, "nodeId")).Route;
            case "http":
            case "socks4":
            case "socks5":
            case "tcprelay":
                var user = kind == "tcprelay" ? "" : Text(settings, "user")?.Trim() ?? "";
                if (user.Any(char.IsControl)) throw new ArgumentException("代理用户名包含无效字符。");
                return new(Enum.Parse<RouteKind>(kind, true), ServerProfile.NormalizeHost(Text(settings, "host") ?? ""),
                    Port(settings, "port"), user);
            default: throw new ArgumentException("请选择连接方式。");
        }
    }

    private static PortMapping[]? ReadForwards(JsonElement list)
    {
        if (list.ValueKind != JsonValueKind.Array) throw new ArgumentException("请检查端口转发列表。");
        var rules = new List<PortMapping>();
        var seen = new HashSet<(bool, int)>();
        foreach (var row in list.EnumerateArray())
        {
            var rule = new PortMapping(Flag(row, "remote"), Port(row, "port"),
                ServerProfile.NormalizeHost(Text(row, "destination") ?? ""), Port(row, "destinationPort"));
            rule.Validate();
            if (!seen.Add((rule.Remote, rule.Port)))
                throw new ArgumentException($"同一端的监听端口 {rule.Port} 只能使用一次。");
            rules.Add(rule);
        }
        return rules.Count == 0 ? null : rules.ToArray();
    }

    private ServerProfile WithNetwork(ServerProfile profile, JsonElement args)
    {
        if (args.TryGetProperty("network", out var settings))
            profile = profile with { Route = ReadRoute(settings, profile), RequiresProxy = false };
        if (args.TryGetProperty("forwards", out var rules)) profile = profile with { Forwards = ReadForwards(rules) };
        if (profile.Protocol == ProtocolKind.Rdp)
        {
            if (profile.Route is { Kind: not (RouteKind.Direct or RouteKind.Vless) } || profile.Forwards?.Length > 0)
                throw new ArgumentException("远程桌面请使用直连或 VLESS，并取消 SSH 端口转发。");
        }
        else profile = profile with { EnableExecChannel = Flag(args, "enableExecChannel", profile.EnableExecChannel) };
        if ((profile.Protocol != ProtocolKind.Ssh || profile.Route is { Kind: not RouteKind.Direct } || profile.RequiresProxy)
            && Workspace.Servers.Any(s => s.Route is { Kind: RouteKind.Jump } r && r.JumpId == profile.Id))
            throw new ArgumentException("此连接正被用作 SSH 跳板机，请先修改关联连接。");
        return profile;
    }

    private void ApplyNodes(JsonElement args, bool clear)
    {
        var ids = args.GetProperty("serverIds").EnumerateArray().Select(x => x.GetGuid()).ToHashSet();
        var next = Workspace.Copy();
        if (ids.Count == 0 || next.Servers.Count(s => ids.Contains(s.Id) && SavedVlessNode.Supports(s)) != ids.Count)
            throw new ArgumentException("请选择有效的 SSH 或远程桌面连接。");
        if (clear)
        {
            for (int i = 0; i < next.Servers.Count; i++)
            {
                var server = next.Servers[i];
                if (!ids.Contains(server.Id)) continue;
                if (server.Route?.Kind != RouteKind.Vless || server.RequiresProxy)
                    throw new ArgumentException("只能将已使用 VLESS 的连接批量改回直连。");
                next.Servers[i] = server with { Route = null };
            }
        }
        else
        {
            next.ApplyVlessNode(ids, Node(Text(args, "id")));
            if (next.VlessJumpConflicts(Workspace).Length != 0)
                throw new ArgumentException("所选连接中有仍在使用的 SSH 跳板机。请取消勾选该跳板机，或先修改关联连接。");
        }
        Commit(next);
    }

    private static readonly string[] FormKeys = ["type", "security", "flow", "sni", "fp", "alpn", "pbk", "sid", "spx",
        "pqv", "path", "host", "mode", "serviceName", "authority", "encryption"];
    private static readonly string[] MaskedKeys = ["encryption", "sid", "spx", "pqv"];
    private static object Details(VlessNode node)
    {
        var form = node.ForEditing();
        // Never send the link, account identifier or secret options back to the renderer.
        var options = new Dictionary<string, string>();
        foreach (var key in FormKeys.Except(MaskedKeys))
            if (form.Options.TryGetValue(key, out var value)) options[key] = value;
        return new { form.Host, form.Port, Options = options,
            Configured = MaskedKeys.Where(k => form.Options.TryGetValue(k, out var v) && v.Length > 0 && v != "none").ToArray() };
    }

    private RouteSettings EditRoute(JsonElement args, SavedVlessNode? previous)
    {
        var link = Text(args, "link")?.Trim();
        var parsed = string.IsNullOrEmpty(link) ? null : VlessNode.Parse(link);
        var edited = args.TryGetProperty("details", out var details) && details.ValueKind != JsonValueKind.Null;
        // A label or notes edit also works for a legacy route we cannot decrypt.
        if (!edited && parsed == null)
            return previous?.Route ?? throw new ArgumentException("请填写节点配置或粘贴分享链接。");
        VlessNode? original = null;
        if (previous != null)
        {
            try { original = VlessNode.Load(previous.Route, Vault); }
            catch (Exception ex) when (parsed != null && ex is (ArgumentException or IOException or FormatException or CryptographicException))
            {
                // An explicitly supplied new link can replace an unreadable route.
            }
        }
        var node = edited ? ReadNodeForm(details, parsed ?? original) : parsed!;
        if (original != null && JsonNode.DeepEquals(original.Outbound, node.Outbound)) return previous!.Route;
        if (previous != null)
        {
            var used = Workspace.VlessUsage(previous);
            if (used > 0 && Number(args, "confirmedUsage") != used)
                throw new ArgumentException($"更改节点线路会影响 {used} 条连接（含回收站），请先确认。");
        }
        return node.Protect(Vault);
    }

    private static VlessNode ReadNodeForm(JsonElement details, VlessNode? source)
    {
        var form = source?.ForEditing();
        var host = ServerProfile.NormalizeHost(Text(details, "host") ?? "");
        var port = Port(details, "port");
        var user = Text(details, "userId")?.Trim();
        if (string.IsNullOrEmpty(user))
        {
            if (form == null || !form.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || form.Port != port)
                throw new ArgumentException("新建节点或更改节点地址、端口时请填写用户标识。");
            user = form.UserId;
        }
        var fields = details.GetProperty("options");
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in FormKeys)
        {
            if (!fields.TryGetProperty(key, out var value)) continue;
            var text = value.GetString()?.Trim();
            if (string.IsNullOrEmpty(text) && MaskedKeys.Contains(key) && form != null)
                text = form.Options.GetValueOrDefault(key);
            if (!string.IsNullOrEmpty(text)) options.Add(key, text);
        }
        return new VlessForm(host, port, user, options).ToNode();
    }

    private void SaveNode(JsonElement args)
    {
        var next = Workspace.Copy();
        var previous = Text(args, "id") is string id ? Node(id) : null;
        var route = EditRoute(args, previous);
        var name = Text(args, "name")?.Trim();
        if (string.IsNullOrEmpty(name)) name = previous?.Name ?? $"{route.Host}:{route.Port}";
        var replacement = new SavedVlessNode(name, route, Text(args, "notes")?.Trim() ?? previous?.Notes ?? "");
        if (previous == null) next.AddVlessNode(replacement);
        else next.ReplaceVlessNode(previous, replacement);
        Commit(next);
    }

    private void DeleteNode(JsonElement args)
    {
        var node = Node(Text(args, "id"));
        if (Workspace.VlessUsage(node) > 0) throw new ArgumentException("仍有连接在使用这个节点，包括回收站中的连接。");
        var next = Workspace.Copy();
        next.VlessNodes.Remove(node);
        Commit(next);
    }
}
