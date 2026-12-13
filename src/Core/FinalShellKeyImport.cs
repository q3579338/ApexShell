using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SshWorkbench.Core;

public sealed record FinalShellKey(string Reference, string Name, byte[] Bytes);

public sealed class FinalShellKeyImport : IDisposable
{
    private const int MaxKeyBytes = 1024 * 1024;
    private readonly List<FinalShellKey> keys = [];
    public IReadOnlyList<FinalShellKey> Keys => keys;
    public bool HasCatalog { get; private set; }
    public HashSet<string> DeclaredReferences { get; } = new(StringComparer.Ordinal);
    public int Skipped { get; private set; }

    public static FinalShellKeyImport Read(string folder, IReadOnlyList<ReferencedKeyFile> files,
        IReadOnlySet<string>? allowedReferences = null)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (Path.GetFileName(root).Equals("conn", StringComparison.OrdinalIgnoreCase))
            root = Path.GetDirectoryName(root) ?? root;
        var batch = new FinalShellKeyImport();
        try
        {
            if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("请选择真实的 FinalShell 目录。");
            long total = 0;
            void Append(string reference, string name, byte[] bytes)
            {
                if ((total += bytes.Length) > 32L * 1024 * 1024 || batch.keys.Count >= 10000)
                {
                    CryptographicOperations.ZeroMemory(bytes);
                    throw new IOException("私钥总量过大，请分批导入。");
                }
                batch.keys.Add(new(reference, name, bytes));
            }
            var config = Inside(root, root, "config.json");
            if (config != null)
            {
                batch.HasCatalog = true;
                using var stream = new FileStream(config, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > 64L * 1024 * 1024) throw new IOException(CoreMessages.T("FinalShell 主配置超过 64 MiB。"));
                using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("secret_key_list", out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var record in list.EnumerateArray())
                    {
                        if (record.ValueKind != JsonValueKind.Object || Field(record, "delete_time") is not ("" or "0")) continue;
                        string id = Field(record, "id"), name = Field(record, "name");
                        if (allowedReferences != null && (id.Length == 0 || !allowedReferences.Contains("key/" + id))) continue;
                        if (id.Length > 0) batch.DeclaredReferences.Add("key/" + id);
                        var bytes = Unpack(Field(record, "key_data")) ?? ReadFile(root, root, Field(record, "private_key_path", "key_path", "identity_file"));
                        if (bytes == null) { batch.Skipped++; continue; }
                        // Entries without an ID are available in the library but cannot bind a connection by name.
                        Append(id.Length > 0 ? "key/" + id : "", name.Length > 0 ? name : "SSH 私钥", bytes);
                    }
            }
            foreach (var file in files.Distinct())
            {
                if (allowedReferences != null && !allowedReferences.Contains(file.Reference)) continue;
                var bytes = ReadFile(root, file.Directory, file.File) ?? ReadFile(root, root, file.File);
                if (bytes == null) { batch.Skipped++; continue; }
                Append(file.Reference, file.Name, bytes);
            }
            return batch;
        }
        catch { batch.Dispose(); throw; }
    }

    private static string Field(JsonElement record, params string[] names)
    {
        foreach (var name in names)
            if (record.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                return value.ToString().Trim();
        return "";
    }

    private static string? Inside(string root, string relativeTo, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            // Relative Windows paths can travel with a copied folder. Never reinterpret a drive or UNC path.
            if (!OperatingSystem.IsWindows())
            {
                if (value.Contains(':') || value.StartsWith('\\')) return null;
                value = value.Replace('\\', '/');
            }
            else if (value.StartsWith(@"\\", StringComparison.Ordinal) || value.AsSpan(Math.Min(value.Length, 2)).Contains(':')) return null;
            var full = Path.GetFullPath(value, relativeTo);
            string relative = Path.GetRelativePath(root, full);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return null;
            var part = root;
            foreach (var segment in relative.Split(Path.DirectorySeparatorChar))
            {
                part = Path.Combine(part, segment);
                if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint)) return null;
            }
            return File.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    private static byte[]? ReadFile(string root, string relativeTo, string value)
    {
        if (Inside(root, relativeTo, value) is not { } path || path.EndsWith(".pub", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > MaxKeyBytes) return null;
            var bytes = new byte[(int)stream.Length];
            try { stream.ReadExactly(bytes); if (IsPrivateKey(bytes)) return bytes; }
            catch { CryptographicOperations.ZeroMemory(bytes); throw; }
            CryptographicOperations.ZeroMemory(bytes);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static byte[]? Unpack(string value)
    {
        if (value.Length == 0 || value.Length > MaxKeyBytes * 2) return null;
        byte[] data;
        try { data = value.StartsWith("-----BEGIN ", StringComparison.Ordinal) ? Encoding.UTF8.GetBytes(value) : Convert.FromBase64String(value); }
        catch (FormatException) { return null; }
        if (data.Length <= MaxKeyBytes && IsPrivateKey(data)) return data;
        CryptographicOperations.ZeroMemory(data);
        return null;
    }

    private static bool IsPrivateKey(ReadOnlySpan<byte> data) =>
        data.StartsWith("-----BEGIN OPENSSH PRIVATE KEY-----"u8) || data.StartsWith("-----BEGIN RSA PRIVATE KEY-----"u8) ||
        data.StartsWith("-----BEGIN EC PRIVATE KEY-----"u8) || data.StartsWith("-----BEGIN PRIVATE KEY-----"u8) ||
        data.StartsWith("-----BEGIN ENCRYPTED PRIVATE KEY-----"u8) || data.StartsWith("-----BEGIN DSA PRIVATE KEY-----"u8);

    public void Dispose()
    {
        foreach (var key in keys) CryptographicOperations.ZeroMemory(key.Bytes);
        keys.Clear();
    }
}
