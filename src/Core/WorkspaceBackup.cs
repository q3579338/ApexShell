using System.Security.Cryptography;

namespace SshWorkbench.Core;

public sealed record BackupSummary(int Servers, int Groups, int Commands, int Keys);

// Version 1 has fixed slots. Neither paths nor executable files come from the archive.
public sealed class WorkspaceBackup : IDisposable
{
    private static ReadOnlySpan<byte> Magic => "APXBAK01"u8;
    private const int SaltSize = 16, MaxBytes = 128 * 1024 * 1024;
    private static readonly string[] Slots = [PortableVault.HeaderFile, "connections.apx", "ssh-credentials.apx",
        "ssh-keys.apx", "host-keys.apx", "local-tools.apx", "command-library.apx", "window.apx", "recent.apx"];
    private readonly byte[] payload;
    private readonly ReadOnlyMemory<byte>[] files = new ReadOnlyMemory<byte>[Slots.Length];
    private bool disposed;
    public BackupSummary Summary { get; }
    public DateTimeOffset Created { get; }
    public bool ProtectedWorkspace { get; }

    private WorkspaceBackup(byte[] plain)
    {
        payload = plain;
        using var reader = new BinaryReader(new MemoryStream(plain, false));
        Created = DateTimeOffset.FromUnixTimeSeconds(reader.ReadInt64());
        Summary = new(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
        for (int i = 0; i < Slots.Length; i++)
        {
            int size = reader.ReadInt32();
            if (size < 0 || (size == 0 && (i < 3 || i == 3 && Summary.Keys > 0)) ||
                size > plain.Length - reader.BaseStream.Position)
                throw new InvalidDataException(CoreMessages.T("备份中缺少文件或数据长度错误。"));
            files[i] = plain.AsMemory((int)reader.BaseStream.Position, size);
            reader.BaseStream.Position += size;
        }
        if (reader.BaseStream.Position != plain.Length) throw new InvalidDataException(CoreMessages.T("备份格式不受支持。"));
        ProtectedWorkspace = PortableVault.IsProtected(files[0].Span);
    }

    private static byte[] Derive(string password, ReadOnlySpan<byte> salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 600_000, HashAlgorithmName.SHA256, 32);

    public static void Export(string directory, string target, string password, BackupSummary counts)
    {
        if (password.Length < 8 || string.IsNullOrWhiteSpace(password)) throw new ArgumentException(CoreMessages.T("备份密码至少需要 8 个字符。"));
        if (!Path.GetExtension(target).Equals(".apexbak", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(CoreMessages.T("备份文件的扩展名应为 .apexbak。"));
        var handles = new FileStream?[Slots.Length];
        byte[]? plain = null;
        try
        {
            long total = sizeof(long) + (4 + Slots.Length) * sizeof(int);
            for (int i = 0; i < Slots.Length; i++)
            {
                string path = Path.Combine(directory, Slots[i]);
                try
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException(CoreMessages.T("工作区文件不能是链接。"));
                    var f = handles[i] = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (f.Length == 0 || f.Length > MaxBytes - total) throw new InvalidDataException(CoreMessages.T("文件为空或配置总量超过 128 MB。"));
                    total += f.Length;
                }
                catch (FileNotFoundException) when (i >= 3 && !(i == 3 && counts.Keys > 0)) { }
            }
            plain = new byte[(int)total];
            using (var stream = new MemoryStream(plain))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                writer.Write(counts.Servers);
                writer.Write(counts.Groups);
                writer.Write(counts.Commands);
                writer.Write(counts.Keys);
                foreach (var file in handles)
                {
                    writer.Write((int)(file?.Length ?? 0));
                    if (file == null) continue;
                    file.ReadExactly(plain.AsSpan((int)stream.Position, (int)file.Length));
                    stream.Position += file.Length;
                }
            }
            using var check = new WorkspaceBackup(plain);
            byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
            byte[] key = Derive(password, salt);
            byte[] encrypted;
            try { encrypted = PortableVault.Encrypt(key, plain, Magic); }
            finally { CryptographicOperations.ZeroMemory(key); }
            string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(Magic);
                    output.Write(salt);
                    output.Write(encrypted);
                    output.Flush(true);
                }
                File.Move(temp, target, true);
            }
            finally { File.Delete(temp); }
        }
        finally
        {
            if (plain != null) CryptographicOperations.ZeroMemory(plain);
            foreach (var file in handles) file?.Dispose();
        }
    }

    public static WorkspaceBackup Open(string path, string password) => Open(path, password, out _);

    public static WorkspaceBackup Open(string path, string password, out string digest)
    {
        using var input = File.OpenRead(path);
        if (input.Length < Magic.Length + SaltSize + 28 || input.Length > MaxBytes + Magic.Length + SaltSize + 28)
            throw new InvalidDataException(CoreMessages.T("备份文件不完整或超过大小限制。"));
        var buffer = new byte[(int)input.Length];
        input.ReadExactly(buffer);
        digest = Convert.ToHexString(SHA256.HashData(buffer));
        if (!buffer.AsSpan().StartsWith(Magic)) throw new InvalidDataException(CoreMessages.T("无法识别这个版本的 ApexShell 备份。"));
        byte[] key = Derive(password, buffer.AsSpan(Magic.Length, SaltSize));
        try
        {
            var plain = PortableVault.Decrypt(key, buffer.AsSpan(Magic.Length + SaltSize), Magic);
            try { return new WorkspaceBackup(plain); }
            catch { CryptographicOperations.ZeroMemory(plain); throw; }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public void RestoreNew(string destination)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        string staging = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, ".ApexShell-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            for (int i = 0; i < files.Length; i++)
            {
                if (files[i].IsEmpty) continue;
                using var file = new FileStream(Path.Combine(staging, Slots[i]), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                file.Write(files[i].Span);
                file.Flush(true);
            }
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: false);
            Directory.Move(staging, destination);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(payload);
        disposed = true;
    }
}
