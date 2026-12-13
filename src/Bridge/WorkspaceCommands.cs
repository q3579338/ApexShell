using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class WorkspaceHost
{
    // Desktop.LocalTools uses PascalCase inside the vault, independent of the bridge wire format.
    private sealed class WorkspaceCommands
    {
        private sealed record Group(string Id, string Name)
        {
            [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
        }

        private sealed record Command(string Name, string Text, string Id = "", string GroupId = "personal",
            bool AppendReturn = true, string? SourceGroupId = null, string? SourceId = null)
        {
            [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
        }

        private sealed record Library(List<Group> Groups, List<Command> Items, string Selected, int Width, int Height)
        {
            [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
        }

        private sealed record Legacy(List<Command>? Snippets);
        private readonly string path;
        private readonly PortableVault vault;
        private byte[]? libraryHash;
        private Library library = new([], [], "", 257, 328);
        public string? Error { get; }
        public object[] Items => library.Items.Select(c => new { c.Id, c.GroupId, c.Name, c.Text, c.AppendReturn }).ToArray();
        public object[] Groups => library.Groups.Select(g => new { g.Id, g.Name }).ToArray();
        public int Count => library.Items.Count;
        public object Layout => new { library.Selected, library.Width, library.Height };

        public WorkspaceCommands(string directory, PortableVault vault)
        {
            this.vault = vault;
            path = Path.Combine(directory, "command-library.apx");
            try
            {
                var legacy = Path.Combine(directory, "local-tools.apx");
                if (File.Exists(path))
                {
                    var loaded = Read<Library>(path);
                    if (loaded.Groups == null || loaded.Items == null ||
                        loaded.Groups.Any(g => g == null || string.IsNullOrEmpty(g.Id) || g.Name == null) ||
                        loaded.Items.Any(c => c == null || string.IsNullOrEmpty(c.Id) || c.GroupId == null || c.Name == null || c.Text == null))
                        throw new InvalidDataException();
                    library = loaded;
                }
                else if (File.Exists(legacy) && Read<Legacy>(legacy).Snippets is { Count: > 0 } items)
                {
                    if (items.Any(c => c == null || c.Name == null || c.Text == null)) throw new InvalidDataException();
                    library = new([new("personal", "我的命令")], items.Select((c, i) =>
                        c with { Id = $"local:legacy:{i}", GroupId = "personal" }).ToList(), "personal", 215, 260);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                Error = "无法读取快捷命令，已保留原文件并停止覆盖。";
            }
        }

        private T Read<T>(string file) where T : class
        {
            var data = File.ReadAllBytes(file);
            if (file == path) libraryHash = SHA256.HashData(data);
            var plain = vault.Unprotect(data, Path.GetFileName(file));
            try { return JsonSerializer.Deserialize<T>(plain) ?? throw new InvalidDataException(); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }

        public (int NewGroups, int NewCommands, int Duplicates) PreviewFinalShell(LegacyCommandSet incoming) =>
            MergeFinalShell(incoming, apply: false);

        public void ImportFinalShell(LegacyCommandSet incoming) => MergeFinalShell(incoming, apply: true);

        private (int NewGroups, int NewCommands, int Duplicates) MergeFinalShell(LegacyCommandSet incoming, bool apply)
        {
            if (Error != null) throw new IOException(Error);
            var groups = library.Groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
            var sources = library.Items.Select(c => (c.SourceGroupId ?? c.GroupId, c.SourceId ?? c.Id)).ToHashSet();
            // Moving a shortcut preserves its original identity but may occupy a different group's local ID.
            var moved = library.Items.Where(c => c.SourceGroupId != null || c.SourceId != null)
                .Select(c => (c.GroupId, c.Id)).ToHashSet();
            var next = apply ? library with { Groups = [.. library.Groups], Items = [.. library.Items] } : null;
            int addedGroups = 0, added = 0, duplicates = 0;
            foreach (var group in incoming.Groups)
            {
                if (groups.Add(group.Id))
                {
                    addedGroups++;
                    next?.Groups.Add(new(group.Id, group.Name));
                }
                foreach (var item in group.Items)
                {
                    if (!sources.Add((group.Id, item.Id))) { duplicates++; continue; }
                    added++;
                    if (next == null) continue;
                    next.Items.Add(moved.Contains((group.Id, item.Id))
                        ? new(item.Name, item.Text, Guid.NewGuid().ToString("N"), group.Id, item.AppendReturn, group.Id, item.Id)
                        : new(item.Name, item.Text, item.Id, group.Id, item.AppendReturn));
                }
            }
            if (next != null && (addedGroups > 0 || added > 0))
            {
                bool first = !library.Groups.Any(g => g.Id.StartsWith("fs:", StringComparison.Ordinal));
                var selected = first && groups.Contains(incoming.Selected) ? incoming.Selected : library.Selected;
                next = next with
                {
                    Selected = groups.Contains(selected) ? selected : next.Groups.FirstOrDefault()?.Id ?? "",
                    Width = first && incoming.SidebarWidth >= 175 ? incoming.SidebarWidth : library.Width,
                    Height = first && incoming.BottomHeight >= 135 ? incoming.BottomHeight : library.Height
                };
                Save(next);
                library = next;
            }
            return (addedGroups, added, duplicates);
        }

        public void Edit(string method, JsonElement args)
        {
            if (Error != null) throw new IOException(Error);
            var next = library with { Groups = [.. library.Groups], Items = [.. library.Items] };
            var id = Text(args, "id");
            if (method is "commandGroup.save" or "commandGroup.delete")
            {
                var index = next.Groups.FindIndex(g => g.Id == id);
                if (method == "commandGroup.delete")
                {
                    if (index < 0) throw new ArgumentException("命令分组不存在。");
                    if (next.Items.Any(c => c.GroupId == id)) throw new ArgumentException("请先移走或删除组内命令。");
                    next.Groups.RemoveAt(index);
                    if (next.Selected == id) next = next with { Selected = next.Groups.FirstOrDefault()?.Id ?? "" };
                }
                else if (string.IsNullOrEmpty(id))
                {
                    id = Guid.NewGuid().ToString("N");
                    next.Groups.Add(new(id, Name(args)));
                    next = next with { Selected = id };
                }
                else if (index >= 0) next.Groups[index] = next.Groups[index] with { Name = Name(args) };
                else throw new ArgumentException("命令分组不存在。");
            }
            else
            {
                var group = Text(args, "groupId");
                if (string.IsNullOrEmpty(group))
                    group = next.Groups.Find(g => g.Id == next.Selected)?.Id ?? next.Groups.FirstOrDefault()?.Id ?? "personal";
                var original = Text(args, "originalGroupId") ?? group;
                int index = next.Items.FindIndex(c => c.Id == id && c.GroupId == original);
                if (index < 0 && (!string.IsNullOrEmpty(id) || method == "command.delete"))
                    throw new ArgumentException("快捷命令不存在。");
                if (method == "command.delete") next.Items.RemoveAt(index);
                else
                {
                    if (next.Groups.Count == 0 && group == "personal") next.Groups.Add(new("personal", "我的命令"));
                    if (next.Groups.All(g => g.Id != group)) throw new ArgumentException("命令分组不存在。");
                    var previous = index < 0 ? new Command("", "", Guid.NewGuid().ToString("N"), group) : next.Items[index];
                    var text = Text(args, "text") ?? previous.Text;
                    if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("请输入命令内容。");
                    var command = previous with
                    {
                        Name = Name(args, previous.Name), Text = text, GroupId = group,
                        AppendReturn = Flag(args, "appendReturn", previous.AppendReturn)
                    };
                    if (previous.GroupId != group) command = command with
                    {
                        Id = next.Items.Any(c => c.Id == previous.Id && c.GroupId == group) ? Guid.NewGuid().ToString("N") : previous.Id,
                        SourceGroupId = previous.SourceGroupId ?? previous.GroupId, SourceId = previous.SourceId ?? previous.Id
                    };
                    if (index < 0) next.Items.Add(command);
                    else next.Items[index] = command;
                    next = next with { Selected = group };
                }
            }
            Save(next);
            library = next;
        }

        private void Save(Library value)
        {
            var plain = JsonSerializer.SerializeToUtf8Bytes(value);
            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                var encrypted = vault.Protect(plain, Path.GetFileName(path));
                var hash = SHA256.HashData(encrypted);
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(encrypted);
                    file.Flush(true);
                }
                if (libraryHash == null) File.Move(temp, path);
                else
                {
                    // Do not replace a library changed or damaged since this session read it.
                    if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("快捷命令库不能使用链接。");
                    using (var current = File.OpenRead(path))
                        if (!SHA256.HashData(current).AsSpan().SequenceEqual(libraryHash))
                            throw new IOException("快捷命令库已更改，请重新打开工作区。");
                    File.Replace(temp, path, path + ".bak");
                }
                libraryHash = hash;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
