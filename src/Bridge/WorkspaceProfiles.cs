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

    private void Delete(JsonElement args, bool group)
    {
        var id = Id(args) ?? throw new ArgumentException("请选择记录。");
        var next = Workspace.Copy();
        if (group)
        {
            if (next.Groups.All(g => g.Id != id)) throw new ArgumentException("分组不存在。");
            if (next.Groups.Any(g => g.ParentId == id) || next.Servers.Any(s => s.GroupId == id))
                throw new ArgumentException("请先移走或删除组内的连接和子分组。");
            next.MoveToDeleted(new HashSet<Guid>(), new HashSet<Guid> { id });
        }
        else
        {
            if (next.Servers.All(s => s.Id != id)) throw new ArgumentException("连接不存在。");
            next.MoveToDeleted(new HashSet<Guid> { id }, new HashSet<Guid>());
        }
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
        if (old == null) next.Servers.Add(profile);
        else next.Servers[next.Servers.IndexOf(old)] = profile;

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
