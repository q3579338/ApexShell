using System.IO;
using System.Security.Cryptography;
using System.Text;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal sealed record PortableSession(PortableVault Vault, string? MigrationResult = null);

internal static class PortableWorkspace
{
    private static readonly string[] ToolFiles = ["local-tools", "command-library", "recent"];

    internal static string DirectoryId(string directory) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).ToUpperInvariant())))[..24];

    internal static bool HasLegacyData(string directory) =>
        File.Exists(Path.Combine(directory, "connections.json")) || File.Exists(Path.Combine(directory, "host-keys.json"))
        || ToolFiles.Any(name => File.Exists(Path.Combine(directory, name + ".dpapi")));

    internal static bool IsInitialized(string data)
    {
        if (!Directory.Exists(data)) return false;
        if (File.Exists(Path.Combine(data, PortableVault.HeaderFile)) &&
            File.Exists(Path.Combine(data, "connections.apx")) && File.Exists(Path.Combine(data, "ssh-credentials.apx"))) return true;
        if (!Directory.EnumerateFileSystemEntries(data).Any()) return false;
        throw new IOException(Ui.T("便携工作区文件不完整。请从备份恢复整个 Data 文件夹。"));
    }

    // A named mutex restores the existing window. The file lease also excludes other Windows sessions.
    internal static FileStream AcquireFolder(string directory) => new(Path.Combine(directory, ".apexshell.lock"),
        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

    internal static PortableSession Create(string data, string? password, string? legacy, ISshCredentials? legacyCredentials = null)
    {
        data = Path.GetFullPath(data);
        if (IsInitialized(data)) throw new IOException(Ui.T("这个便携工作区已经存在。"));
        string staging = Path.Combine(Path.GetDirectoryName(data)!, ".ApexShell-setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        PortableVault? vault = null;
        try
        {
            vault = PortableVault.Create(staging, password);
            var target = new WorkspaceStore(staging, vault);
            var passwords = PortableCredentials.Create(staging, vault);
            string? result = null;
            if (legacy == null) target.Save(new Workspace());
            else
            {
                var workspace = new WorkspaceStore(legacy).Load();
                int saved = passwords.MigrateFrom(legacyCredentials ?? new WindowsCredentials(), workspace.Servers);

                // Re-protect each shared route once so assignments survive legacy workspace migration.
                var converted = new Dictionary<RouteSettings, RouteSettings>();
                RouteSettings ConvertRoute(RouteSettings route)
                {
                    if (!converted.TryGetValue(route, out var updated))
                        converted.Add(route, updated = VlessNode.Load(route).Protect(vault));
                    return updated;
                }
                foreach (var servers in new[] { workspace.Servers, workspace.DeletedServers })
                    for (int i = 0; i < servers.Count; i++)
                        if (servers[i].Route is { Kind: RouteKind.Vless } route)
                            servers[i] = servers[i] with { Route = ConvertRoute(route) };
                for (int i = 0; i < workspace.VlessNodes.Count; i++)
                {
                    var node = workspace.VlessNodes[i];
                    workspace.VlessNodes[i] = node with { Route = ConvertRoute(node.Route) };
                }

                target.Save(workspace);
                new HostPins(legacy).CopyTo(new HostPins(staging, vault));
                foreach (string name in ToolFiles)
                {
                    var old = Path.Combine(legacy, name + ".dpapi");
                    if (File.Exists(old)) Reprotect(old, Path.Combine(staging, name + ".apx"), vault);
                }
                CopyJournals(legacy, staging, vault);
                if (new LocalTools(staging, vault).LoadError is { } error) throw new IOException(error);
                result = Ui.F($"已迁入 {workspace.Servers.Count} 条连接，其中 {saved} 条带有旧版 ApexShell 记住的 SSH 凭据。");
            }

            if (Directory.Exists(data)) Directory.Delete(data, recursive: false); // Only an empty destination is accepted.
            Directory.Move(staging, data);
            return new PortableSession(vault, result);
        }
        catch
        {
            vault?.Dispose();
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            throw;
        }
    }

    private static void Reprotect(string source, string target, PortableVault vault, string? purpose = null)
    {
        var plain = WorkspaceFiles.Unprotect(File.ReadAllBytes(source), "", null);
        try { WorkspaceFiles.WriteBytes(target, plain, vault, purpose); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private static void CopyJournals(string source, string destination, PortableVault vault)
    {
        string root = Path.Combine(source, "transfers");
        if (!Directory.Exists(root)) return;
        foreach (var dir in new DirectoryInfo(root).EnumerateDirectories())
        {
            if (dir.Name.Length != 64 || !dir.Name.All(Uri.IsHexDigit) || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var file in dir.EnumerateFiles("*.dpapi"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out _) ||
                    file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                string target = Path.Combine(destination, "transfers", dir.Name, Path.ChangeExtension(file.Name, ".apx"));
                Reprotect(file.FullName, target, vault, TransferJournal.Purpose(target));
            }
        }
    }
}
