namespace SshWorkbench.Core;

// A saved server still carries a complete encrypted route, including for older clients.
// Sharing uses the exact protected record. Two links to the same endpoint need not be the same node.
public sealed record SavedVlessNode(string Name, RouteSettings Route, string Notes = "")
{
    public static bool Supports(ServerProfile? server) => server?.Protocol is ProtocolKind.Ssh or ProtocolKind.Rdp;
    public bool IsUsedBy(ServerProfile server) => Supports(server) && server.Route == Route;
    public override string ToString() => Name;
}

public sealed partial class Workspace
{
    public List<SavedVlessNode> VlessNodes { get; init; } = [];

    private static bool IsNode(RouteSettings? route) => route is { Kind: RouteKind.Vless, Port: > 0 and <= 65535 }
        && !string.IsNullOrWhiteSpace(route.Host) && !string.IsNullOrWhiteSpace(route.ProtectedNode);

    public void CollectVlessNodes()
    {
        var routes = VlessNodes.Select(n => n.Route).ToHashSet();
        var names = VlessNodes.Select(n => n.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var server in Servers)
        {
            if (!SavedVlessNode.Supports(server) || server.Route is not { } route || !IsNode(route) || !routes.Add(route)) continue;
            string host = route.Host.Contains(':') ? $"[{route.Host}]" : route.Host;
            string prefix = $"{host}:{route.Port}";
            string name = prefix;
            for (int i = 2; !names.Add(name); i++) name = $"{prefix} ({i})";
            VlessNodes.Add(new(name, route));
        }
    }

    public void AddVlessNode(SavedVlessNode node)
    {
        ValidateNode(node, null);
        VlessNodes.Add(node);
    }

    private void ValidateNode(SavedVlessNode node, SavedVlessNode? previous)
    {
        if (!IsNode(node.Route) || string.IsNullOrWhiteSpace(node.Name) || node.Name.Length > 100 ||
            node.Notes is null || node.Notes.Length > 1024 || node.Notes.Contains("vless://", StringComparison.OrdinalIgnoreCase) ||
            node.Name.Any(char.IsControl) || node.Name.Contains("vless://", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(CoreMessages.T("请检查节点名称和分享链接。"));
        if (VlessNodes.Any(n => n != previous && (n.Name.Equals(node.Name, StringComparison.OrdinalIgnoreCase) || n.Route == node.Route)))
            throw new ArgumentException(CoreMessages.T("节点已存在，请换个名称或选择已有节点。"));
    }

    // A jump host must remain directly reachable. Changing both ends together is fine.
    public string[] VlessJumpConflicts(Workspace before)
    {
        var jumpIds = Servers.Where(s => s.Protocol == ProtocolKind.Ssh && s.Route?.Kind == RouteKind.Vless)
            .Select(s => s.Id).ToHashSet();
        if (jumpIds.Count == 0) return [];
        jumpIds.IntersectWith(before.Servers.Where(s => s.Route is null or { Kind: RouteKind.Direct }).Select(s => s.Id));
        return Servers.Where(s => s.Protocol == ProtocolKind.Ssh &&
            s.Route is { Kind: RouteKind.Jump, JumpId: Guid id } && jumpIds.Contains(id)).Select(s => s.Name).ToArray();
    }

    public int ApplyVlessNode(IReadOnlySet<Guid> ids, SavedVlessNode node)
    {
        if (!IsNode(node.Route)) throw new ArgumentException(CoreMessages.T("请检查节点名称和分享链接。"));
        if (!VlessNodes.Contains(node)) AddVlessNode(node);
        int count = 0;
        for (int i = 0; i < Servers.Count; i++)
        {
            var server = Servers[i];
            if (!SavedVlessNode.Supports(server) || !ids.Contains(server.Id) ||
                (server.Route == node.Route && !server.RequiresProxy)) continue;
            Servers[i] = server with { Route = node.Route, RequiresProxy = false };
            count++;
        }
        return count;
    }

    public int VlessUsage(SavedVlessNode node) => Servers.Concat(DeletedServers).Count(node.IsUsedBy);

    public void ReplaceVlessNode(SavedVlessNode previous, SavedVlessNode replacement)
    {
        int index = VlessNodes.IndexOf(previous);
        if (index < 0) throw new ArgumentException(CoreMessages.T("找不到该节点，请重新选择。"));
        ValidateNode(replacement, previous);
        VlessNodes[index] = replacement;
        if (previous.Route == replacement.Route) return;
        foreach (var list in new[] { Servers, DeletedServers })
            for (int i = 0; i < list.Count; i++)
                if (previous.IsUsedBy(list[i]))
                    list[i] = list[i] with { Route = replacement.Route };
    }
}
