using System.Security.Cryptography;
using System.Text;

namespace SshWorkbench.Core;

/// <summary>A portable data key, optionally wrapped with a master password.</summary>
public sealed class PortableVault : IDisposable
{
    public const string HeaderFile = "workspace.key";
    private const int SaltSize = 16, KeySize = 32, NonceSize = 12, TagSize = 16;
    private const int Iterations = 600_000;
    private static ReadOnlySpan<byte> Magic => "APXKEY01"u8;
    private static ReadOnlySpan<byte> OpenMagic => "APXOPEN1"u8;
    private readonly byte[] key;
    private readonly object headerGate = new();
    private byte[] headerHash;
    private bool disposed;

    private PortableVault(byte[] key, byte[] header)
    {
        this.key = key;
        headerHash = SHA256.HashData(header);
    }

    public static PortableVault Create(string directory, string? password)
    {
        Directory.CreateDirectory(directory);
        var key = RandomNumberGenerator.GetBytes(KeySize);
        try
        {
            var header = BuildHeader(key, password);
            try
            {
                WriteNew(Path.Combine(directory, HeaderFile), header);
                return new(key, header);
            }
            finally { CryptographicOperations.ZeroMemory(header); }
        }
        catch { CryptographicOperations.ZeroMemory(key); throw; }
    }

    public static bool RequiresPassword(string directory)
    {
        var header = ReadHeader(directory);
        try { return IsProtected(header); }
        finally { CryptographicOperations.ZeroMemory(header); }
    }

    public static PortableVault Open(string directory, string? password)
    {
        var header = ReadHeader(directory);
        try
        {
            if (!IsProtected(header))
            {
                var body = header.AsSpan(0, OpenMagic.Length + KeySize);
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(body), header.AsSpan(body.Length)))
                    throw new IOException(CoreMessages.T("便携工作区密钥校验失败，请从备份恢复 Data。"));
                return new(header.AsSpan(OpenMagic.Length, KeySize).ToArray(), header);
            }
            if (string.IsNullOrEmpty(password)) throw new ArgumentException(CoreMessages.T("请输入原工作区的主密码。"));
            var wrappingKey = Rfc2898DeriveBytes.Pbkdf2(password, header.AsSpan(Magic.Length, SaltSize), Iterations, HashAlgorithmName.SHA256, KeySize);
            try { return new(Decrypt(wrappingKey, header.AsSpan(Magic.Length + SaltSize), Magic), header); }
            finally { CryptographicOperations.ZeroMemory(wrappingKey); }
        }
        finally { CryptographicOperations.ZeroMemory(header); }
    }

    // Rewrap only the key. Connections, credentials and their references keep their original bytes.
    public void ChangePassword(string directory, string? password)
    {
        lock (headerGate)
        {
            byte[] copy;
            lock (key)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                copy = (byte[])key.Clone();
            }
            var temp = Path.Combine(directory, ".workspace-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var previous = ReadHeader(directory);
                try
                {
                    if (!CryptographicOperations.FixedTimeEquals(headerHash, SHA256.HashData(previous)))
                        throw new IOException(CoreMessages.T("工作区密钥文件已更改，请重新打开工作区。"));
                }
                finally { CryptographicOperations.ZeroMemory(previous); }
                var header = BuildHeader(copy, password);
                try
                {
                    WriteNew(temp, header);
                    File.Move(temp, Path.Combine(directory, HeaderFile), overwrite: true);
                    headerHash = SHA256.HashData(header);
                }
                finally { CryptographicOperations.ZeroMemory(header); }
            }
            finally { CryptographicOperations.ZeroMemory(copy); File.Delete(temp); }
        }
    }

    private static byte[] ReadHeader(string directory)
    {
        using var file = File.OpenRead(Path.Combine(directory, HeaderFile));
        if (file.Length is < 8 or > 128) throw new IOException(CoreMessages.T("便携数据的密钥文件不完整或版本不受支持。"));
        var header = new byte[(int)file.Length];
        file.ReadExactly(header);
        return header;
    }

    internal static bool IsProtected(ReadOnlySpan<byte> header)
    {
        if (header.Length == Magic.Length + SaltSize + NonceSize + TagSize + KeySize && header.StartsWith(Magic)) return true;
        if (header.Length == OpenMagic.Length + KeySize + SHA256.HashSizeInBytes && header.StartsWith(OpenMagic)) return false;
        throw new IOException(CoreMessages.T("无法识别便携数据的密钥文件。"));
    }

    private static byte[] BuildHeader(byte[] key, string? password)
    {
        if (password == null)
        {
            var header = new byte[OpenMagic.Length + KeySize + SHA256.HashSizeInBytes];
            OpenMagic.CopyTo(header);
            key.CopyTo(header, OpenMagic.Length);
            SHA256.HashData(header.AsSpan(0, OpenMagic.Length + KeySize), header.AsSpan(OpenMagic.Length + KeySize));
            return header;
        }
        if (password.Length < 8) throw new ArgumentException(CoreMessages.T("主密码至少需要 8 个字符。"));
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var wrappingKey = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
        try { return [.. Magic, .. salt, .. Encrypt(wrappingKey, key, Magic)]; }
        finally { CryptographicOperations.ZeroMemory(wrappingKey); }
    }

    private static void WriteNew(string path, byte[] header)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(header);
        file.Flush(true);
    }

    public byte[] Protect(ReadOnlySpan<byte> data, string purpose)
    {
        lock (key)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return Encrypt(key, data, Encoding.UTF8.GetBytes(purpose));
        }
    }

    public byte[] Unprotect(ReadOnlySpan<byte> data, string purpose)
    {
        lock (key)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            try { return Decrypt(key, data, Encoding.UTF8.GetBytes(purpose)); }
            catch (CryptographicException e) { throw new IOException(CoreMessages.T("便携数据校验失败，请检查文件是否完整。"), e); }
        }
    }

    internal static byte[] Encrypt(byte[] key, ReadOnlySpan<byte> plain, ReadOnlySpan<byte> context)
    {
        var result = new byte[NonceSize + TagSize + plain.Length];
        var nonce = result.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, result.AsSpan(NonceSize + TagSize), result.AsSpan(NonceSize, TagSize), context);
        return result;
    }

    internal static byte[] Decrypt(byte[] key, ReadOnlySpan<byte> data, ReadOnlySpan<byte> context)
    {
        if (data.Length < NonceSize + TagSize) throw new CryptographicException();
        var plain = new byte[data.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(data[..NonceSize], data[(NonceSize + TagSize)..], data.Slice(NonceSize, TagSize), plain, context);
        return plain;
    }

    public void Dispose()
    {
        lock (key)
        {
            CryptographicOperations.ZeroMemory(key);
            disposed = true;
        }
    }
}

