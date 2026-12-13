using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal sealed class XrayProxy : IDisposable
{
    private readonly Process process;
    private readonly SafeFileHandle job;

    internal static string ResolveExecutable(string? customPath)
    {
        // Always prefer the bundled binary, even after importing old machine-specific settings.
        string bundled = Path.Combine(AppContext.BaseDirectory, "xray.exe");
        if (File.Exists(bundled)) return bundled;
        throw new IOException(Ui.T("缺少内置 VLESS 组件，请重新解压完整的 ApexShell 便携包。"));
    }

    private static void ValidateExecutable(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !Path.GetFileName(path).Equals("xray.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new IOException(Ui.T("无法打开内置 VLESS 组件，请检查便携包是否完整。"));
    }

    private XrayProxy(ProcessStartInfo start)
    {
        job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid) { job.Dispose(); throw new Win32Exception(Marshal.GetLastWin32Error()); }
        var limits = new JobLimits { Basic = new BasicLimits { Flags = 0x2000 } }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        try
        {
            if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<JobLimits>()))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            process = Process.Start(start) ?? throw new IOException(Ui.T("无法启动本机 Xray。"));
            if (!AssignProcessToJobObject(job, process.Handle))
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error());
                try { if (!process.HasExited) process.Kill(); } finally { process.Dispose(); }
                throw error;
            }
        }
        catch { job.Dispose(); throw; }
    }

    internal static async Task<SshRoute> StartAsync(string executable, RouteSettings settings, Guid destination, CancellationToken token, PortableVault? vault = null)
    {
        ValidateExecutable(executable);
        var node = VlessNode.Load(settings, vault);
        using var reserved = new TcpListener(IPAddress.Loopback, 0);
        reserved.Start();
        int port = ((IPEndPoint)reserved.LocalEndpoint).Port;
        string user = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        string pass = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var config = new
        {
            log = new { loglevel = "none" },
            inbounds = new[] { new { listen = "127.0.0.1", port, protocol = "socks",
                settings = new { auth = "password", accounts = new[] { new { user, pass } }, udp = false } } },
            outbounds = new[] { node.Outbound }
        };
        token.ThrowIfCancellationRequested();
        reserved.Stop();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(executable)!, RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false), RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "run", "-format", "json", "-config", "stdin:" }
        };
        var proxy = new XrayProxy(start);
        try
        {
            proxy.process.BeginOutputReadLine();
            proxy.process.BeginErrorReadLine();
            await proxy.process.StandardInput.WriteAsync(JsonSerializer.Serialize(config).AsMemory(), token);
            proxy.process.StandardInput.Close();
            using var ready = CancellationTokenSource.CreateLinkedTokenSource(token);
            ready.CancelAfter(TimeSpan.FromSeconds(10));
            while (true)
            {
                ready.Token.ThrowIfCancellationRequested();
                if (proxy.process.HasExited) throw new IOException(Ui.T("无法载入 VLESS 节点，请核对分享链接。"));
                using var client = new TcpClient(AddressFamily.InterNetwork);
                try { await client.ConnectAsync(IPAddress.Loopback, port, ready.Token); }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
                { await Task.Delay(55, ready.Token); continue; }
                using var stream = client.GetStream();
                var reply = new byte[2];
                await stream.WriteAsync(new byte[] { 5, 1, 2 }, ready.Token);
                await stream.ReadExactlyAsync(reply, ready.Token);
                if (reply[0] != 5 || reply[1] != 2) throw new IOException(Ui.T("本机代理端口未通过身份验证。"));
                byte[] auth = [1, (byte)user.Length, .. Encoding.ASCII.GetBytes(user), (byte)pass.Length, .. Encoding.ASCII.GetBytes(pass)];
                await stream.WriteAsync(auth, ready.Token);
                await stream.ReadExactlyAsync(reply, ready.Token);
                if (reply[0] != 1 || reply[1] != 0) throw new IOException(Ui.T("本机会话代理认证失败。"));
                break;
            }
            return new SshRoute(destination, port, user, pass, proxy);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { proxy.Dispose(); throw new IOException(Ui.T("等待本机 Xray 启动超时。")); }
        catch { proxy.Dispose(); throw; }
    }

    public void Dispose() { job.Dispose(); process.Dispose(); }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public BasicLimits Basic;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref JobLimits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
}
