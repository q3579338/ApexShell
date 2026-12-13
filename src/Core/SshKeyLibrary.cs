using System.Security.Cryptography;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace SshWorkbench.Core;

public sealed record SshKeyInfo(Guid Id, string Name, string Type, int Bits, string Fingerprint, string FileDigest);
public sealed class KeyPasswordRequiredException(Exception cause) : IOException(CoreMessages.T("该私钥受口令保护，请填写私钥密码。"), cause);

public sealed class SshKeyLibrary
{
    private sealed record StoredKey(SshKeyInfo Info, byte[] File, string? Passphrase);
    private readonly string path;
    private readonly PortableVault vault;
    private readonly object gate = new();
    private IReadOnlyDictionary<Guid, SshKeyInfo> metadata;
    public IReadOnlyDictionary<Guid, SshKeyInfo> Entries => Volatile.Read(ref metadata);

    public SshKeyLibrary(string directory, PortableVault vault)
    {
        this.vault = vault;
        path = Path.Combine(directory, "ssh-keys.apx");
        var keys = Read();
        try { metadata = Index(keys); }
        finally { Clear(keys); }
    }

    public SshKeyInfo Save(Guid? existing, string name, string? sourceFile, string? passphrase)
    {
        if (sourceFile == null) return Store(existing, name, null, null, false);
        if (Path.GetExtension(sourceFile).Equals(".pub", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(CoreMessages.T("选中的是公钥，请选择配对的 SSH 私钥。"));
        using var source = File.OpenRead(sourceFile);
        if (source.Length is <= 0 or > 1048576) throw new ArgumentException(CoreMessages.T("请选择有效的 SSH 私钥文件（不超过 1 MB）。"));
        var bytes = new byte[(int)source.Length];
        try { source.ReadExactly(bytes); return Store(existing, name, bytes, passphrase, false); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public SshKeyInfo Import(string name, byte[] bytes, string? passphrase) => Store(null, name, bytes, passphrase, true);

    internal static SshKeyInfo Describe(string name, byte[] bytes, string? passphrase = null)
    {
        using var parsed = Parse(bytes, passphrase);
        var algorithm = parsed.HostKeyAlgorithms.First();
        string type = algorithm.Name switch
        {
            "ssh-ed25519" => "Ed25519",
            var value when value.Contains("rsa", StringComparison.OrdinalIgnoreCase) => "RSA",
            var value when value.StartsWith("ecdsa-", StringComparison.Ordinal) => "ECDSA",
            var value => value
        };
        return new(Guid.NewGuid(), name, type, type == "Ed25519" ? 256 : parsed.Key.KeyLength,
            Convert.ToHexString(SHA256.HashData(algorithm.Data)), Convert.ToHexString(SHA256.HashData(bytes)));
    }

    private void RequireCurrent(List<StoredKey> keys)
    {
        var index = Entries;
        if (keys.Count != index.Count || keys.Any(k => !index.TryGetValue(k.Info.Id, out var info) || info != k.Info))
            throw new IOException("工作区密钥库已变化，请重新打开工作区后导入。");
    }

    // Validate all selected keys before one vault write. The migration scope owns the borrowed buffers.
    internal Dictionary<string, Guid> ImportBatch(IEnumerable<(FinalShellKey Source, string? Passphrase)> selected)
    {
        lock (gate)
        {
            var keys = Read();
            int previous = keys.Count;
            try
            {
                RequireCurrent(keys);
                var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
                var names = keys.Select(k => k.Info.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var known = keys.GroupBy(k => k.Info.Fingerprint).ToDictionary(g => g.Key, g => g.First().Info);
                var digests = keys.GroupBy(k => k.Info.FileDigest).ToDictionary(g => g.Key, g => g.First().Info);
                foreach (var (source, passphrase) in selected)
                {
                    string digest = Convert.ToHexString(SHA256.HashData(source.Bytes));
                    if (!digests.TryGetValue(digest, out var info))
                    {
                        var parsed = Describe(source.Name, source.Bytes, passphrase);
                        if (!known.TryGetValue(parsed.Fingerprint, out info))
                        {
                            string label = parsed.Name;
                            for (int suffix = 2; !names.Add(label); suffix++) label = $"{parsed.Name} ({suffix})";
                            info = parsed with { Name = label };
                            keys.Add(new(info, source.Bytes, string.IsNullOrEmpty(passphrase) ? null : passphrase));
                            known.Add(info.Fingerprint, info);
                        }
                        digests.Add(digest, info);
                    }
                    result.Add(source.Reference, info.Id);
                }
                if (keys.Count != previous) Persist(keys);
                return result;
            }
            finally
            {
                for (int i = 0; i < previous; i++) CryptographicOperations.ZeroMemory(keys[i].File);
            }
        }
    }

    internal void Reload()
    {
        lock (gate)
        {
            var keys = Read();
            try { Volatile.Write(ref metadata, Index(keys)); }
            finally { Clear(keys); }
        }
    }

    private SshKeyInfo Store(Guid? existing, string name, byte[]? bytes, string? passphrase, bool reuse)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException(CoreMessages.T("请输入密钥名称。"));
        SshKeyInfo? material = null;
        if (bytes != null)
        {
            var digest = Convert.ToHexString(SHA256.HashData(bytes));
            if (reuse && Entries.Values.FirstOrDefault(k => k.FileDigest == digest) is { } known) return known;
            material = Describe(name, bytes, passphrase) with { Id = existing ?? Guid.NewGuid() };
        }
        lock (gate)
        {
            var keys = Read();
            try
            {
                int index = existing.HasValue ? keys.FindIndex(k => k.Info.Id == existing.Value) : -1;
                if (existing.HasValue && index < 0) throw new IOException(CoreMessages.T("这把私钥已经删除。"));
                if (reuse && material != null && keys.Find(k => k.Info.Fingerprint == material.Fingerprint) is { } same) return same.Info;
                string label = name;
                for (int suffix = 2; keys.Any(k => k.Info.Id != existing && k.Info.Name.Equals(label, StringComparison.OrdinalIgnoreCase)); suffix++)
                {
                    if (!reuse) throw new ArgumentException(CoreMessages.T("已有同名密钥，请使用其他名称。"));
                    label = $"{name} ({suffix})";
                }
                StoredKey updated;
                if (material != null && bytes != null)
                    updated = new(material with { Name = label }, bytes, string.IsNullOrEmpty(passphrase) ? null : passphrase);
                else if (index >= 0)
                    updated = keys[index] with { Info = keys[index].Info with { Name = label } };
                else throw new ArgumentException(CoreMessages.T("请选择 SSH 私钥文件。"));
                if (index < 0) keys.Add(updated);
                else
                {
                    if (bytes != null) CryptographicOperations.ZeroMemory(keys[index].File);
                    keys[index] = updated;
                }
                Persist(keys);
                return updated.Info;
            }
            finally { Clear(keys, bytes); }
        }
    }

    public void Delete(Guid id)
    {
        lock (gate)
        {
            var keys = Read();
            try
            {
                var key = keys.Find(k => k.Info.Id == id);
                if (key == null) return;
                CryptographicOperations.ZeroMemory(key.File);
                keys.Remove(key);
                Persist(keys);
            }
            finally { Clear(keys); }
        }
    }

    public PrivateKeyFile Open(Guid id)
    {
        lock (gate)
        {
            var keys = Read();
            try
            {
                var key = keys.Find(k => k.Info.Id == id) ?? throw new IOException(CoreMessages.T("此连接使用的私钥已经移除，请重新选择。"));
                return Parse(key.File, key.Passphrase);
            }
            finally { Clear(keys); }
        }
    }

    private static PrivateKeyFile Parse(byte[] bytes, string? passphrase)
    {
        // SSH.NET's encrypted PKCS#8 reader may otherwise try an empty password and throw a padding error.
        if (string.IsNullOrEmpty(passphrase) && bytes.AsSpan().StartsWith("-----BEGIN ENCRYPTED PRIVATE KEY-----"u8))
            throw new KeyPasswordRequiredException(new InvalidOperationException());
        using var stream = new MemoryStream(bytes, writable: false);
        try { return new PrivateKeyFile(stream, string.IsNullOrEmpty(passphrase) ? null : passphrase); }
        catch (SshPassPhraseNullOrEmptyException ex) { throw new KeyPasswordRequiredException(ex); }
        catch (Exception ex) when (ex is SshException or CryptographicException or Org.BouncyCastle.Crypto.CryptoException or
            FormatException or ArgumentException or NotSupportedException or InvalidDataException or InvalidOperationException or IOException)
        { throw new IOException(CoreMessages.T("无法打开私钥，请核对文件格式和私钥密码。"), ex); }
    }

    private List<StoredKey> Read() => JsonFile.Read<List<StoredKey>>(path, vault) ?? [];
    private static Dictionary<Guid, SshKeyInfo> Index(List<StoredKey> entries) => entries.ToDictionary(k => k.Info.Id, k => k.Info);
    private void Persist(List<StoredKey> keys)
    {
        var next = Index(keys);
        JsonFile.Write(path, keys, vault);
        Volatile.Write(ref metadata, next);
    }
    private static void Clear(List<StoredKey> keys, byte[]? borrowed = null)
    {
        foreach (var key in keys) if (!ReferenceEquals(key.File, borrowed)) CryptographicOperations.ZeroMemory(key.File);
    }
}