public interface ISshCredentials
{
    string? Read(ServerProfile server);
    void Save(ServerProfile server, string secret);
    void Forget(ServerProfile server);
}

public sealed class PortableCredentials(string directory, PortableVault vault) : ISshCredentials
{
    private readonly string path = Path.Combine(directory, "ssh-credentials.apx");
    private readonly object gate = new();

    private string Identity(ServerProfile server)
    {
        // Keep the original SSH keys byte-for-byte compatible. A protocol change
        // must never allow either client to read the other client's password.
        if (server.Protocol == ProtocolKind.Rdp)
        {
            var identity = string.Join("\n", server.Host.Trim().TrimStart('[').TrimEnd(']').ToLowerInvariant(),
                server.Port, server.Username);
            return $"{server.Id:N}/rdp/{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))}";
        }
        var keyPath = server.ManagedKeyId is Guid id ? $"managed-key/{id:N}" :
            WorkspaceStore.StorePath(Path.GetDirectoryName(Path.GetFullPath(directory))!, server.KeyPath);
        return SshCredentialIdentity.For(server, keyPath);
    }

    public static PortableCredentials Create(string directory, PortableVault vault)
    {
        var result = new PortableCredentials(directory, vault);
        if (File.Exists(result.path)) throw new IOException(CoreMessages.T("此目录已经有 SSH 凭据文件。"));
        JsonFile.Write(result.path, new Dictionary<string, string>(), vault);
        return result;
    }

    private Dictionary<string, string> Load() => JsonFile.Read<Dictionary<string, string>>(path, vault)
        ?? throw new IOException(CoreMessages.T("便携目录中缺少 SSH 凭据文件，请还原完整的 Data 文件夹。"));

    public bool HasPassword(ServerProfile server)
    {
        lock (gate) return Load().GetValueOrDefault(Identity(server)) is { Length: > 0 };
    }

    // A workspace snapshot needs only presence flags. Decrypt the file once for the whole list.
    public IReadOnlyDictionary<Guid, bool> PasswordStatus(IEnumerable<ServerProfile> profiles)
    {
        lock (gate)
        {
            var entries = Load();
            return profiles.ToDictionary(s => s.Id, s => entries.GetValueOrDefault(Identity(s)) is { Length: > 0 });
        }
    }

    public string? Read(ServerProfile server)
    {
        lock (gate) return Load().GetValueOrDefault(Identity(server));
    }

    public int MigrateFrom(ISshCredentials source, IEnumerable<ServerProfile> profiles)
    {
        lock (gate)
        {
            var entries = Load();
            int copied = 0;
            foreach (var server in profiles)
            {
                if (server.Protocol != ProtocolKind.Ssh || source.Read(server) is not string secret) continue;
                entries[Identity(server)] = secret;
                copied++;
            }
            if (copied != 0) JsonFile.Write(path, entries, vault);
            return copied;
        }
    }

    public void Save(ServerProfile server, string secret)
    {
        lock (gate)
        {
            var entries = Load();
            entries[Identity(server)] = secret;
            JsonFile.Write(path, entries, vault);
        }
    }

    internal void ForgetExpired(IReadOnlySet<Guid> ids)
    {
        lock (gate)
        {
            var entries = Load();
            var removed = entries.Keys.Where(key => key.Length > 32 && key[32] == '/' &&
                Guid.TryParseExact(key.AsSpan(0, 32), "N", out var id) && ids.Contains(id)).ToArray();
            foreach (var key in removed) entries.Remove(key);
            if (removed.Length != 0) JsonFile.Write(path, entries, vault);
        }
    }

    public void Forget(ServerProfile server)
    {
        lock (gate)
        {
            var entries = Load();
            if (entries.Remove(Identity(server))) JsonFile.Write(path, entries, vault);
        }
    }
}

internal static class SshCredentialIdentity
{
    public static string For(ServerProfile server, string? keyPath)
    {
        var identity = string.Join("\n", server.Host.Trim().ToLowerInvariant(), server.Port, server.Username,
            server.Authentication, keyPath?.ToUpperInvariant());
        return $"{server.Id:N}/{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))}";
    }
}
