using System.Security.Cryptography;
using System.Text.Json;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

namespace ApexShell.Bridge;

// Calls are serialized by the bridge. Publish a replacement only after it opens successfully.
internal sealed partial class WorkspaceHost : IDisposable
{
    private const string Marker = ".apexshell-workspace", NameFile = ".apexshell-name";
    private readonly string root;
    private readonly FileStream lease;
    private Session? active;
    private long revision;
    private bool disposed;

    private sealed class Session
    {
        public string Id { get; }
        public PortableVault Vault { get; }
        public WorkspaceStore Store { get; }
        public PortableCredentials Credentials { get; }
        public SshKeyLibrary Keys { get; }
        public WorkspaceCommands Commands { get; set; }
        public Workspace Workspace { get; set; }
        public DirectorySelection? Selection { get; set; }
        public SshTransport Transport { get; }

        public Session(string directory, PortableVault vault)
        {
            Id = Path.GetFileName(directory);
            Vault = vault;
            Store = new(directory, vault);
            Workspace = Store.Load();
            Credentials = new(directory, vault);
            _ = Credentials.PasswordStatus(Workspace.Servers);
            Keys = new(directory, vault);
            Commands = new(directory, vault);
            Transport = new(new HostPins(directory, vault), Keys);
        }
    }

    private Session Current => active ?? throw new InvalidOperationException("请先解锁工作区。");
    public string DirectoryPath => Current.Store.DirectoryPath;
    public PortableVault Vault => Current.Vault;
    public Workspace Workspace => Current.Workspace;
    public PortableCredentials Credentials => Current.Credentials;
    public SshKeyLibrary Keys => Current.Keys;
    public SshTransport Transport => Current.Transport;

