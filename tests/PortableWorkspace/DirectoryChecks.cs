using System.Text.Json;
using ApexShell.Bridge;
using SshWorkbench.Core;

internal static partial class Program
{
    private static void ConnectionClipboardChecks(string root)
    {
        using var host = new WorkspaceHost(Path.Combine(root, "directory"));
        var created = Call(host, "workspace.create", new { name = "Directory" });
        Guid Group(string name, Guid? parentId = null)
        {
            Call(host, "group.save", new { name, parentId });
            return host.Workspace.Groups.Last().Id;
        }
        Guid Server(string name, Guid? groupId = null, string protocol = "ssh")
        {
            Call(host, "server.save", new { name, groupId, protocol, host = "demo.invalid", username = "demo", password = Password });
            return host.Workspace.Servers.Last().Id;
        }
        Guid Stage(Guid[] groupIds, Guid[] serverIds, bool cut = false)
        {
            var clip = Call(host, "connection.stage", new { groupIds, serverIds, cut });
            Check(clip.EnumerateObject().Count() == 4, "clipboard never exposes connection records");
            return clip.GetProperty("token").GetGuid();
        }
        JsonElement Paste(Guid token, Guid? groupId = null) => Call(host, "connection.paste", new { token, groupId });
        var team = Group("Team");
        var child = Group("Child", team);
        var jump = Server("Jump", child);
        var target = Server("Target", team);
        Call(host, "server.save", new { id = target, network = new { kind = "jump", jumpId = jump } });
        var desktop = Server("Desktop", child, "rdp");
        var separate = Server("Separate");
        var selection = Stage([team, child], [desktop, desktop]);
        var state = Paste(selection);
        var copy = host.Workspace.Groups.Single(g => g.Name == "Team (2)");
        var nested = host.Workspace.Groups.Single(g => g.ParentId == copy.Id);
        var copiedVia = host.Workspace.Servers.Single(s => s.GroupId == copy.Id);
        var copiedJump = host.Workspace.Servers.Single(s => s.GroupId == nested.Id && s.Protocol == ProtocolKind.Ssh);
        Check(host.Workspace.Servers.Count == 7 && host.Workspace.Groups.Count == 4, "copy subtree once for overlapping selection");
        Check(copiedVia.Route?.JumpId == copiedJump.Id && copiedJump.Id != jump, "remap internal jump");
        Check(state.GetProperty("clipboard").GetProperty("token").GetGuid() == selection, "repeat copy");
        Check(state.GetProperty("servers").EnumerateArray().Where(s => s.GetProperty("groupId").ValueKind != JsonValueKind.Null)
            .All(s => s.GetProperty("hasPassword").GetBoolean() == new[] { target, jump, desktop }.Contains(s.GetProperty("id").GetGuid())),
            "new connections do not inherit saved passwords");
        Paste(selection);
        Check(host.Workspace.Groups.Any(g => g.Name == "Team (3)"), "repeat names are unique");
        var cut = Stage([team], [separate], true);
        Reject<ArgumentException>(() => Paste(selection), "reject other window's old clipboard token");
        Reject<ArgumentException>(() => Paste(cut, child), "cut into child blocked");
        Reject<ArgumentException>(() => Paste(cut, team), "cut into self blocked");
        var moved = Paste(cut, copy.Id);
        Check(moved.GetProperty("clipboard").ValueKind == JsonValueKind.Null &&
              host.Workspace.Groups.Single(g => g.Id == team).ParentId == copy.Id &&
              host.Workspace.Servers.Single(s => s.Id == separate).GroupId == copy.Id &&
              moved.GetProperty("servers").EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == desktop).GetProperty("hasPassword").GetBoolean(),
              "cut once, retain identity and credentials");
        Reject<ArgumentException>(() => Paste(cut), "cut consumed");
        var stale = Stage([child], [], true);
        var later = Server("Added later", child);
        Reject<ArgumentException>(() => Paste(stale), "subtree changed after cut");
        Reject<ArgumentException>(() => Stage([], []), "no selection");
        Reject<ArgumentException>(() => Stage([Guid.NewGuid()], []), "unknown folder");
        var fresh = Stage([team], [separate]);
        Reject<ArgumentException>(() => Paste(fresh, Guid.NewGuid()), "stale destination");
        var before = host.Workspace.Servers.Count;
        Reject<ArgumentException>(() => Call(host, "group.delete", new { groupIds = new[] { child }, serverIds = new[] { separate }, includeChildren = true }),
            "mixed delete cannot break existing jump");
        Check(before == host.Workspace.Servers.Count, "failed operation atomic");
        Call(host, "server.delete", new { id = later });
        state = Call(host, "group.delete", new { groupIds = new[] { team, child }, serverIds = new[] { separate }, includeChildren = true });
        var trash = state.GetProperty("trash");
        var items = trash.EnumerateArray().Single(g => g.GetProperty("id").GetGuid() == team).GetProperty("contents");
        Check(trash.GetArrayLength() == 3 && items.GetArrayLength() == 4 &&
              items.EnumerateArray().Any(c => c.GetProperty("name").GetString() == "Desktop" && c.GetProperty("depth").GetInt32() == 2),
              "trash preview includes same-removal descendants only");
        Call(host, "trash.restore", new { ids = new[] { team, separate } });
        Check(host.Workspace.DeletedServers.Single().Id == later, "earlier deletion still in trash");
        Stage([team], []);
        Call(host,"workspace.lock");
        var next = Call(host, "workspace.unlock", new { id = Id(created) });
        Check(next.GetProperty("clipboard").ValueKind == JsonValueKind.Null, "clipboard cleared on workspace lock");
        Console.WriteLine("PASS cross-window connection clipboard, jump remapping, mixed selection, stale data and trash preview.");
    }
}
