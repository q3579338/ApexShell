using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SshWorkbench.Core;

[SupportedOSPlatform("windows")]
public sealed class WindowsCredentials(string prefix = "SshWorkbench") : ISshCredentials
{
    private const uint Generic = 1;
    private const uint PersistOnThisComputer = 2;
    private const int NotFound = 1168;

    public string? Read(ServerProfile server)
    {
        if (!CredRead(Target(server), Generic, 0, out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == NotFound) return null;
            throw new Win32Exception(error, CoreMessages.T("无法读取 Windows 凭据管理器。"));
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            return credential.BlobSize == 0 ? "" :
                Marshal.PtrToStringUni(credential.Blob, checked((int)(credential.BlobSize / 2)));
        }
        finally { CredFree(pointer); }
    }

    public void Save(ServerProfile server, string secret)
    {
        if (secret.Length > 1280) throw new ArgumentException(CoreMessages.T("密码超出 Windows 凭据管理器的长度限制。"));
        IntPtr blob = Marshal.StringToCoTaskMemUni(secret);
        try
        {
            var credential = new Credential
            {
                Type = Generic,
                TargetName = Target(server),
                Blob = blob,
                BlobSize = checked((uint)secret.Length * 2),
                Persist = PersistOnThisComputer,
                UserName = "SSH Workbench"
            };
            if (!CredWrite(ref credential, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), CoreMessages.T("无法保存到 Windows 凭据管理器。"));
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(blob); }
    }

    public void Forget(ServerProfile server)
    {
        if (CredDelete(Target(server), Generic, 0)) return;
        var error = Marshal.GetLastWin32Error();
        if (error != NotFound) throw new Win32Exception(error, CoreMessages.T("无法移除 Windows 凭据。"));
    }

    private string Target(ServerProfile server) => $"{prefix}/{SshCredentialIdentity.For(server, server.KeyPath)}";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint BlobSize;
        public IntPtr Blob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr pointer);
}
