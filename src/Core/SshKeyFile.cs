using System.Security.Cryptography;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace SshWorkbench.Core;

public static class SshKeyFile
{
    public static bool RequiresPassphrase(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new IOException(CoreMessages.T("请为此连接选择本机 SSH 私钥文件。"));
        if (Path.GetExtension(path).Equals(".pub", StringComparison.OrdinalIgnoreCase))
            throw new IOException(CoreMessages.T("选中的是公钥，请选择配对的 SSH 私钥文件。"));
        try
        {
            using var key = new PrivateKeyFile(path);
            return false;
        }
        catch (SshPassPhraseNullOrEmptyException) { return true; }
        catch (Exception error) when (error is SshException or ArgumentException or FormatException or CryptographicException or NotSupportedException)
        { throw new IOException(CoreMessages.T("无法识别这份 SSH 私钥。请选择 OpenSSH 或 PEM 格式的私钥文件。"), error); }
    }
}
