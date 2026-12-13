using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SshWorkbench.Core;

public enum ProtocolKind { Ssh, Rdp }
public enum RouteKind { Direct, Http, Socks4, Socks5, Jump, Vless, TcpRelay }
public sealed record RouteSettings(RouteKind Kind, string Host = "", int Port = 0, string User = "", Guid? JumpId = null, string? ProtectedNode = null);
public sealed record PortMapping(bool Remote, int Port, string Destination, int DestinationPort)
{
    public void Validate()
    {
        if (Port is < 1 or > 65535 || DestinationPort is < 1 or > 65535)
            throw new ArgumentException(CoreMessages.T("监听和目标端口须在 1 到 65535 之间。"));
        ServerProfile.NormalizeHost(Destination);
    }

    public override string ToString() => $"{(Remote ? CoreMessages.T("远程") : CoreMessages.T("本地"))}  127.0.0.1:{Port}  →  {Destination}:{DestinationPort}";
}

public enum AuthenticationKind { Password, PrivateKey }

public sealed record ServerGroup(Guid Id, string Name, Guid? ParentId = null, string? ImportId = null);

public sealed record RdpDisplaySettings(int? Width = null, int? Height = null, bool FullScreen = false)
{
    public static bool IsValidSize(int width, int height) =>
        width is >= 200 and <= 8192 && height is >= 200 and <= 8192;

    public void Validate()
    {
        if (Width == null && Height == null) return;
        if (!IsValidSize(Width ?? 0, Height ?? 0))
            throw new ArgumentException(CoreMessages.T("宽度和高度都须为 200 到 8192 之间的整数。"));
    }
}

