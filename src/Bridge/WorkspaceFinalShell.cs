using System.Security.Cryptography;
using System.Text.Json;
using SshWorkbench.Core;
using SshWorkbench.Core.Importing;

namespace ApexShell.Bridge;

internal sealed partial class WorkspaceHost
{
    // Only the preview projection is sent to the window. Keep paths and digests in the unlocked session,
    // never retain source key buffers or passphrases between preview and confirmation.
    private sealed record KeySummary(Guid Token, string Name, string Kind, string? Fingerprint = null);
    private sealed record KeyPlan(string Reference, KeySummary Preview, string? Digest = null, string? PickedFile = null);
    private sealed record CommandSummary(int NewGroups, int NewCommands, int Duplicates, int Skipped)
    {
        public bool CanAdd => NewGroups > 0 || NewCommands > 0;
    }
    private sealed record FinalShellPlan(string Folder, Dictionary<string, KeyPlan> Keys,
        CommandSummary? Commands, string? CommandDigest, bool CanImportSettings, string Warning);

    private static string CommandDigest(LegacyCommandSet commands)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { commands.Groups, commands.Selected, commands.SidebarWidth, commands.BottomHeight, commands.Options });
        try { return Convert.ToHexString(SHA256.HashData(bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static FinalShellKeyImport ReadReferenced(string folder, IEnumerable<ConnectionCandidate> rows, HashSet<string> refs)
    {
        var files = rows.Where(r => r.KeyFile != null && refs.Contains(r.KeyFile.Reference))
            .Select(r => r.KeyFile!).ToArray();
        return FinalShellKeyImport.Read(folder, files, refs);
    }

    private static string KeyLabel(string name) =>
        string.IsNullOrWhiteSpace(name) || name.Length > 128 || name.Any(char.IsControl) ||
        name.Contains("-----BEGIN", StringComparison.OrdinalIgnoreCase) ? "SSH 私钥" : name.Trim();

    private KeyPlan DescribeKey(Guid token, FinalShellKey source)
    {
        var name = KeyLabel(source.Name);
        var digest = Convert.ToHexString(SHA256.HashData(source.Bytes));
        var known = Keys.Entries.Values.FirstOrDefault(k => k.FileDigest == digest);
        try
        {
            var info = known ?? SshKeyLibrary.Describe(name, source.Bytes);
            known ??= Keys.Entries.Values.FirstOrDefault(k => k.Fingerprint == info.Fingerprint);
            return new(source.Reference, new(token, known?.Name ?? name,
                known == null ? "match" : "reuse", info.Fingerprint), digest);
        }
        catch (KeyPasswordRequiredException) { return new(source.Reference, new(token, name, "locked"), digest); }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        { return new(source.Reference, new(token, name, "invalid")); }
    }

    private static bool Conflicting(FinalShellKey[] candidates)
    {
        // One catalog key can also be referenced by path, with a different PEM wrapping or line endings.
        // For locked keys only identical data is conclusive until the user supplies the passphrase.
        string? fingerprint = null;
        foreach (var key in candidates.Skip(1))
        {
            if (key.Bytes.AsSpan().SequenceEqual(candidates[0].Bytes)) continue;
            try
            {
                fingerprint ??= SshKeyLibrary.Describe("", candidates[0].Bytes).Fingerprint;
                if (SshKeyLibrary.Describe("", key.Bytes).Fingerprint != fingerprint) return true;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException) { return true; }
        }
        return false;
    }

    private FinalShellPlan PlanFinalShell(string folder, List<ConnectionCandidate> rows, bool matchKeys, bool commands)
    {
        var plans = new Dictionary<string, KeyPlan>(StringComparer.Ordinal);
        var warnings = new List<string>();
        if (matchKeys)
        {
            foreach (var row in rows.Where(r => r.KeyReference != null))
                plans.TryAdd(row.KeyReference!, new(row.KeyReference!, new(Guid.NewGuid(), KeyLabel(row.Name), "missing")));
            if (plans.Count > 0)
            {
                try
                {
                    using var source = ReadReferenced(folder, rows, plans.Keys.ToHashSet(StringComparer.Ordinal));
                    foreach (var group in source.Keys.GroupBy(k => k.Reference))
                    {
                        var candidates = group.ToArray();
                        var initial = plans[group.Key];
                        plans[group.Key] = Conflicting(candidates)
                            ? initial with { Preview = initial.Preview with { Kind = "conflict" } }
                            : DescribeKey(initial.Preview.Token, candidates[0]);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                { warnings.Add("无法读取密钥目录，可手动选择私钥。"); }
            }
        }

        CommandSummary? summary = null;
        string? digest = null;
        bool canImportSettings = false;
        if (commands)
        {
            try
            {
                var set = FinalShellCommands.Read(folder);
                if (set.HasConfiguration)
                {
                    digest = CommandDigest(set);
                    canImportSettings = PreviewPreferences(set.Options) != null;
                    var counts = Current.Commands.PreviewFinalShell(set);
                    summary = new(counts.NewGroups, counts.NewCommands, counts.Duplicates, set.Skipped);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException)
            { warnings.Add("无法读取快捷命令，仍可导入连接。"); }
        }
        return new(folder, plans, summary, digest, canImportSettings, string.Join("\n", warnings));
    }

    private static FinalShellKey ReadPicked(string reference, string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length is <= 0 or > 1048576 ||
            file.Extension.Equals(".pub", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择有效的本机 SSH 私钥文件。");
        using var stream = file.OpenRead();
        var bytes = new byte[checked((int)file.Length)];
        try
        {
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new IOException("私钥文件已变化，请重新选择。");
            return new(reference, file.Name, bytes);
        }
        catch { CryptographicOperations.ZeroMemory(bytes); throw; }
    }

    private object PickFinalShellKey(JsonElement args)
    {
        if (!previews.TryGetValue(Current, out var batch) || batch.Plan == null || batch.Id != Id(args, "previewId") ||
            batch.Revision != revision || Id(args, "token") is not Guid token ||
            batch.Plan.Keys.Values.FirstOrDefault(k => k.Preview.Token == token) is not { } entry)
            throw new ArgumentException("预览已失效，请重新选择配置。");
        var path = FileArgument(args);
        var key = ReadPicked(entry.Reference, path);
        try
        {
            var next = DescribeKey(token, key) with { PickedFile = path };
            if (next.Digest == null) throw new ArgumentException("无法识别该私钥，请检查文件格式。");
            batch.Plan.Keys[entry.Reference] = next;
            return next.Preview;
        }
        finally { CryptographicOperations.ZeroMemory(key.Bytes); }
    }

    private Dictionary<string, Guid> BindKeys(ImportBatch batch, ConnectionCandidate[] rows, JsonElement args)
    {
        var plan = batch.Plan!;
        var refs = rows.Where(row => row.KeyReference != null).Select(row => row.KeyReference!).ToHashSet(StringComparer.Ordinal);
        var bindings = new Dictionary<string, Guid>(StringComparer.Ordinal);
        if (refs.Count == 0 || !args.TryGetProperty("keyChoices", out var choices)) return bindings;
        if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() > refs.Count)
            throw new ArgumentException("私钥选择无效，请重新确认。");
        var tokens = plan.Keys.Values.ToDictionary(k => k.Preview.Token);
        var seen = new HashSet<Guid>();
        var automatic = new List<(KeyPlan Plan, string? Password)>();
        foreach (var choice in choices.EnumerateArray())
        {
            if (Id(choice, "token") is not Guid token || !seen.Add(token) ||
                !tokens.TryGetValue(token, out var entry) || !refs.Contains(entry.Reference))
                throw new ArgumentException("请只选择勾选连接使用的私钥。");
            if (Id(choice, "keyId") is Guid id)
            {
                if (!Keys.Entries.ContainsKey(id)) throw new ArgumentException("所选私钥已删除。");
                bindings.Add(entry.Reference, id);
                continue;
            }
            if (entry.Digest == null) throw new ArgumentException("请为未匹配的连接选择私钥，或跳过匹配。");
            var password = entry.Preview.Kind == "locked" ? Text(choice, "passphrase") : null;
            if (entry.Preview.Kind == "locked" && string.IsNullOrEmpty(password))
                throw new ArgumentException("请输入私钥口令，或选择暂不关联。");
            automatic.Add((entry, password));
        }
        // Even manual bindings depend on the on-disk library still matching the preview.
        if (automatic.Count == 0 && bindings.Count == 0) return bindings;

        var toRead = automatic.Where(a => a.Plan.PickedFile == null).Select(a => a.Plan.Reference).ToHashSet(StringComparer.Ordinal);
        using var source = toRead.Count == 0 ? null : ReadReferenced(plan.Folder, batch.Rows, toRead);
        var byId = source?.Keys.ToLookup(k => k.Reference);
        var picked = new List<FinalShellKey>();
        var verified = new List<(FinalShellKey, string?)>();
        try
        {
            foreach (var (entry, password) in automatic)
            {
                FinalShellKey key;
                if (entry.PickedFile != null)
                {
                    key = ReadPicked(entry.Reference, entry.PickedFile);
                    picked.Add(key);
                }
                else
                {
                    var candidates = byId![entry.Reference].ToArray();
                    if (candidates.Length == 0 || Conflicting(candidates))
                        throw new IOException("私钥来源已变化，请重新预览。");
                    key = candidates[0];
                }
                if (Convert.ToHexString(SHA256.HashData(key.Bytes)) != entry.Digest)
                    throw new IOException("私钥内容已变化，请重新预览。");
                verified.Add((key with { Name = entry.Preview.Name }, password));
            }
            foreach (var pair in Keys.ImportBatch(verified)) bindings.Add(pair.Key, pair.Value);
            return bindings;
        }
        finally { foreach (var key in picked) CryptographicOperations.ZeroMemory(key.Bytes); }
    }

    private static string? ClearKeyHint(string? note)
    {
        var parts = (note ?? "").Replace(FinalShellImporter.MissingKeyNote, "").Split('、');
        string result = string.Join('、', parts.Where(p => p != "需选择私钥"));
        return result.Length == 0 ? null : result;
    }

    private void ApplyFinalShell(ImportBatch batch, ConnectionCandidate[] rows, Workspace next, JsonElement args)
    {
        var plan = batch.Plan!;
        LegacyCommandSet? commands = null;
        Preferences? preferences = null;
        bool includeCommands = Flag(args, "includeCommands"), includeSettings = Flag(args, "includeSettings");
        if (includeCommands || includeSettings)
        {
            if (includeCommands && plan.Commands?.CanAdd != true) throw new ArgumentException("没有可导入的快捷命令。");
            if (includeSettings && !plan.CanImportSettings) throw new ArgumentException("没有可导入的终端设置。");
            var set = FinalShellCommands.Read(plan.Folder);
            if (CommandDigest(set) != plan.CommandDigest) throw new IOException("快捷命令或终端设置已变化，请重新预览。");
            if (includeCommands) commands = set;
            if (includeSettings) preferences = PreviewPreferences(set.Options) ?? throw new IOException("工作区设置已变化，请重新预览。");
        }
        // Merge only appends. A repair is constrained to the original server ID, never to a display name.
        var added = next.Servers.Skip(Workspace.Servers.Count).ToDictionary(s => s.ImportId!);
        var targets = rows.Where(r => r.KeyReference != null).ToDictionary(r => r.RepairId ?? added[r.Origin!].Id);
        var session = Current;
        var directory = session.Store.DirectoryPath;
        var keyFile = Path.Combine(directory, "ssh-keys.apx");
        var libraryFile = Path.Combine(directory, "command-library.apx");
        static byte[]? Snapshot(string path)
        {
            var file = new FileInfo(path);
            if (file.LinkTarget != null || file.Exists && (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > 128L * 1024 * 1024))
                throw new IOException("无法备份现有工作区文件，请检查工作区后重试。");
            return file.Exists ? File.ReadAllBytes(path) : null;
        }
        var beforeKeys = targets.Count > 0 ? Snapshot(keyFile) : null;
        var beforeLibrary = commands == null ? null : Snapshot(libraryFile);
        var beforeBackup = commands == null ? null : Snapshot(libraryFile + ".bak");
        var optionsPath = Path.Combine(directory, OptionsFile);
        var beforeSettings = preferences == null ? null : Snapshot(optionsPath);
        var beforeSettingsBackup = preferences == null ? null : Snapshot(optionsPath + ".bak");
        var keyIndex = Keys.Entries;
        bool savedCommands = false, savedSettings = false;
        try
        {
            var bindings = BindKeys(batch, rows, args);
            for (int i = 0; i < next.Servers.Count; i++)
            {
                var profile = next.Servers[i];
                if (!targets.TryGetValue(profile.Id, out var target)) continue;
                if (!bindings.TryGetValue(target.KeyReference!, out var keyId))
                {
                    if (target.RepairId != null) throw new ArgumentException("请为待补配的连接选择私钥，或取消勾选该连接。");
                    continue;
                }
                next.Servers[i] = profile with { ManagedKeyId = keyId, ImportNote = ClearKeyHint(profile.ImportNote) };
            }
            if (commands != null) { session.Commands.ImportFinalShell(commands); savedCommands = true; }
            if (preferences != null)
            {
                SaveOptions(JsonSerializer.SerializeToElement(preferences, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
                savedSettings = true;
            }
            if (rows.Length > 0) Commit(next);
        }
        catch
        {
            // Connections are committed last. If that write fails restore only files we actually changed.
            try
            {
                try
                {
                    if (savedSettings)
                    {
                        RestoreImportFile(optionsPath, beforeSettings);
                        RestoreImportFile(optionsPath + ".bak", beforeSettingsBackup);
                    }
                }
                finally
                {
                    if (savedCommands)
                    {
                        RestoreImportFile(libraryFile, beforeLibrary);
                        RestoreImportFile(libraryFile + ".bak", beforeBackup);
                        session.Commands = new(directory, session.Vault);
                    }
                }
            }
            finally
            {
                if (!ReferenceEquals(keyIndex, Keys.Entries))
                {
                    RestoreImportFile(keyFile, beforeKeys);
                    Keys.Reload();
                }
            }
            throw;
        }
    }

    private static void RestoreImportFile(string path, byte[]? snapshot)
    {
        if (snapshot == null) { File.Delete(path); return; }
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try { File.WriteAllBytes(temp, snapshot); File.Move(temp, path, overwrite: true); }
        finally { File.Delete(temp); }
    }
}
