using SshWorkbench.Core;

// Only the parser and its form are linked from the Windows client.
// A shared workspace always uses the vault. There is no machine-specific fallback.
namespace SshWorkbench.Desktop;

internal static class WorkspaceFiles
{
    private static PortableVault Require(PortableVault? vault) =>
        vault ?? throw new InvalidOperationException("请先解锁工作区。");

    internal static byte[] Protect(byte[] bytes, string purpose, PortableVault? vault) =>
        Require(vault).Protect(bytes, purpose);

    internal static byte[] Unprotect(byte[] bytes, string purpose, PortableVault? vault) =>
        Require(vault).Unprotect(bytes, purpose);
}

internal static class Ui
{
    internal static string T(string message) => message.Replace("当前 Windows 用户", "当前工作区", StringComparison.Ordinal);
}
