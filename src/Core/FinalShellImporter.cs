using System.Globalization;
using System.Text.Json;

namespace SshWorkbench.Core;

public sealed record ImportResult(int Servers, int Groups, int Duplicates, int OtherProtocols, int Invalid, int NeedsAttention, int RemoteDesktops = 0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ServerProfile[]> PendingKeyGroups => PendingKeys.Values.ToArray();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, ServerProfile[]> PendingKeys { get; init; } = new Dictionary<string, ServerProfile[]>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ExistingKeyTarget> ExistingKeys { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ReferencedKeyFile> KeyFiles { get; init; } = [];
}

public sealed record ExistingKeyTarget(ServerProfile Server, string Reference, bool SameLogin);
public sealed record ReferencedKeyFile(string Reference, string Name, string File, string Directory);

public static class FinalShellImporter
{
    public const string MissingKeyNote = "连接前请选择本机私钥。";
    private sealed record Folder(string Id, string Name, string ParentId, string Location, long Order);
    private sealed record Entry(string Id, string Name, string Host, int Port, string User, string ParentId,
        string Location, AuthenticationKind Auth, string KeyReference, string KeyFile, string Encoding, long Order, bool Proxy, bool Forwards, ProtocolKind Protocol);

    public static ImportResult Import(string path, Workspace workspace, IReadOnlySet<Guid>? availableKeys = null)
    {
        var root = Path.GetFullPath(path);
        var conn = Path.Combine(root, "conn");
        if (Directory.Exists(conn) && (File.GetAttributes(conn) & FileAttributes.ReparsePoint) == 0) root = conn;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 32,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        var folders = new Dictionary<string, Folder>(StringComparer.Ordinal);
        var entries = new List<Entry>();
        int invalid = 0, other = 0, duplicates = 0, added = 0, newGroups = 0, attention = 0, desktops = 0;

        foreach (var fileName in Directory.EnumerateFiles(root, "*.json", options).Order(StringComparer.OrdinalIgnoreCase))
        {
            // The selected conn directory is authoritative. Backups and application settings are not connection lists.
            var relative = Path.GetRelativePath(root, fileName);
            var relativeParts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (relativeParts.Take(relativeParts.Length - 1).Any(IsApplicationDirectory)) continue;
            try
            {
                var file = new FileInfo(fileName);
                if (file.Length > 2_000_000) continue;
                using var stream = file.OpenRead();
                using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true });
                var record = json.RootElement;
                if (record.ValueKind != JsonValueKind.Object || Number(record, "delete_time") > 0) continue;
                var location = Path.GetDirectoryName(fileName)!;
                var name = Value(record, "name");
                var id = Value(record, "id");
                if (id.Length == 0) id = "file/" + relative.Replace('\\', '/');
                var parent = Value(record, "parent_id");
                var protocol = Value(record, "conection_type", "connection_type", "protocol");
                var host = Value(record, "host", "hostname");
                if (host.Length == 0)
                {
                    if (name.Length > 0 && file.Name.Contains("folder", StringComparison.OrdinalIgnoreCase))
                        folders.TryAdd(id, new Folder(id, name, parent, location, Number(record, "order")));
                    continue;
                }
                bool isRdp = protocol == "101" || protocol.Equals("rdp", StringComparison.OrdinalIgnoreCase);
                if (!isRdp && protocol.Length > 0 && protocol is not "100" && !protocol.Equals("ssh", StringComparison.OrdinalIgnoreCase))
                {
                    other++;
                    continue;
                }
                host = ServerProfile.NormalizeHost(host);
                var user = Value(record, "user_name", "username", "user");
                var portValue = Value(record, "port");
                var port = portValue.Length == 0 ? (isRdp ? 3389 : 22) : (int.TryParse(portValue, out int p) ? p : 0);
                if (port is < 1 or > 65535)
                {
                    invalid++;
                    continue;
                }
                var auth = !isRdp && Value(record, "authentication_type") == "2" ? AuthenticationKind.PrivateKey : AuthenticationKind.Password;
                bool proxy = Value(record, "proxy_id") is not ("" or "0" or "-1" or "null");
                bool forwards = record.TryGetProperty("port_forwarding_list", out var list) &&
                    list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0;
                entries.Add(new Entry(id, name.Length > 0 ? name : host, host, port, user, parent, location, auth, Value(record, "secret_key_id"),
                    Value(record, "private_key_path", "key_path", "identity_file"), TerminalEncodings.CanonicalName(Value(record, "terminal_encoding")), Number(record, "order"), proxy, forwards, isRdp ? ProtocolKind.Rdp : ProtocolKind.Ssh));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                invalid++;
            }
        }

        var folderByLocation = folders.Values.GroupBy(x => x.Location, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.OrdinalIgnoreCase);
        var resolved = new Dictionary<string, Guid?>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);

        Guid? GetOrAddGroup(string name, Guid? parent, string source)
        {
            var importId = "finalshell/group/" + source;
            if (workspace.DeletedGroups.Any(g => g.ImportId == importId)) return parent;
            var group = workspace.Groups.FirstOrDefault(x => x.ImportId == importId) ??
                workspace.Groups.FirstOrDefault(x => x.ParentId == parent && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (group is not null) return group.Id;
            group = new ServerGroup(Guid.NewGuid(), name, parent, importId);
            workspace.Groups.Add(group);
            newGroups++;
            return group.Id;
        }

        Guid? PhysicalGroup(string directory)
        {
            var relative = Path.GetRelativePath(root, directory);
            if (relative is "." or "") return null;
            Guid? parent = null;
            var current = root;
            foreach (var part in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                current = Path.Combine(current, part);
                parent = folderByLocation.TryGetValue(current, out var explicitId) && !visiting.Contains(explicitId)
                    ? ResolveGroup(explicitId)
                    : GetOrAddGroup(part, parent, "path/" + Path.GetRelativePath(root, current).Replace('\\', '/'));
            }
            return parent;
        }

        Guid? ResolveGroup(string id)
        {
            if (resolved.TryGetValue(id, out var existing)) return existing;
            if (!folders.TryGetValue(id, out var folder) || !visiting.Add(id)) return null;
            try
            {
                Guid? parent = ResolveGroup(folder.ParentId);
                if (parent is null && !folder.Location.Equals(root, StringComparison.OrdinalIgnoreCase))
                    parent = PhysicalGroup(Path.GetDirectoryName(folder.Location)!);
                var resolvedId = GetOrAddGroup(folder.Name, parent, id);
                resolved[id] = resolvedId;
                return resolvedId;
            }
            finally { visiting.Remove(id); }
        }

        foreach (var folder in folders.Values.OrderBy(x => x.Order).ThenBy(x => x.Name))
            ResolveGroup(folder.Id);

        var keyGroups = new Dictionary<string, List<ServerProfile>>(StringComparer.Ordinal);
        var pendingIds = new HashSet<Guid>();
        var existingKeys = new List<ExistingKeyTarget>();
        var files = new List<ReferencedKeyFile>();
        foreach (var entry in entries.OrderBy(x => x.Order).ThenBy(x => x.Name))
        {
            var group = ResolveGroup(entry.ParentId) ?? PhysicalGroup(entry.Location);
            var importId = "finalshell/server/" + entry.Id;
            if (workspace.DeletedServers.Any(x => x.ImportId == importId))
            {
                duplicates++;
                continue;
            }
            bool SameLogin(ServerProfile x) => x.Protocol == entry.Protocol && x.Port == entry.Port &&
                x.Host.Equals(entry.Host, StringComparison.OrdinalIgnoreCase) && x.Username == entry.User;
            var profile = workspace.Servers.FirstOrDefault(x => x.ImportId == importId) ??
                workspace.Servers.FirstOrDefault(x => SameLogin(x) && x.GroupId == group && x.Name.Equals(entry.Name, StringComparison.OrdinalIgnoreCase));
            if (profile is null)
            {
                var notes = new List<string>();
                if (entry.Auth == AuthenticationKind.PrivateKey) notes.Add(MissingKeyNote);
                if (entry.Protocol == ProtocolKind.Ssh && entry.User.Length == 0) notes.Add("连接前请填写 SSH 用户名。");
                if (entry.Proxy) notes.Add("原连接使用代理，请核对网络设置。");
                if (entry.Forwards) notes.Add("原连接包含端口转发，请重新配置规则。");
                if (notes.Any(n => n != MissingKeyNote)) attention++;
                profile = new ServerProfile(Guid.NewGuid(), entry.Name, entry.Host, entry.Port, entry.User,
                    group, entry.Auth, Encoding: entry.Encoding, ImportId: importId,
                    ImportNote: notes.Count == 0 ? null : string.Concat(notes), RequiresProxy: entry.Proxy, Protocol: entry.Protocol);
                workspace.Servers.Add(profile);
                if (entry.Protocol == ProtocolKind.Rdp) desktops++;
                added++;
            }
            else duplicates++;
            string key = entry.KeyReference is "" or "0" or "-1" or "null" ? "connection/" + entry.Id : "key/" + entry.KeyReference;
            if (entry.Auth == AuthenticationKind.PrivateKey && entry.KeyFile.Length > 0)
                files.Add(new(key, entry.Name, entry.KeyFile, entry.Location));
            if (entry.Auth != AuthenticationKind.PrivateKey || !pendingIds.Add(profile.Id)) continue;
            bool same = SameLogin(profile) && profile.Authentication == AuthenticationKind.PrivateKey;
            bool managed = profile.ManagedKeyId is Guid keyId && (availableKeys == null || availableKeys.Contains(keyId));
            if (!same || managed || !string.IsNullOrWhiteSpace(profile.KeyPath))
            {
                existingKeys.Add(new(profile, key, same));
                continue;
            }
            if (!keyGroups.TryGetValue(key, out var members)) keyGroups[key] = members = [];
            members.Add(profile);
        }
        return new ImportResult(added, newGroups, duplicates, other, invalid, attention, desktops)
        { ExistingKeys = existingKeys, PendingKeys = keyGroups.ToDictionary(g => g.Key, g => g.Value.ToArray(), StringComparer.Ordinal), KeyFiles = files };
    }

    private static bool IsApplicationDirectory(string name) => name.ToLowerInvariant()
        is "backup" or "deleted" or "sync" or "temp" or "jre" or "theme" or "lib-run" or "update";

    private static string Value(JsonElement value, params string[] names)
    {
        foreach (var name in names)
        {
            if (!value.TryGetProperty(name, out var field)) continue;
            if (field.ValueKind == JsonValueKind.String) return field.GetString()?.Trim() ?? "";
            if (field.ValueKind == JsonValueKind.Number) return field.GetRawText();
        }
        return "";
    }

    private static long Number(JsonElement value, string name) =>
        long.TryParse(Value(value, name), CultureInfo.InvariantCulture, out var number) ? number : 0;
}
