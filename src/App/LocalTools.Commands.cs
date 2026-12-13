using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public sealed record ShortcutGroup(string Id, string Name);
public sealed record LibraryMerge(int Added, int AddedGroups, int Duplicates, int Skipped);

public sealed partial class LocalTools
{
    private sealed record Library(List<ShortcutGroup> Groups, List<SavedCommand> Items, string Selected, int Width, int Height);
    private Library library = new([], [], "", 257, 328);
    private string libraryPath = "";
    private bool libraryBlocked;
    private Dictionary<Guid, long> recent = [];
    public IReadOnlyList<ShortcutGroup> Groups => library.Groups;
    public string SelectedGroup => library.Selected;
    public int SidebarWidth => Math.Clamp(library.Width, 175, 420);
    public int BottomHeight => Math.Clamp(library.Height, 135, 720);
    public event Action? LibraryChanged;

    private void LoadLibrary(string directory)
    {
        libraryPath = Path.Combine(directory, "command-library" + WorkspaceFiles.Extension(Vault));
        try
        {
            if (File.Exists(libraryPath))
            {
                library = WorkspaceFiles.Read<Library>(libraryPath, Vault);
            }
            else if (data.Snippets.Count > 0)
                library = new([new("personal", "我的命令")], data.Snippets.Select((s, i) => s with
                { Id = $"local:legacy:{i}", GroupId = "personal" }).ToList(), "personal", 215, 260);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or CryptographicException or InvalidDataException)
        {
            libraryBlocked = true;
            LoadError = Ui.T("无法读取本机快捷命令，已保留原文件并停止覆盖。");
        }
        try
        {
            string recentPath = Path.Combine(directory, "recent" + WorkspaceFiles.Extension(Vault));
            if (File.Exists(recentPath))
                recent = WorkspaceFiles.Read<Dictionary<Guid, long>>(recentPath, Vault);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { recent = []; }
    }

    public long LastVisit(Guid id) => recent.GetValueOrDefault(id);

    public void ClearVisits()
    {
        var empty = new Dictionary<Guid, long>();
        WorkspaceFiles.Write(Path.Combine(DataDirectory, "recent" + WorkspaceFiles.Extension(Vault)), empty, Vault);
        recent = empty;
    }

    public void RecordVisit(Guid id)
    {
        recent[id] = DateTime.UtcNow.Ticks;
        WorkspaceFiles.Write(Path.Combine(Path.GetDirectoryName(path)!, "recent" + WorkspaceFiles.Extension(Vault)), recent, Vault);
    }

    private void CommitLibrary(Library updated, bool notify = true)
    {
        if (libraryBlocked) throw new IOException(Ui.T("原命令库暂时无法解密，未覆盖。"));
        WorkspaceFiles.Write(libraryPath, updated, Vault);
        library = updated;
        if (notify) LibraryChanged?.Invoke();
    }

    public LibraryMerge Merge(LegacyCommandSet incoming)
    {
        List<ShortcutGroup> groups = [.. library.Groups];
        List<SavedCommand> items = [.. library.Items];
        HashSet<string> knownGroups = groups.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        HashSet<(string, string)> knownItems = items.Select(x => (x.SourceGroupId ?? x.GroupId, x.SourceId ?? x.Id)).ToHashSet();
        int added = 0, duplicates = 0;
        foreach (var group in incoming.Groups)
        {
            if (knownGroups.Add(group.Id)) groups.Add(new(group.Id, group.Name));
            foreach (var cmd in group.Items)
            {
                if (!knownItems.Add((group.Id, cmd.Id))) { duplicates++; continue; }
                items.Add(new(cmd.Name, cmd.Text, cmd.Id, group.Id, cmd.AppendReturn));
                added++;
            }
        }
        int newGroups = groups.Count - library.Groups.Count;
        if (added > 0 || newGroups > 0)
        {
            var selected = library.Selected;
            if (library.Groups.All(g => !g.Id.StartsWith("fs:", StringComparison.Ordinal)) && knownGroups.Contains(incoming.Selected))
                selected = incoming.Selected;
            if (!knownGroups.Contains(selected)) selected = groups.FirstOrDefault()?.Id ?? "";
            bool first = !library.Groups.Any(g => g.Id.StartsWith("fs:", StringComparison.Ordinal));
            CommitLibrary(new(groups, items, selected,
                first && incoming.SidebarWidth >= 175 ? incoming.SidebarWidth : library.Width,
                first && incoming.BottomHeight >= 135 ? incoming.BottomHeight : library.Height));
        }
        return new(added, newGroups, duplicates, incoming.Skipped);
    }

    public void SelectGroup(string id)
    {
        if (library.Selected != id && library.Groups.Any(group => group.Id == id))
            CommitLibrary(library with { Selected = id }, notify: false);
    }

    public void AddGroup(string name)
    {
        var id = Guid.NewGuid().ToString("N");
        CommitLibrary(library with { Groups = [.. library.Groups, new ShortcutGroup(id, name)], Selected = id });
    }

    public void RenameGroup(ShortcutGroup group, string name) =>
        CommitLibrary(library with { Groups = library.Groups.Select(g => g.Id == group.Id ? g with { Name = name } : g).ToList() });

    public void RemoveGroup(ShortcutGroup group)
    {
        if (library.Items.Any(item => item.GroupId == group.Id)) throw new IOException(Ui.T("请先移走或删除组内命令。"));
        var groups = library.Groups.Where(g => g.Id != group.Id).ToList();
        CommitLibrary(library with { Groups = groups, Selected = groups.FirstOrDefault()?.Id ?? "" });
    }

    public SavedCommand SetSnippet(SavedCommand command)
    {
        List<ShortcutGroup> groups = [.. library.Groups];
        var id = command.GroupId;
        if (groups.All(group => group.Id != id)) groups.Add(new ShortcutGroup(id, "我的命令"));
        List<SavedCommand> items = [.. library.Items];
        int index = command.Id.Length == 0 ? -1 : items.FindIndex(s => s.Id == command.Id && s.GroupId == command.GroupId);
        if (index >= 0) items[index] = command;
        else
        {
            command = command with { Id = Guid.NewGuid().ToString("N") };
            items.Add(command);
        }
        CommitLibrary(new(groups, items, id, library.Width, library.Height));
        return command;
    }

    public void DeleteSnippet(SavedCommand command) => CommitLibrary(library with
        { Items = library.Items.Where(item => item.Id != command.Id || item.GroupId != command.GroupId).ToList() });

    public void MoveSnippet(SavedCommand command, string destination)
    {
        var index = library.Items.FindIndex(x => x.GroupId == command.GroupId && x.Id == command.Id);
        if (index < 0 || destination == command.GroupId || !library.Groups.Any(g => g.Id == destination)) return;
        var current = library.Items[index];
        var id = library.Items.Any(x => x.GroupId == destination && x.Id == current.Id) ? Guid.NewGuid().ToString("N") : current.Id;
        List<SavedCommand> items = [.. library.Items];
        items.RemoveAt(index);
        items.Add(current with { GroupId = destination, Id = id, SourceGroupId = current.SourceGroupId ?? current.GroupId, SourceId = current.SourceId ?? current.Id });
        CommitLibrary(library with { Items = items });
    }
}
