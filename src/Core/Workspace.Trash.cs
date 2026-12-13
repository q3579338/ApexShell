namespace SshWorkbench.Core;

public sealed partial class Workspace
{
    // Items removed together share one unique timestamp. Earlier independent deletions
    // must not come back merely because their old parent is later removed and restored.
    public bool SameRemoval(Guid id, Guid parent) =>
        DeletedAt.TryGetValue(id, out var childTime) &&
        DeletedAt.TryGetValue(parent, out var parentTime) && childTime == parentTime;

    private HashSet<Guid> Subtree(IEnumerable<ServerGroup> source, IReadOnlySet<Guid> roots, bool deleted)
    {
        var children = source.ToLookup(g => g.ParentId);
        var ids = source.Where(g => roots.Contains(g.Id)).Select(g => g.Id).ToHashSet();
        var queue = new Queue<Guid>(ids);
        while (queue.TryDequeue(out var parent))
            foreach (var child in children[parent])
                if ((!deleted || SameRemoval(child.Id, parent)) && ids.Add(child.Id))
                    queue.Enqueue(child.Id);
        return ids;
    }

    public void MoveToDeleted(IReadOnlySet<Guid> serverIds, IReadOnlySet<Guid> groupIds)
    {
        var groups = Subtree(Groups, groupIds, false);
        var servers = Servers.Where(s => serverIds.Contains(s.Id) || s.GroupId is Guid parent && groups.Contains(parent))
            .Select(s => s.Id).ToHashSet();
        var when = DateTimeOffset.UtcNow;
        while (DeletedAt.ContainsValue(when)) when = when.AddTicks(1);
        foreach (var id in servers.Concat(groups)) DeletedAt[id] = when;
        DeletedGroups.AddRange(Groups.Where(g => groups.Contains(g.Id)));
        DeletedServers.AddRange(Servers.Where(s => servers.Contains(s.Id)));
        Groups.RemoveAll(g => groups.Contains(g.Id));
        Servers.RemoveAll(s => servers.Contains(s.Id));
    }

    public int RestoreDeleted(IReadOnlySet<Guid> serverIds, IReadOnlySet<Guid> groupIds) =>
        RestoreDeleted(serverIds, groupIds, out _);

    public int RestoreDeleted(IReadOnlySet<Guid> serverIds, IReadOnlySet<Guid> groupIds, out int requested)
    {
        var groups = Subtree(DeletedGroups, groupIds, true);
        var servers = DeletedServers.Where(s => serverIds.Contains(s.Id) ||
            s.GroupId is Guid parent && groups.Contains(parent) && SameRemoval(s.Id, parent)).ToArray();
        var deleted = DeletedGroups.ToDictionary(g => g.Id);
        // Restoring one nested row also restores its path, but not its siblings.
        var paths = new Queue<Guid>(groups);
        foreach (var server in servers)
            if (server.GroupId is Guid parent && deleted.ContainsKey(parent) && groups.Add(parent))
                paths.Enqueue(parent);
        while (paths.TryDequeue(out var id))
            if (deleted[id].ParentId is Guid parent && deleted.ContainsKey(parent) && groups.Add(parent))
                paths.Enqueue(parent);
        requested = groups.Count + servers.Length;

        var children = groups.Select(id => deleted[id]).ToLookup(g => g.ParentId);
        var ready = new Queue<ServerGroup>(groups.Select(id => deleted[id])
            .Where(g => g.ParentId is not Guid parent || !deleted.ContainsKey(parent)));
        var live = Groups.Select(g => g.Id).ToHashSet();
        var names = Groups.ToLookup(g => g.ParentId);
        var occupied = new Dictionary<Guid, HashSet<string>>();
        var restoredGroups = new HashSet<Guid>();
        while (ready.TryDequeue(out var group))
        {
            if (live.Contains(group.Id)) continue;
            Guid? parent = group.ParentId is Guid id && live.Contains(id) ? id : null;
            if (!occupied.TryGetValue(parent ?? Guid.Empty, out var used))
                occupied[parent ?? Guid.Empty] = used = names[parent].Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // A conflicting parent blocks the entire branch. Never flatten its children.
            if (!used.Add(group.Name)) continue;
            Groups.Add(group with { ParentId = parent });
            live.Add(group.Id);
            restoredGroups.Add(group.Id);
            foreach (var child in children[group.Id]) ready.Enqueue(child);
        }

        var active = Servers.Select(s => s.Id).ToHashSet();
        var imports = Servers.Where(s => s.ImportId != null).Select(s => s.ImportId).ToHashSet();
        var restoredServers = new HashSet<Guid>();
        foreach (var server in servers)
        {
            if (server.GroupId is Guid id && deleted.ContainsKey(id) && !restoredGroups.Contains(id)) continue;
            if (active.Contains(server.Id) || (server.ImportId != null && !imports.Add(server.ImportId))) continue;
            Servers.Add(server with { GroupId = server.GroupId is Guid parent && live.Contains(parent) ? parent : null });
            active.Add(server.Id);
            restoredServers.Add(server.Id);
        }
        DeletedGroups.RemoveAll(g => restoredGroups.Contains(g.Id));
        DeletedServers.RemoveAll(s => restoredServers.Contains(s.Id));
        foreach (var id in restoredGroups.Concat(restoredServers)) DeletedAt.Remove(id);
        return restoredGroups.Count + restoredServers.Count;
    }
}