public sealed record ServerProfile(
    Guid Id,
    string Name,
    string Host,
    int Port,
    string Username,
    Guid? GroupId = null,
    AuthenticationKind Authentication = AuthenticationKind.Password,
    string? KeyPath = null,
    string Encoding = "utf-8",
    string? ImportId = null,
    string? ImportNote = null,
    bool RequiresProxy = false,
    ProtocolKind Protocol = ProtocolKind.Ssh,
    RouteSettings? Route = null,
    PortMapping[]? Forwards = null,
    Guid? ManagedKeyId = null,
    string? Notes = null,
    bool EnableExecChannel = true,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RdpDisplaySettings? RdpDisplay = null)
{
    [JsonIgnore]
    public string Endpoint => IPAddress.TryParse(Host, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
        ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

    public static string NormalizeHost(string value)
    {
        var host = value.Trim().TrimStart('[').TrimEnd(']');
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new ArgumentException(CoreMessages.T("请输入有效的 IP 地址或主机名。"));
        return host;
    }

    public void ValidateForConnection()
    {
        NormalizeHost(Host);
        if (Port is < 1 or > 65535) throw new ArgumentException(CoreMessages.T("端口须在 1 到 65535 之间。"));
        if (RequiresProxy) throw new ArgumentException(CoreMessages.T("请在连接设置中指定网络路径或确认可以直连。"));
        if (Username.Any(char.IsControl)) throw new ArgumentException(CoreMessages.T("用户名包含无效字符。"));
        if (Protocol == ProtocolKind.Rdp)
        {
            if (Route is { Kind: not (RouteKind.Direct or RouteKind.Vless) })
                throw new ArgumentException(CoreMessages.T("远程桌面仅支持直连或 VLESS，请重新选择。"));
            RdpDisplay?.Validate();
            return;
        }
        if (string.IsNullOrWhiteSpace(Username)) throw new ArgumentException(CoreMessages.T("请填写有效的 SSH 用户名。"));
        if (Route is { Kind: RouteKind.Jump } jump && (jump.JumpId is null || jump.JumpId == Id))
            throw new ArgumentException(CoreMessages.T("请选择另一条 SSH 连接作为跳板机。"));
        if (Route is { Kind: RouteKind.Http or RouteKind.Socks4 or RouteKind.Socks5 or RouteKind.TcpRelay } proxy)
        {
            NormalizeHost(proxy.Host);
            if (proxy.Port is < 1 or > 65535) throw new ArgumentException(CoreMessages.T("请填写正确的代理端口。"));
        }
        foreach (var rule in Forwards ?? []) rule.Validate();
        if (Authentication == AuthenticationKind.PrivateKey && ManagedKeyId == null && !File.Exists(KeyPath))
            throw new ArgumentException(CoreMessages.T("请为此连接选择 SSH 私钥。"));
    }
}

public sealed partial class Workspace
{
    public List<ServerGroup> Groups { get; init; } = [];
    public List<ServerProfile> Servers { get; init; } = [];

    public List<ServerProfile> DeletedServers { get; init; } = [];
    public List<ServerGroup> DeletedGroups { get; init; } = [];

    public Dictionary<Guid, DateTimeOffset> DeletedAt { get; init; } = [];

    public void ExpireDeleted(DateTimeOffset now)
    {
        // Missing timestamps in old workspaces do not imply a shared removal.
        var assigned = DeletedAt.Values.ToHashSet();
        var fallback = now;
        bool Expired(Guid id)
        {
            if (!DeletedAt.TryGetValue(id, out var at))
            {
                while (!assigned.Add(fallback)) fallback = fallback.AddTicks(1);
                DeletedAt[id] = fallback;
                return false;
            }
            return at <= now.AddDays(-30);
        }
        DeletedServers.RemoveAll(s => Expired(s.Id));
        DeletedGroups.RemoveAll(g => Expired(g.Id));
        var retained = DeletedServers.Select(s => s.Id).Concat(DeletedGroups.Select(g => g.Id)).ToHashSet();
        foreach (var id in DeletedAt.Keys.Where(id => !retained.Contains(id)).ToArray()) DeletedAt.Remove(id);
    }

    public Workspace Copy() => new()
    {
        Groups = [.. Groups], Servers = [.. Servers], VlessNodes = [.. VlessNodes], DeletedAt = new(DeletedAt),
        DeletedServers = [.. DeletedServers], DeletedGroups = [.. DeletedGroups]
    };
}

public sealed class WorkspaceStore(string directory, PortableVault? vault = null)
{
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SshWorkbench");

    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    public PortableVault? Vault { get; } = vault;
    private string FilePath => Path.Combine(DirectoryPath, Vault is null ? "connections.json" : "connections.apx");
    private string PortableRoot => Path.GetDirectoryName(DirectoryPath)!;

    public Workspace Load()
    {
        var workspace = JsonFile.Read<Workspace>(FilePath, Vault) ?? new();
        var oldCount = workspace.DeletedServers.Count + workspace.DeletedGroups.Count;
        bool legacy = oldCount != workspace.DeletedAt.Count;
        var now = DateTimeOffset.UtcNow;
        if (Vault != null)
        {
            var expired = workspace.DeletedServers.Where(s =>
                workspace.DeletedAt.TryGetValue(s.Id, out var removed) && removed <= now.AddDays(-30)).Select(s => s.Id).ToHashSet();
            expired.ExceptWith(workspace.Servers.Select(s => s.Id));
            if (expired.Count > 0) new PortableCredentials(DirectoryPath, Vault).ForgetExpired(expired);
        }
        workspace.ExpireDeleted(now);
        if (legacy || oldCount != workspace.DeletedAt.Count)
            JsonFile.Write(FilePath, workspace, Vault, keepPrevious: true);
        if (Vault != null) MapPaths(workspace, path => ResolvePath(PortableRoot, path));
        workspace.CollectVlessNodes();
        return workspace;
    }

    public void Save(Workspace workspace)
    {
        if (Vault != null)
        {
            workspace = workspace.Copy();
            MapPaths(workspace, path => StorePath(PortableRoot, path));
        }
        JsonFile.Write(FilePath, workspace, Vault, keepPrevious: true);
    }

    private static void MapPaths(Workspace workspace, Func<string?, string?> convert)
    {
        foreach (var servers in new[] { workspace.Servers, workspace.DeletedServers })
            for (int i = 0; i < servers.Count; i++)
                if (servers[i].KeyPath is string keyPath) servers[i] = servers[i] with { KeyPath = convert(keyPath) };
    }

    public static string? StorePath(string root, string? path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) return path;
        string relative = Path.GetRelativePath(root, path);
        // The original portable SSH credential identity includes the Windows spelling of relative key paths.
        return WithinRoot(relative) ? relative.Replace('/', '\\') : path;
    }

    public static string? ResolvePath(string root, string? path)
    {
        if (string.IsNullOrEmpty(path) || Path.IsPathFullyQualified(path)) return path;
        // Keep external paths from another OS intact for the return trip. Never rebase them under this workspace.
        if (path.StartsWith('/') || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/') return path;
        var local = path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(local) || local.Length >= 2 && char.IsAsciiLetter(local[0]) && local[1] == ':')
            throw new IOException(CoreMessages.T("便携路径超出程序目录。"));
        var full = Path.GetFullPath(local, root);
        return WithinRoot(Path.GetRelativePath(root, full)) ? full : throw new IOException(CoreMessages.T("便携路径超出程序目录。"));
    }

    private static bool WithinRoot(string relative) => !Path.IsPathRooted(relative) && relative != ".." &&
        !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
}

internal static class JsonFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static T? Read<T>(string path, PortableVault? vault = null) where T : class
    {
        FileStream file;
        try { file = File.OpenRead(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        using (file)
        {
            if (vault == null) return JsonSerializer.Deserialize<T>(file, Options) ?? throw new InvalidDataException(CoreMessages.T("本机配置为空。"));
            var encrypted = new byte[checked((int)file.Length)];
            file.ReadExactly(encrypted);
            var plain = vault.Unprotect(encrypted, Path.GetFileName(path));
            try { return JsonSerializer.Deserialize<T>(plain, Options) ?? throw new IOException(CoreMessages.T("便携配置为空。")); }
            catch (JsonException ex) { throw new IOException(CoreMessages.T("无法读取便携配置。"), ex); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
    }

    public static void Write<T>(string path, T value, PortableVault? vault = null, bool keepPrevious = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (vault == null) JsonSerializer.Serialize(file, value, Options);
                else
                {
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Options);
                    try { file.Write(vault.Protect(bytes, Path.GetFileName(path))); }
                    finally { CryptographicOperations.ZeroMemory(bytes); }
                }
                file.Flush(flushToDisk: true);
            }
            if (keepPrevious && File.Exists(path))
                File.Replace(temporary, path, path + ".bak");
            else File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

public static class TerminalEncodings
{
    static TerminalEncodings() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static Encoding Get(string name) => Encoding.GetEncoding(name);

    public static string CanonicalName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "utf-8";
        try { return Get(name).WebName; }
        catch (ArgumentException) { return "utf-8"; }
    }
}
