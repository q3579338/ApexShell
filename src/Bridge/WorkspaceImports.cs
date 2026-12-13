using System.Runtime.CompilerServices;
using System.Text.Json;
using SshWorkbench.Core;
using SshWorkbench.Core.Importing;

namespace ApexShell.Bridge;

internal sealed partial class WorkspaceHost
{
    // Only the current unlock session can consume its preview. Keep the parsed rows on this
    // side of the bridge so the renderer cannot supply edited profiles or local file paths.
    private sealed record ImportBatch(Guid Id, Workspace Original, ConnectionSource Source,
        List<ConnectionCandidate> Rows, long Revision, FinalShellPlan? Plan);
    private readonly ConditionalWeakTable<Session, ImportBatch> previews = new();

    private object PreviewImport(string method, JsonElement args)
    {
        var session = Current;
        previews.Remove(session);
        var kind = Text(args, "source");
        if (!Enum.TryParse<ConnectionSource>(kind, true, out var source) || !Enum.IsDefined(source) ||
            !source.ToString().Equals(kind, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择支持的连接格式。");
        var folder = method == "import.folder";
        var path = FileArgument(args);
        if (folder && source is not (ConnectionSource.FinalShell or ConnectionSource.Xshell or ConnectionSource.RemoteDesktop)
            || !folder && source == ConnectionSource.FinalShell)
            throw new ArgumentException("请按所选格式选择文件或文件夹。");
        if (!folder)
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            bool supported = source switch
            {
                ConnectionSource.OpenSsh => Path.GetFileName(path).ToLowerInvariant() is "config" or "ssh_config" ||
                    extension is ".conf" or ".cfg" or ".config" or ".sshconfig" or ".txt",
                ConnectionSource.PuTTY => extension == ".reg",
                ConnectionSource.WinScp => extension == ".ini",
                ConnectionSource.Xshell => extension == ".xsh",
                ConnectionSource.RemoteDesktop => extension == ".rdp",
                ConnectionSource.Csv => extension == ".csv",
                _ => false
            };
            if (!supported) throw new ArgumentException("所选文件与配置格式不匹配，请重新选择。");
        }
        if (!(folder ? Directory.Exists(path) : File.Exists(path)) ||
            File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new ArgumentException("请选择本机的普通配置文件或目录，不能使用链接。");

        bool matchKeys = source == ConnectionSource.FinalShell && Flag(args, "matchKeys");
        bool commands = source == ConnectionSource.FinalShell && Flag(args, "previewCommands");
        ConnectionPreview preview;
        try
        {
            preview = ConnectionImport.Read(source, path, session.Workspace, matchKeys);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or
            Microsoft.VisualBasic.FileIO.MalformedLineException)
        {
            throw new IOException("无法读取连接配置，请检查文件格式和读取权限。", ex);
        }
        var plan = matchKeys || commands ? PlanFinalShell(path, preview.Rows, matchKeys, commands) : null;
        var batch = new ImportBatch(Guid.NewGuid(), session.Workspace, source, preview.Rows, revision, plan);
        if (preview.Rows.Count != 0 || plan?.Commands?.CanAdd == true || plan?.CanImportSettings == true) previews.Add(session, batch);
        return new
        {
            PreviewId = batch.Id, preview.Invalid, preview.Unsupported, preview.Duplicates, preview.Warning,
            KeyGroups = plan?.Keys.Values.Select(k => k.Preview).ToArray(),
            CanImportSettings = plan?.CanImportSettings == true, Commands = plan?.Commands, MigrationWarning = plan?.Warning,
            Rows = preview.Rows.Select((row, index) => new
            {
                Repair = row.RepairId != null,
                KeyToken = row.KeyReference == null ? null : plan?.Keys.GetValueOrDefault(row.KeyReference)?.Preview.Token,
                Index = index, row.Name, row.Host, row.Port, Username = row.User, row.Folder,
                Protocol = row.Protocol == ProtocolKind.Rdp ? "rdp" : "ssh", row.Note, row.Notes,
                row.RdpDisplay, row.Encoding, RequiresProxy = row.Proxy, RequiresKey = row.Key
            }).ToArray()
        };
    }

    private object CancelImport(JsonElement args)
    {
        var session = Current;
        return previews.TryGetValue(session, out var batch) && batch.Id == Id(args, "previewId") && previews.Remove(session);
    }

    private void ApplyImport(JsonElement args)
    {
        var session = Current;
        if (!previews.TryGetValue(session, out var batch) || batch.Id != Id(args, "previewId") ||
            !ReferenceEquals(session.Workspace, batch.Original) || revision != batch.Revision)
            throw new ArgumentException("预览已失效或工作区有变动，请重新选择配置。");
        if (!args.TryGetProperty("indexes", out var indexes) || indexes.ValueKind != JsonValueKind.Array ||
            indexes.GetArrayLength() > batch.Rows.Count ||
            (indexes.GetArrayLength() == 0 && !Flag(args, "includeCommands") && !Flag(args, "includeSettings")))
            throw new ArgumentException("请勾选要导入的连接。");
        var selection = new HashSet<int>();
        foreach (var item in indexes.EnumerateArray())
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var index) ||
                index < 0 || index >= batch.Rows.Count || !selection.Add(index))
                throw new ArgumentException("勾选的连接无效，请重新选择。");

        var chosen = batch.Rows.Where((_, index) => selection.Contains(index)).ToArray();
        var added = chosen.Where(row => row.RepairId == null).ToArray();
        var next = ConnectionImport.Merge(session.Workspace, batch.Source, added);
        if (next.Servers.Count != session.Workspace.Servers.Count + added.Length)
            throw new ArgumentException("选中的连接包含重复项，请重新预览。");
        if (batch.Plan != null) ApplyFinalShell(batch, chosen, next, args);
        else if (Flag(args, "includeCommands") || Flag(args, "includeSettings")) throw new ArgumentException("请先预览快捷命令。");
        else Commit(next);
        previews.Remove(session);
    }

    private void EditKey(string method, JsonElement args)
    {
        if (Id(args) is not Guid id || !Keys.Entries.ContainsKey(id))
            throw new ArgumentException("密钥已移除，请重新选择。");
        if (method == "key.rename")
        {
            Keys.Save(id, Name(args), null, null);
            return;
        }
        if (method != "key.delete") throw new ArgumentException("未知的密钥操作。");
        int used = Workspace.Servers.Count(s => s.ManagedKeyId == id);
        int deleted = Workspace.DeletedServers.Count(s => s.ManagedKeyId == id);
        if (used + deleted != 0)
            throw new ArgumentException($"仍有 {used} 条连接和回收站中的 {deleted} 条连接使用此密钥。请先解除关联。");
        Keys.Delete(id);
    }
}
