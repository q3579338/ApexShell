using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    // Real bundled Xray on both ends, synthetic loopback destinations. Stand-ins wait for stdin
    // so the native launch and lifetime can be checked without starting an interactive desktop.
    private static async Task CheckDesktopNodeAsync(MainWindow owner, ServerProfile a, ServerProfile b,
        TcpListener left, TcpListener right, Process upstream, Func<Process> standIn)
    {
        var sessions = new Dictionary<string, (int Port, string Path, StreamWriter Input)>();
        owner.OpenSystemDesktop = (_, _) => throw new Exception("Direct fallback.");
        owner.OpenWorkspaceDesktop = (_, _) => throw new Exception("Embedded fallback.");
        owner.StartProxiedDesktop = info =>
        {
            if (info.FileName != Path.Combine(Environment.SystemDirectory, "mstsc.exe") || info.UseShellExecute)
                throw new Exception("Wrong desktop client.");
            string path = info.ArgumentList.Single();
            var lines = File.ReadAllLines(path, Encoding.Unicode);
            string Value(string prefix) => lines.Single(l => l.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
            var expected = Value("username:s:") == a.Username ? a : b;
            if (Path.GetFileName(path) != RemoteDesktop.DesktopFileName(expected.Name))
                throw new Exception("RDP proxy lost its connection title.");
            int port = int.Parse(Value("server port:i:"));
            if (Value("full address:s:") != $"127.0.0.1:{port}" ||
                Value("prompt for credentials:i:") != "1" || Value("authentication level:i:") != "2" ||
                Value("desktopwidth:i:") != "1440" || Value("desktopheight:i:") != "900" ||
                lines.Any(l => l.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                    l.Contains("vless", StringComparison.OrdinalIgnoreCase) || l.Contains(a.Route!.ProtectedNode!)))
                throw new Exception("Wrong proxied RDP configuration.");
            var process = standIn();
            sessions.Add(Value("username:s:"), (port, path, process.StandardInput));
            return process;
        };
        static async Task Exchange(int port, TcpListener target, byte tag)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var token = timeout.Token;
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, token);
            await client.GetStream().WriteAsync(new byte[] { tag }, token);
            using var peer = await target.AcceptTcpClientAsync(token);
            var buffer = new byte[1];
            await peer.GetStream().ReadExactlyAsync(buffer, token);
            if (buffer[0] != tag) throw new Exception("Crossed RDP sessions.");
            await peer.GetStream().WriteAsync(new byte[] { (byte)(tag + 1) }, token);
            await client.GetStream().ReadExactlyAsync(buffer, token);
            if (buffer[0] != tag + 1) throw new Exception("Wrong RDP reply.");
        }
        try
        {
            var stale = new ConnectionRow(a with { Route = null }, "");
            await owner.OpenDirectoryRowAsync(new ConnectionRow(b with { Id = Guid.NewGuid() }, ""));
            if (sessions.Count != 0) throw new Exception("Deleted search result still opened.");
            await Task.WhenAll(owner.OpenDirectoryRowAsync(stale), owner.OpenServerAsync(b)).WaitAsync(TimeSpan.FromSeconds(16));
            if (!RemoteDesktop.HasActiveTunnels) throw new Exception("No VLESS desktop exit warning.");
            var first = sessions[a.Username];
            var second = sessions[b.Username];
            if (first.Port == second.Port) throw new Exception("Reused a live RDP port.");
            await Task.WhenAll(Exchange(first.Port, left, 11), Exchange(second.Port, right, 21));
            first.Input.Close();
            for (int i = 0; i < 80 && File.Exists(first.Path); i++) await Task.Delay(50);
            if (File.Exists(first.Path) || !File.Exists(second.Path)) throw new Exception("Wrong desktop file cleanup.");
            await Exchange(second.Port, right, 33);
            upstream.Kill();
            await upstream.WaitForExitAsync();
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, second.Port);
            await client.GetStream().WriteAsync(new byte[] { 44 });
            await Task.Delay(500);
            if (right.Pending()) throw new Exception("Unavailable VLESS node caused direct RDP fallback.");
            RemoteDesktop.RemoveLaunchFilesOnExit();
            if (File.Exists(second.Path)) throw new Exception("Stale desktop file after exit.");
            Console.WriteLine("PASS stale/deleted search results, exit cleanup, mixed batch persisted, two native mstsc configurations, distinct concurrent loopback VLESS destinations, independent exit, upstream failure without direct fallback.");
        }
        finally
        {
            foreach (var entry in sessions.Values) entry.Input.Close();
        }
        for (int i = 0; i < 80 && RemoteDesktop.HasActiveTunnels; i++) await Task.Delay(50);
        if (RemoteDesktop.HasActiveTunnels || sessions.Values.Any(s => File.Exists(s.Path))) throw new Exception("RDP file leaked.");
    }
}
