using System.IO;
using System.Text.Json;
using System.Windows;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal sealed record KeyReview(ServerProfile Server, string Detail, SshKeySelection? Alternative = null)
{
    public string Description => Server.Name + "  ·  " + Detail;
    public bool CanSwitch => Alternative != null;
    public Guid? MatchedId { get; init; }
    public bool UseSource { get; set; }
}

internal sealed record KeyFolderFeedback(string Text, Guid? SuggestedId = null);

public partial class MainWindow
{
    private sealed record KeyImportResult(string Report, Dictionary<Guid, SshKeySelection> Links, IReadOnlyList<ServerProfile[]> Pending)
    {
        public Dictionary<Guid, string> Reasons { get; } = [];
        public List<KeyReview> Reviewed { get; } = [];
    }

    internal async Task<KeyFolderFeedback> ImportKeyFolderAsync(Window owner, string folder, Guid? target = null)
    {
        if (keyLibrary == null) throw new IOException(Ui.T("请先打开便携工作区。"));
        var snapshot = workspace.Copy();
        var existing = snapshot.Servers.Select(p => p.Id).ToHashSet();
        var availableKeys = keyLibrary.Entries.Keys.ToHashSet();
        var scan = await Task.Run(() => FinalShellImporter.Import(folder, snapshot, availableKeys));
        // A key-only import can link existing profiles. New profiles from the scan stay in the copy.
        var pending = scan.PendingKeys.ToDictionary(p => p.Key, p => p.Value.Where(s => existing.Contains(s.Id)).ToArray());
        var matching = scan with
        {
            PendingKeys = pending.Where(p => p.Value.Length != 0).ToDictionary(),
            ExistingKeys = scan.ExistingKeys.Where(p => existing.Contains(p.Server.Id)).ToArray()
        };
        var keys = await ImportKeysAsync(folder, matching, owner);
        if (!SaveImportedKeys(keys.Links)) return new(Ui.T("私钥已保存，但未能关联到连接。请重新导入。"));
        var pendingProfiles = keys.Pending.SelectMany(g => g).ToArray();
        if (target is Guid id)
        {
            if (keys.Reviewed.FirstOrDefault(r => r.Server.Id == id) is { } review)
            {
                var chosen = review.Alternative?.Id ?? keys.Links.GetValueOrDefault(id)?.Id ?? review.MatchedId;
                return new(keys.Report + "\n" + review.Description +
                    (review.CanSwitch ? Ui.T("。点「确定」可改用 FinalShell 中的私钥。") : ""), chosen);
            }
            if (pendingProfiles.FirstOrDefault(p => p.Id == id) is { } missing)
                return new(keys.Report + "\n" + missing.Name + "  ·  " +
                    keys.Reasons.GetValueOrDefault(id, Ui.T("请手动选择对应的私钥。")));
            return new(keys.Report + Ui.T("\n所选目录没有匹配当前连接的记录。"));
        }
        var examples = pendingProfiles.Take(3).Select(p => $"{p.Name}  ·  {keys.Reasons.GetValueOrDefault(p.Id, Ui.T("请手动选择私钥。"))}");
        var details = keys.Reviewed.Where(x => x.CanSwitch).Select(x => x.Description).Concat(examples).Take(3);
        return new(string.Join("\n", details.Prepend(keys.Report)));
    }

