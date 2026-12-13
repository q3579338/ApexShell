using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckVlessAsync(string data, string keyFile, int sshPort, string fingerprint, string executable)
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, "xray.exe");
        if (!File.Exists(bundled)) throw new FileNotFoundException("The test output is missing the bundled Xray core.", bundled);
        string missingLegacyPath = Path.Combine(data, "missing-xray", "xray.exe");
        foreach (string? path in new[] { null, "", missingLegacyPath, executable })
        {
            if (!string.Equals(XrayProxy.ResolveExecutable(path), bundled, StringComparison.OrdinalIgnoreCase))
                throw new Exception("The bundled Xray core was not selected with an unset or legacy path.");
        }

        var id = Guid.NewGuid().ToString();
        var testId = $"vless://{id}@127.0.0.1:9999";
        string pbk = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        foreach (var query in new[] { "type=tcp&security=tls", "type=ws&security=tls&host=example.test&path=%2Fsample",
            "type=grpc&security=tls&serviceName=fixture", "type=xhttp&security=tls&path=%2Fapi",
            $"type=tcp&security=reality&sni=example.test&pbk={pbk}&sid=abcd&fp=chrome&flow=xtls-rprx-vision" })
        {
            var parsed = VlessNode.Parse(testId + "?" + query + "#fixture");
            using var check = StartCore(bundled, true);
            await WriteConfig(check, new { outbounds = new[] { parsed.Outbound } });
            await check.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
            if (check.ExitCode != 0) throw new Exception("Xray rejected a supported transport configuration: " + query.Split('&')[0]);
        }
        bool rejected = false;
        try { VlessNode.Parse(testId + "?type=unknown"); } catch (ArgumentException) { rejected = true; }
        if (!rejected) throw new Exception("Unsupported VLESS link did not fail closed.");
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        int proxyPort = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        var store = new WorkspaceStore(Path.Combine(data, "vless-workspace"));
        var vault = new WindowsCredentials("ApexShell-UiCheck-" + Guid.NewGuid().ToString("N"));
        var route = VlessNode.Parse($"vless://{id}@127.0.0.1:{proxyPort}?type=tcp&security=none").Protect();
        var profile = new ServerProfile(Guid.NewGuid(), "本地代理测试", "127.0.0.1", sshPort, "key-demo",
            Authentication: AuthenticationKind.PrivateKey, KeyPath: keyFile, Route: route);
        store.Save(new Workspace { Servers = [profile] });
        var savedWorkspace = store.Load();
        var savedProfile = savedWorkspace.Servers.Single();
        if (JsonSerializer.Serialize(savedWorkspace).Contains(id, StringComparison.OrdinalIgnoreCase) || savedProfile.Route?.ProtectedNode == null)
            throw new Exception("Proxy credentials were stored as cleartext.");
        if (!string.IsNullOrEmpty(new LocalTools(store.DirectoryPath).Preferences.XrayPath))
            throw new Exception("The fresh VLESS workspace already has a custom Xray path.");
        new HostPins(store.DirectoryPath).Verify(new(savedProfile.Host, sshPort, "ssh-ed25519", fingerprint), _ => true);
        using var upstream = StartCore(executable, false);
        var window = new MainWindow(store, vault) { ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            // This test listener only forwards to the ephemeral SSH fixture on the same computer.
            await WriteConfig(upstream, new
            {
                log = new { loglevel = "none" },
                inbounds = new[] { new { listen = "127.0.0.1", port = proxyPort, protocol = "vless",
                    settings = new { clients = new[] { new { id } }, decryption = "none" } } },
                outbounds = new[] { new { protocol = "freedom", settings = new {
                    redirect = $"127.0.0.1:{sshPort}",
                    finalRules = new object[] { new { action = "allow", network = "tcp", ip = new[] { "127.0.0.1/32" }, port = sshPort }, new { action = "block" } }
                } } }
            });
            var connect = window.Dispatcher.InvokeAsync<Task>(() => window.OpenServerAsync(savedProfile)).Task.Unwrap();
            await connect.WaitAsync(TimeSpan.FromSeconds(15));
            if (window.SessionTabs.SelectedItem is not MainWindow.SessionTab { Pane.ActiveShell: not null } tab)
                throw new Exception("VLESS SSH fixture failed: " + (window.SessionTabs.SelectedItem as MainWindow.SessionTab)?.Pane.TerminalMessage.Text);
            for (int i = 0; i < 60 && tab.Pane.FileGrid.Items.Count != 2; i++) await Task.Delay(70);
            if (tab.Pane.FileGrid.Items.Count != 2) throw new Exception("VLESS SFTP fixture failed.");
            tab.Pane.Disconnect();
            upstream.Kill();
            await upstream.WaitForExitAsync();
            await tab.Pane.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(18));
            if (tab.Pane.ActiveShell != null) throw new Exception("An unavailable proxy fell back to a direct SSH connection.");
            Console.WriteLine("PASS bundled Xray selected with unset, missing, and existing legacy paths; raw/TLS, WS/TLS, gRPC/TLS, XHTTP/TLS and REALITY/Vision configurations validated.");
            Console.WriteLine("PASS persisted encrypted VLESS node connects to loopback SSH and SFTP with bundled Xray and no file picker. An unavailable proxy fails closed.");
        }
        finally
        {
            var close = typeof(MainWindow).GetMethod("CloseTab", BindingFlags.Instance | BindingFlags.NonPublic)!;
            foreach (var tab in window.SessionTabs.Items.Cast<MainWindow.SessionTab>().ToArray()) close.Invoke(window, [tab]);
            window.Close();
            if (!upstream.HasExited) upstream.Kill();
            await upstream.WaitForExitAsync();
        }

        static Process StartCore(string path, bool verify)
        {
            var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false) };
            foreach (var arg in new[] { "run", "-format", "json", "-config", "stdin:" }) info.ArgumentList.Add(arg);
            if (verify) info.ArgumentList.Add("-test");
            var child = Process.Start(info)!;
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();
            return child;
        }

        static async Task WriteConfig(Process child, object config)
        {
            await child.StandardInput.WriteAsync(JsonSerializer.Serialize(config));
            child.StandardInput.Close();
        }
    }
}