    public WorkspaceHost(string root)
    {
        this.root = Path.GetFullPath(root);
        CreateDirectory(this.root);
        try
        {
            lease = new FileStream(Path.Combine(this.root, ".apexshell.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException ex) { throw new IOException("无法独占工作区目录，请检查是否有其他 ApexShell 窗口正在使用。", ex); }
    }

    private static void CreateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public object Handle(string method, JsonElement args)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (args.TryGetProperty("expectedRevision", out var expected) && expected.GetInt64() != revision)
            throw new InvalidOperationException("另一窗口已更新工作区。当前输入仍保留，请核对后重新打开此项。");
        switch (method)
        {
            case "workspace.state": break;
            case "workspace.lock": Lock(); break;
            case "workspace.create": Create(args, restore: false); break;
            case "workspace.restore": Create(args, restore: true); break;
            case "workspace.unlock":
            case "workspace.switch": Unlock(args); break;
            case "workspace.preview":
                using (var backup = OpenBackup(args, out var digest))
                    return new { Digest = digest, backup.Summary, backup.Created, Protected = backup.ProtectedWorkspace };
            case "workspace.export": return Export(args);
            case "node.parse": return Details(VlessNode.Parse(Text(args, "link") ?? ""));
            case "node.details": return Details(VlessNode.Load(Node(Text(args, "id")).Route, Vault));
            case "node.save": SaveNode(args); break;
            case "node.delete": DeleteNode(args); break;
            case "node.apply": ApplyNodes(args, clear: false); break;
            case "node.clear": ApplyNodes(args, clear: true); break;
            case "commandHistory.list":
            case "commandHistory.record":
            case "commandHistory.toggle":
            case "commandHistory.clear": return ManualHistory(method, args);
            case "history.files": return FileHistory(args);
            case "history.visit":
            case "history.list":
            case "history.clear": return Recent(method, args);
            case "layout.save": return SaveLayout(args);
            case "layout.load": return ReadLayout(args);
            case "workspace.password":
                var path = Current.Store.DirectoryPath;
                var next = Text(args, "password");
                if (string.IsNullOrWhiteSpace(next) && !Flag(args, "remove"))
                    throw new ArgumentException("请输入新主密码。如要取消主密码，请勾选对应选项。");
                if (PortableVault.RequiresPassword(path))
                {
                    using var verified = OpenVault(path, Text(args, "current"));
                }
                Vault.ChangePassword(path, Flag(args, "remove") ? null : next);
                break;
            case "settings.background": return ReadBackground(args)!;
            case "settings.save": SaveOptions(args); break;
            case "connection.stage": return StageConnections(args);
            case "connection.paste": PasteConnections(args); break;
            case "server.move": MoveServers(args); break;
            case "server.save": SaveServer(args); break;
            case "server.delete": Delete(args, group: false); break;
            case "trash.restore": RestoreDeleted(args); break;
            case "group.save": SaveGroup(args); break;
            case "group.delete": Delete(args, group: true); break;
            case "import.preview":
            case "import.folder": return PreviewImport(method, args);
            case "import.key": return PickFinalShellKey(args);
            case "import.apply": ApplyImport(args); break;
            case "import.cancel": return CancelImport(args);
            case "key.rename":
            case "key.delete": EditKey(method, args); break;
            case "key.replace": ReplaceKey(args); break;
            case "key.import":
                Keys.Save(null, Name(args), FileArgument(args), Text(args, "passphrase"));
                break;
            case "command.save":
            case "command.delete":
            case "commandGroup.save":
            case "commandGroup.delete":
                Current.Commands.Edit(method, args);
                break;
            default: throw new ArgumentException("未知的工作区操作。");
        }
        if (method != "workspace.state") revision++;
        return State();
    }

    private sealed record Choice(string Id, string Name, bool Protected);
    private static bool ValidId(string id) => id == "Data" ||
        id.Length == 37 && id.StartsWith("Data-", StringComparison.Ordinal) && Guid.TryParseExact(id[5..], "N", out _);

    private static string? Label(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > 512 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
        var label = File.ReadAllText(path).Trim();
        return label.Length > 0 && !label.Any(char.IsControl) ? label : null;
    }

    private List<Choice> Choices()
    {
        var result = new List<Choice>();
        foreach (var path in Directory.EnumerateDirectories(root, "Data*"))
        {
            var id = Path.GetFileName(path);
            if (!ValidId(id)) continue;
            try
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
                    !File.Exists(Path.Combine(path, PortableVault.HeaderFile)) ||
                    !File.Exists(Path.Combine(path, "connections.apx")) ||
                    !File.Exists(Path.Combine(path, "ssh-credentials.apx")) ||
                    new DirectoryInfo(path).EnumerateFileSystemInfos().Any(f => f.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                        (f.Name.Equals(PortableVault.HeaderFile, StringComparison.OrdinalIgnoreCase) ||
                         f.Extension.Equals(".apx", StringComparison.OrdinalIgnoreCase))))
                    continue;
                result.Add(new(id, Label(Path.Combine(path, NameFile)) ?? (id == "Data" ? "Data" : $"工作区 {id[5..13]}"),
                    PortableVault.RequiresPassword(path)));
            }
            // A damaged or inaccessible folder must not block access to other workspaces.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return result.OrderByDescending(x => x.Id == "Data").ThenBy(x => x.Name).ToList();
    }

    private object State()
    {
        var choices = Choices();
        var id = active?.Id ?? Label(Path.Combine(root, Marker));
        var selected = choices.Find(x => x.Id == id);
        if (active != null && selected == null) throw new IOException("当前工作区已移动或文件不完整，请重新打开工作区。");
        selected ??= choices.FirstOrDefault();
        var ws = active?.Workspace;
        var saved = active?.Credentials.PasswordStatus(active.Workspace.Servers);
        return new
        {
            Revision = revision, Unlocked = active != null, Id = selected?.Id, Name = selected?.Name, Workspaces = choices,
            Groups = ws?.Groups.Select(g => new { g.Id, g.Name, g.ParentId }).ToArray() ?? [],
            Clipboard = active?.Selection?.Summary,
            Trash = ws == null ? [] : TrashRows(ws),
            Nodes = ws?.VlessNodes.Select(node => new
            {
                Id = NodeId(node.Route), node.Name, node.Notes, node.Route.Host, node.Route.Port, Usage = ws.VlessUsage(node)
            }).ToArray() ?? [],
            Settings = ws == null ? null : ReadOptions(),
            Servers = ws?.Servers.Select(s => new
            {
                s.Id, s.Name, s.Host, s.Port, s.Username, s.GroupId, s.Notes, s.ImportNote, s.Encoding, s.RdpDisplay,
                Protocol = s.Protocol == ProtocolKind.Rdp ? "rdp" : "ssh",
                Authentication = s.Authentication == AuthenticationKind.PrivateKey ? "privateKey" : "password",
                s.ManagedKeyId, HasPassword = saved![s.Id], s.RequiresProxy,
                Network = NetworkInfo(s.Route), Forwards = s.Forwards ?? [], s.EnableExecChannel, Version = ConnectionVersion(s),
                Route = (s.Route?.Kind ?? RouteKind.Direct).ToString().ToLowerInvariant()
            }).ToArray() ?? [],
            Keys = active?.Keys.Entries.Values.Select(k => new { k.Id, k.Name, k.Type, k.Bits, k.Fingerprint,
                Usage = ws!.Servers.Count(s => s.ManagedKeyId == k.Id), TrashUsage = ws!.DeletedServers.Count(s => s.ManagedKeyId == k.Id) }).ToArray() ?? [],
            Commands = active?.Commands.Items ?? [],
            CommandGroups = active?.Commands.Groups ?? [],
            CommandLayout = active?.Commands.Layout,
            CommandError = active?.Commands.Error
        };
    }

    private void Unlock(JsonElement args)
    {
        var id = Text(args, "id");
        var choice = Choices().Find(c => c.Id == id) ?? throw new IOException("请选择完整的 ApexShell 工作区。");
        var path = Path.Combine(root, choice.Id);
        var vault = OpenVault(path, Text(args, "password"));
        try { Activate(path, vault); }
        catch { vault.Dispose(); throw; }
    }

    private static PortableVault OpenVault(string path, string? password)
    {
        try { return PortableVault.Open(path, password); }
        catch (CryptographicException e) { throw new IOException("工作区主密码错误或密钥文件已损坏。", e); }
    }

    private void Activate(string path, PortableVault vault)
    {
        var next = new Session(path, vault);
        var marker = Path.Combine(root, Marker);
        var temp = marker + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, next.Id);
            File.Move(temp, marker, overwrite: true);
        }
        finally { File.Delete(temp); }
        var previous = active;
        active = next;
        previous?.Vault.Dispose();
    }

    private void Create(JsonElement args, bool restore)
    {
        var name = Text(args, "name")?.Trim();
        if (string.IsNullOrEmpty(name)) name = restore ? "导入的工作区" : "我的工作区";
        if (name.Length > 100 || name.Any(char.IsControl)) throw new ArgumentException("工作区名称无效或超过 100 个字符。");
        var taken = Choices().Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var label = name;
        for (int i = 2; taken.Contains(label); i++) label = $"{name} ({i})";

        // Both paths are generated here. The display name and the archive never supply a directory name.
        var staging = Path.Combine(root, ".ApexShell-setup-" + Guid.NewGuid().ToString("N"));
        var destination = Path.Combine(root, "Data-" + Guid.NewGuid().ToString("N"));
        PortableVault? vault = null;
        bool moved = false;
        try
        {
            if (restore)
            {
                using var backup = OpenBackup(args, out var digest);
                if (Text(args, "digest") != digest)
                    throw new IOException("所选备份已变化，请重新预览后再导入。");
                backup.RestoreNew(staging);
                vault = OpenVault(staging, Text(args, "masterPassword"));
            }
            else
            {
                var password = Text(args, "password");
                if (password is { Length: > 0 } && string.IsNullOrWhiteSpace(password))
                    throw new ArgumentException("主密码不能只包含空格。");
                CreateDirectory(staging);
                vault = PortableVault.Create(staging, string.IsNullOrEmpty(password) ? null : password);
                PortableCredentials.Create(staging, vault);
                new WorkspaceStore(staging, vault).Save(new Workspace());
            }
            File.WriteAllText(Path.Combine(staging, NameFile), label);
            Directory.Move(staging, destination);
            moved = true;
            Activate(destination, vault);
        }
        catch
        {
            vault?.Dispose();
            var incomplete = moved ? destination : staging;
            if (Directory.Exists(incomplete)) Directory.Delete(incomplete, recursive: true);
            throw;
        }
    }

    private static WorkspaceBackup OpenBackup(JsonElement args, out string digest)
    {
        try { return WorkspaceBackup.Open(FileArgument(args), Text(args, "password") ?? "", out digest); }
        catch (CryptographicException e) { throw new IOException("备份密码错误或文件已损坏。", e); }
    }

    private void ReplaceKey(JsonElement args)
    {
        if (!Flag(args, "confirmed") || !args.TryGetProperty("expectedRevision", out _))
            throw new ArgumentException("请先确认替换私钥及其关联连接。");
        if (Id(args) is not Guid id || !Keys.Entries.TryGetValue(id, out var key) ||
            key.Fingerprint != Text(args, "expectedFingerprint"))
            throw new ArgumentException("密钥已移除或更改，请重新选择。");
        var path = FileArgument(args);
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new ArgumentException("请选择本机私钥文件。");
            // Keep the original ID and label. A different window or an external library update
            // must not let an old confirmation replace another entry.
            if (new SshKeyLibrary(DirectoryPath, Vault).Entries.GetValueOrDefault(id) != key)
                throw new InvalidOperationException("工作区密钥库已变化，请重新打开工作区。");
            Keys.Save(id, key.Name, path, Text(args, "passphrase"));
        }
        catch (KeyPasswordRequiredException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException("无法替换私钥，请检查文件、私钥口令和工作区权限。", ex);
        }
    }

    private object Export(JsonElement args)
    {
        var session = Current;
        if (session.Commands.Error != null)
            throw new IOException("快捷命令库无法读取，已停止导出。请先检查工作区文件。");
        var path = FileArgument(args);
        if (!Path.GetExtension(path).Equals(".apexbak", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("备份文件的扩展名应为 .apexbak。");
        static (long Length, DateTime Modified) ExistingBackup(string file)
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("备份目标已更改，请重新选择文件。");
            return (info.Length, info.LastWriteTimeUtc);
        }
        var replace = Flag(args, "replace");
        if (!replace && (File.Exists(path) || Directory.Exists(path)))
            throw new IOException("此备份已存在，请确认替换或选择新文件名。");
        var original = replace ? ExistingBackup(path) : default;
        var summary = new BackupSummary(Workspace.Servers.Count, Workspace.Groups.Count, session.Commands.Count, Keys.Entries.Count);
        // Stage in the destination directory. Never truncate or remove an existing backup first.
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.apexbak");
        try
        {
            WorkspaceBackup.Export(session.Store.DirectoryPath, temp, Text(args, "password") ?? "", summary);
            if (replace)
            {
                if (ExistingBackup(path) != original) throw new IOException("备份目标已更改，请重新选择文件。");
                File.Replace(temp, path, null);
            }
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
        return new { Path = path, Summary = summary };
    }

    private static string FileArgument(JsonElement args)
    {
        var path = Text(args, "path");
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("请选择本机文件。");
        return Path.GetFullPath(path);
    }

    private void Lock()
    {
        active?.Vault.Dispose();
        active = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Lock();
        lease.Dispose();
    }
}