    private async Task<KeyImportResult> ImportKeysAsync(string folder, ImportResult connections, Window owner)
    {
        var links = new Dictionary<Guid, SshKeySelection>();
        if (keyLibrary == null) return new("", links, connections.PendingKeyGroups);
        FinalShellKeyImport batch;
        try { batch = await Task.Run(() => FinalShellKeyImport.Read(folder, connections.KeyFiles)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        { return new(Ui.T("密钥清单读取失败，请检查所选目录中的 config.json。"), links, connections.PendingKeyGroups); }

        using (batch)
        {
            var bindings = new Dictionary<string, Guid>(StringComparer.Ordinal);
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            int before = keyLibrary.Entries.Count, skipped = batch.Skipped;
            var reused = new HashSet<Guid>();
            var unavailable = new HashSet<string>(StringComparer.Ordinal);
            foreach (var candidate in batch.Keys)
            {
                SshKeyInfo? key;
                try { key = await Task.Run(() => keyLibrary.Import(candidate.Name, candidate.Bytes, null)); }
                catch (KeyPasswordRequiredException) { key = Dialogs.UnlockImportedKey(owner, keyLibrary, candidate); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { key = null; }
                if (key == null) { skipped++; unavailable.Add(candidate.Reference); continue; }
                reused.Add(key.Id);
                if (candidate.Reference.Length == 0) continue;
                if (!bindings.TryAdd(candidate.Reference, key.Id) && bindings[candidate.Reference] != key.Id) ambiguous.Add(candidate.Reference);
            }
            var pending = new List<ServerProfile[]>();
            var result = new KeyImportResult("", links, pending);
            SshKeySelection? Match(string reference) =>
                !ambiguous.Contains(reference) && bindings.TryGetValue(reference, out var id)
                    ? SshKeySelection.Managed(keyLibrary.Entries[id]) : null;
            string Reason(string reference)
            {
                if (ambiguous.Contains(reference)) return Ui.T("同一编号对应多把不同的私钥，请核对后选择。");
                if (unavailable.Contains(reference)) return Ui.T("未能导入或解锁这把私钥，请重新导入或选择原文件。");
                if (batch.DeclaredReferences.Contains(reference)) return Ui.T("已找到对应编号，但无法读取标准格式的私钥。请选择原私钥文件。");
                if (connections.KeyFiles.Any(f => f.Reference == reference)) return Ui.T("无法读取引用的文件，请手动选择原私钥。");
                if (!reference.StartsWith("key/", StringComparison.Ordinal)) return Ui.T("连接未指定密钥编号，请手动选择。");
                if (!batch.HasCatalog) return Ui.T("未找到 config.json，请选择完整的 FinalShell 安装目录。");
                return Ui.T("密钥清单中没有对应编号。请导入原私钥文件或选择已保存的私钥。");
            }
            foreach (var (reference, group) in connections.PendingKeys)
            {
                if (Match(reference) is { } key)
                {
                    foreach (var profile in group)
                    {
                        links[profile.Id] = key;
                        result.Reviewed.Add(new(profile, Ui.F($"已关联「{key.Label}」")));
                    }
                }
                else
                {
                    pending.Add(group);
                    var reason = Reason(reference);
                    foreach (var profile in group) result.Reasons[profile.Id] = reason;
                }
            }
            foreach (var entry in connections.ExistingKeys)
            {
                var profile = entry.Server;
                if (!entry.SameLogin)
                {
                    result.Reviewed.Add(new(profile, Ui.T("连接地址、账号或认证方式已更改，保留本机设置")));
                    continue;
                }
                var local = CurrentKey(profile);
                string label = local?.Id != null ? $"「{local.Label}」" : Ui.T("本机文件");
                var source = Match(entry.Reference);
                if (source == null)
                    result.Reviewed.Add(new(profile, Ui.F($"保留{label}。{Reason(entry.Reference)}")));
                else if (local?.Id == source.Id)
                    result.Reviewed.Add(new(profile, Ui.F($"已匹配{label}")) { MatchedId = source.Id });
                else
                    result.Reviewed.Add(new(profile, Ui.F($"本机使用{label}，FinalShell 选择了「{source.Label}」"), source));
            }
            int added = keyLibrary.Entries.Count - before;
            string report = Ui.F($"私钥新增 {added} 把、已有 {reused.Count - added} 把，自动关联 {links.Count} 条连接。");
            if (skipped > 0) report += Ui.F($"有 {skipped} 条密钥记录未导入。");
            if (pending.Count > 0) report += Ui.F($"另有 {pending.Sum(g => g.Length)} 条连接需要选择私钥。");
            int matched = result.Reviewed.Count(r => r.MatchedId.HasValue);
            if (matched > 0) report += Ui.F($"已有 {matched} 条关联一致。");
            if (connections.ExistingKeys.Count > matched) report += Ui.F($"保留 {connections.ExistingKeys.Count - matched} 条本机设置。");
            return result with { Report = report };
        }
    }
}
