using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal static class WorkspaceFiles
{
    internal static string Extension(PortableVault? vault) => vault == null ? ".dpapi" : ".apx";

    internal static byte[] Protect(byte[] bytes, string purpose, PortableVault? vault) =>
        vault != null ? vault.Protect(bytes, purpose) : ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);

    internal static byte[] Unprotect(byte[] bytes, string purpose, PortableVault? vault) =>
        vault != null ? vault.Unprotect(bytes, purpose) : ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);

    internal static T Read<T>(string path, PortableVault? vault, string? purpose = null)
    {
        var bytes = Unprotect(File.ReadAllBytes(path), purpose ?? Path.GetFileName(path), vault);
        try { return JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException(Ui.T("数据文件为空。")); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static void Write<T>(string path, T value, PortableVault? vault, string? purpose = null)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        try { WriteBytes(path, bytes, vault, purpose); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static void WriteBytes(string path, byte[] plain, PortableVault? vault, string? purpose = null)
    {
        var encrypted = Protect(plain, purpose ?? Path.GetFileName(path), vault);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(encrypted);
                file.Flush(true);
            }
            if (File.Exists(path) && Path.GetFileNameWithoutExtension(path) is "command-library" or "local-tools")
                File.Replace(temporary, path, path + ".bak");
            else File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
