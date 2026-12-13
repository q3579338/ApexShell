using System.Text.Json;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class WorkspaceHost
{
    private static string? Text(JsonElement args, string field) =>
        args.TryGetProperty(field, out var value) ? value.GetString() : null;

    private static string Name(JsonElement args, string? previous = null)
    {
        var name = (Text(args, "name") ?? previous)?.Trim();
        if (string.IsNullOrEmpty(name) || name.Any(char.IsControl)) throw new ArgumentException("请填写有效名称。");
        return name;
    }

    private static Guid? Id(JsonElement args, string field = "id", Guid? previous = null)
    {
        if (!args.TryGetProperty(field, out var value)) return previous;
        if (value.ValueKind == JsonValueKind.Null || value.GetString() == "") return null;
        return value.TryGetGuid(out var id) && id != Guid.Empty ? id : throw new ArgumentException("无效的记录编号。");
    }

    private static bool Flag(JsonElement args, string field, bool fallback = false) =>
        args.TryGetProperty(field, out var value) ? value.GetBoolean() : fallback;

    private static int? Number(JsonElement args, string field)
    {
        if (!args.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        return value.TryGetInt32(out var number) ? number : throw new ArgumentException("请填写整数。");
    }

    private void SaveGroup(JsonElement args)
    {
        var next = Workspace.Copy();
        var old = Id(args) is Guid id ? next.Groups.Find(g => g.Id == id) ?? throw new ArgumentException("分组不存在。") : null;
        var parentId = Id(args, "parentId", old?.ParentId);
        var name = Name(args, old?.Name);
        var seen = new HashSet<Guid>();
        for (var cursor = parentId; cursor is Guid parent;)
        {
            if (old?.Id == parent || !seen.Add(parent)) throw new ArgumentException("分组不能移入自身或其子分组。");
            var group = next.Groups.Find(g => g.Id == parent) ?? throw new ArgumentException("上级分组不存在。");
            cursor = group.ParentId;
        }
        if (next.Groups.Any(g => g.Id != old?.Id && g.ParentId == parentId && g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("这个位置已有同名分组。");
        if (old == null) next.Groups.Add(new(Guid.NewGuid(), name, parentId));
        else next.Groups[next.Groups.IndexOf(old)] = old with { Name = name, ParentId = parentId };
        Commit(next);
    }

    private sealed record TrashChild(string Name, string Kind, int Depth);
    private sealed record TrashRow(Guid Id, string Name, string Kind, DateTimeOffset? DeletedAt, TrashChild[]? Contents = null);

    private static TrashRow[] TrashRows(Workspace ws)
    {
        // Only the root of each removed subtree is selectable. A previous, separate removal
        // must keep its own restore action even if its parent has since moved to the trash.
        var groups = ws.DeletedGroups.Select(g => g.Id).ToHashSet();
        bool Show(Guid id, Guid? parent) => parent is not Guid p || !groups.Contains(p) || !ws.SameRemoval(id, p);
        DateTimeOffset? When(Guid id) => ws.DeletedAt.TryGetValue(id, out var stamp) ? stamp : null;
        var folders = ws.DeletedGroups.ToLookup(g => g.ParentId);
        var servers = ws.DeletedServers.ToLookup(s => s.GroupId);
        TrashChild[] Contents(Guid root)
        {
            var result = new List<TrashChild>();
            var pending = new Stack<(Guid Id, int Depth, string? Name)>();
            var seen = new HashSet<Guid>();
            pending.Push((root, 0, null));
            while (pending.TryPop(out var item))
            {
                if (!seen.Add(item.Id)) continue;
                if (item.Name != null) result.Add(new(item.Name, "group", item.Depth));
                foreach (var s in servers[item.Id])
                    if (ws.SameRemoval(s.Id, item.Id)) result.Add(new(s.Name, s.Protocol == ProtocolKind.Ssh ? "ssh" : "rdp", item.Depth + 1));
                foreach (var g in folders[item.Id].Reverse())
                    if (ws.SameRemoval(g.Id, item.Id)) pending.Push((g.Id, item.Depth + 1, g.Name));
            }
            return result.ToArray();
        }
        return ws.DeletedGroups.Where(g => Show(g.Id, g.ParentId)).Select(g => new TrashRow(g.Id, g.Name, "group", When(g.Id), Contents(g.Id)))
            .Concat(ws.DeletedServers.Where(s => Show(s.Id, s.GroupId))
                .Select(s => new TrashRow(s.Id, s.Name, s.Protocol == ProtocolKind.Ssh ? "ssh" : "rdp", When(s.Id))))
            .OrderByDescending(r => r.DeletedAt).ToArray();
    }

    private void RestoreDeleted(JsonElement args)
    {
        var ids = args.GetProperty("ids").EnumerateArray().Select(x => x.GetGuid()).ToHashSet();
        var records = TrashRows(Workspace).Where(r => ids.Contains(r.Id)).ToArray();
        if (ids.Count == 0 || records.Length != ids.Count) throw new ArgumentException("请重新选择要恢复的记录。");
        var next = Workspace.Copy();
        var restored = next.RestoreDeleted(records.Where(r => r.Kind != "group").Select(r => r.Id).ToHashSet(),
            records.Where(r => r.Kind == "group").Select(r => r.Id).ToHashSet(), out int requested);
        if (restored != requested || restored < ids.Count)
            throw new ArgumentException("有同名分组或重复连接，本次未恢复。请先处理冲突或分开恢复。");
        var activeIds = Workspace.Servers.Select(s => s.Id).ToHashSet();
        foreach (var server in next.Servers.Where(s => !activeIds.Contains(s.Id)))
        {
            if (server.Route is not { Kind: RouteKind.Jump, JumpId: Guid id }) continue;
            var deleted = next.DeletedServers.FirstOrDefault(s => s.Id == id);
            if (deleted != null)
                throw new ArgumentException($"「{server.Name}」需要跳板机「{deleted.Name}」，请同时勾选它或它所在的分组。");
        }
        next.CollectVlessNodes();
        Commit(next);
    }

    private void Delete(JsonElement args, bool group)
    {
        var next = Workspace.Copy();
        var removed = new HashSet<Guid>();
        if (group)
        {
            var groups = args.TryGetProperty("groupIds", out var selected)
                ? selected.EnumerateArray().Select(x => x.GetGuid()).ToHashSet()
                : new HashSet<Guid> { Id(args) ?? throw new ArgumentException("请选择分组。") };
            if (args.TryGetProperty("serverIds", out var rows))
                removed.UnionWith(rows.EnumerateArray().Select(x => x.GetGuid()));
            if (groups.Count == 0 || next.Groups.Count(g => groups.Contains(g.Id)) != groups.Count ||
                next.Servers.Count(s => removed.Contains(s.Id)) != removed.Count)
                throw new ArgumentException("请重新选择要删除的分组和连接。");
            if (!Flag(args, "includeChildren") && (next.Groups.Any(g => g.ParentId is Guid p && groups.Contains(p)) ||
                next.Servers.Any(s => s.GroupId is Guid p && groups.Contains(p))))
                throw new ArgumentException("请确认是否一并删除组内的连接和子分组。");
            var start = next.DeletedServers.Count;
            next.MoveToDeleted(removed, groups);
            removed.UnionWith(next.DeletedServers.Skip(start).Select(s => s.Id));
        }
        else
        {
            if (args.TryGetProperty("serverIds", out var ids))
                removed.UnionWith(ids.EnumerateArray().Select(x => x.GetGuid()));
            else removed.Add(Id(args) ?? throw new ArgumentException("请选择连接。"));
            if (removed.Count == 0 || next.Servers.Count(s => removed.Contains(s.Id)) != removed.Count)
                throw new ArgumentException("请重新选择要删除的连接。");
            next.MoveToDeleted(removed, new HashSet<Guid>());
        }
        if (next.Servers.Any(s => s.Route is { Kind: RouteKind.Jump, JumpId: Guid jump } && removed.Contains(jump)))
            throw new ArgumentException("有其他连接在使用所选的 SSH 跳板机，请先修改关联连接。");
        Commit(next);
    }

    private void Commit(Workspace next)
    {
        Current.Store.Save(next);
        Current.Workspace = next;
    }

    private static bool SameCredential(ServerProfile previous, ServerProfile next)
    {
        if (previous.Protocol != next.Protocol || previous.Port != next.Port || previous.Username != next.Username) return false;
        // The portable RDP credential identity ignores brackets and SSH-only fields.
        var host = previous.Host.Trim();
        if (previous.Protocol == ProtocolKind.Rdp)
            return host.TrimStart('[').TrimEnd(']').Equals(next.Host, StringComparison.OrdinalIgnoreCase);
        return host.Equals(next.Host, StringComparison.OrdinalIgnoreCase) && previous.Authentication == next.Authentication &&
            previous.ManagedKeyId == next.ManagedKeyId && (previous.ManagedKeyId != null ||
                string.Equals(previous.KeyPath, next.KeyPath, StringComparison.OrdinalIgnoreCase));
    }

    private void SaveServer(JsonElement args)
    {
        var next = Workspace.Copy();
        var old = Id(args) is Guid id ? next.Servers.Find(s => s.Id == id) ?? throw new ArgumentException("连接不存在。") : null;
        var protocol = Text(args, "protocol")?.ToLowerInvariant() switch
        {
            "ssh" => ProtocolKind.Ssh, "rdp" => ProtocolKind.Rdp, null => old?.Protocol ?? ProtocolKind.Ssh,
            _ => throw new ArgumentException("请选择 SSH 或 RDP。")
        };
        var host = ServerProfile.NormalizeHost(Text(args, "host") ?? old?.Host ?? "");
        var port = Number(args, "port") ?? old?.Port ?? (protocol == ProtocolKind.Rdp ? 3389 : 22);
        if (port is < 1 or > 65535) throw new ArgumentException("端口须在 1 到 65535 之间。");
        var username = Text(args, "username") ?? old?.Username ?? "";
        if (username != old?.Username) username = username.Trim();
        if (username.Any(char.IsControl) || protocol == ProtocolKind.Ssh && string.IsNullOrWhiteSpace(username))
            throw new ArgumentException("请填写有效的用户名。");
        var groupId = Id(args, "groupId", old?.GroupId);
        if (groupId != null && next.Groups.All(g => g.Id != groupId)) throw new ArgumentException("分组不存在。");
        var encoding = Text(args, "encoding") ?? old?.Encoding ?? "utf-8";
        if (encoding != old?.Encoding) _ = TerminalEncodings.Get(encoding);
        var display = old?.RdpDisplay;
        if (args.TryGetProperty("rdpDisplay", out var size))
        {
            display = size.ValueKind == JsonValueKind.Null ? null :
                new RdpDisplaySettings(Number(size, "width"), Number(size, "height"), Flag(size, "fullScreen"));
            display?.Validate();
        }

        var password = Text(args, "password");
        var clear = Flag(args, "clearPassword");
        if (clear && !string.IsNullOrEmpty(password)) throw new ArgumentException("不能同时清除和设置密码。");
        if (protocol == ProtocolKind.Rdp && !string.IsNullOrEmpty(password) && string.IsNullOrWhiteSpace(username))
            throw new ArgumentException("保存远程桌面密码前，请填写用户名。");
        var requested = Text(args, "authentication");
        if (requested is not (null or "password" or "privateKey")) throw new ArgumentException("不支持此认证方式。");
        var key = Id(args, "managedKeyId", protocol == ProtocolKind.Ssh && requested != "password" ? old?.ManagedKeyId : null);
        if (key is Guid keyId && (!Keys.Entries.ContainsKey(keyId) || protocol != ProtocolKind.Ssh || requested == "password"))
            throw new ArgumentException("请为 SSH 连接选择已有的托管私钥。");
        // External key paths carried by an older backup can be preserved, never supplied over the bridge.
        var keepExternal = old is { Authentication: AuthenticationKind.PrivateKey, ManagedKeyId: null } &&
            key == null && protocol == ProtocolKind.Ssh && string.IsNullOrEmpty(password) && requested != "password";
        var auth = key != null || keepExternal ? AuthenticationKind.PrivateKey : AuthenticationKind.Password;
        if (auth == AuthenticationKind.PrivateKey && !string.IsNullOrEmpty(password))
            throw new ArgumentException("选择私钥后请留空登录密码。");
        if (auth == AuthenticationKind.Password && requested == "privateKey")
            throw new ArgumentException("请选择托管私钥。");

        var profile = (old ?? new ServerProfile(Guid.NewGuid(), "", host, port, username)) with
        {
            Name = Name(args, old?.Name ?? host), Host = host, Port = port, Username = username, Protocol = protocol,
            GroupId = groupId, Encoding = encoding, RdpDisplay = display, Notes = Text(args, "notes") ?? old?.Notes,
            Authentication = auth, ManagedKeyId = key, KeyPath = keepExternal ? old?.KeyPath : null
        };
        profile = WithNetwork(profile, args);
        if (old == null) next.Servers.Add(profile);
        else next.Servers[next.Servers.IndexOf(old)] = profile;

        if (profile.Route?.Kind == RouteKind.Vless) next.CollectVlessNodes();

        // A blank password preserves only the same identity. It never follows a change of host, user or protocol.
        var changed = old != null && !SameCredential(old, profile);
        Current.Store.Save(next);
        try
        {
            if (!string.IsNullOrEmpty(password)) Credentials.Save(profile, password);
            else if (clear) Credentials.Forget(profile);
            if (changed) Credentials.Forget(old!);
        }
        catch
        {
            Current.Store.Save(Workspace);
            throw;
        }
        Current.Workspace = next;
    }
}
