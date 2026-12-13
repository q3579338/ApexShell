using System.Text.Json;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class WorkspaceHost
{
    // Only the unlocked session owns these records. Other windows receive a handle and counts.
    private sealed record DirectorySelection(Guid[] Groups, Guid[] Servers, bool Cut)
    {
        public Guid Token { get; } = Guid.NewGuid();
        public required ServerGroup[] Folders { get; init; }
        public required ServerProfile[] Profiles { get; init; }
        public object Summary => new { Token, Cut, GroupCount = Folders.Length, ServerCount = Profiles.Length };
    }

    private DirectorySelection DirectoryItems(Guid[] groupIds, Guid[] serverIds, bool cut)
    {
        var folders = groupIds.ToHashSet();
        var servers = serverIds.ToHashSet();
        if (folders.Count + servers.Count == 0 ||
            Workspace.Groups.Count(g => folders.Contains(g.Id)) != folders.Count ||
            Workspace.Servers.Count(s => servers.Contains(s.Id)) != servers.Count)
            throw new ArgumentException("源项目已改变，请重新选择。");
        var children = Workspace.Groups.ToLookup(g => g.ParentId);
        var pending = new Queue<Guid>(folders);
        while (pending.TryDequeue(out var id))
            foreach (var child in children[id])
                if (folders.Add(child.Id)) pending.Enqueue(child.Id);
        return new(groupIds, serverIds, cut)
        {
            Folders = Workspace.Groups.Where(g => folders.Contains(g.Id)).ToArray(),
            Profiles = Workspace.Servers.Where(s => servers.Contains(s.Id) || s.GroupId is Guid parent && folders.Contains(parent)).ToArray()
        };
    }

    private object StageConnections(JsonElement args)
    {
        static Guid[] Selection(JsonElement args, string field) =>
            args.TryGetProperty(field, out var list) ? list.EnumerateArray().Select(p => p.GetGuid()).Distinct().ToArray() : [];
        var current = Current;
        var source = DirectoryItems(Selection(args, "groupIds"), Selection(args, "serverIds"), Flag(args, "cut"));
        current.Selection = source;
        return source.Summary;
    }

    private void PasteConnections(JsonElement args)
    {
        var clip = Current.Selection;
        if (clip == null || Id(args, "token") != clip.Token)
            throw new ArgumentException("待粘贴的项目已改变，请重新选择。");
        var target = Id(args, "groupId");
        if (target is Guid dest && !Workspace.Groups.Any(g => g.Id == dest))
            throw new ArgumentException("目标分组不存在。");

        // Verify the entire subtree. Adding a connection from another window must not
        // silently change the contents of a pending cut or copy operation.
        var live = DirectoryItems(clip.Groups, clip.Servers, clip.Cut);
        if (!clip.Folders.SequenceEqual(live.Folders) || !clip.Profiles.SequenceEqual(live.Profiles))
            throw new ArgumentException("源项目已改变，请重新选择。");
        var groups = live.Folders.ToDictionary(g => g.Id, g => clip.Cut ? g.Id : Guid.NewGuid());
        var servers = live.Profiles.ToDictionary(s => s.Id, s => clip.Cut ? s.Id : Guid.NewGuid());
        if (clip.Cut && target is Guid to && groups.ContainsKey(to))
            throw new ArgumentException("不能将分组移入自身或其子分组。");
        Guid? Parent(Guid? id) => id is Guid p && groups.TryGetValue(p, out var mapped) ? mapped : target;

        var next = Workspace.Copy();
        if (clip.Cut)
        {
            next.Groups.RemoveAll(g => groups.ContainsKey(g.Id));
            next.Servers.RemoveAll(s => servers.ContainsKey(s.Id));
        }

        var used = new Dictionary<(Guid Parent, bool Folder), HashSet<string>>();
        HashSet<string> Names(Guid? parent, bool folder)
        {
            var key = (parent ?? Guid.Empty, folder);
            if (!used.TryGetValue(key, out var names)) used[key] = names = new(StringComparer.OrdinalIgnoreCase);
            return names;
        }
        foreach (var g in next.Groups) Names(g.ParentId, true).Add(g.Name);
        foreach (var s in next.Servers) Names(s.GroupId, false).Add(s.Name);
        static string Unique(string name, HashSet<string> taken)
        {
            if (taken.Add(name)) return name;
            int suffix = 2;
            while (!taken.Add($"{name} ({suffix})")) suffix++;
            return $"{name} ({suffix})";
        }
        foreach (var g in live.Folders)
        {
            var parent = Parent(g.ParentId);
            next.Groups.Add(g with { Id = groups[g.Id], ParentId = parent, ImportId = clip.Cut ? g.ImportId : null,
                Name = Unique(g.Name, Names(parent, true)) });
        }
        foreach (var s in live.Profiles)
        {
            var parent = Parent(s.GroupId);
            var route = s.Route;
            if (route?.JumpId is Guid jump && servers.TryGetValue(jump, out var mapped))
                route = route with { JumpId = mapped };
            next.Servers.Add(s with { Id = servers[s.Id], GroupId = parent, Route = route,
                ImportId = clip.Cut ? s.ImportId : null, Name = Unique(s.Name, Names(parent, false)) });
        }
        Commit(next);
        if (clip.Cut) Current.Selection = null;
    }
}
