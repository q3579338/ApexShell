using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        var second = profile with { Id = Guid.NewGuid(), Name = "Second", Route = null };
        savedWorkspace.Servers.Add(second);
        using var left = new TcpListener(IPAddress.Loopback, 0);
        using var right = new TcpListener(IPAddress.Loopback, 0);
        left.Start();
        right.Start();
        var desktop = new ServerProfile(Guid.NewGuid(), "Desktop", "127.0.0.1", ((IPEndPoint)left.LocalEndpoint).Port,
            "left", Protocol: ProtocolKind.Rdp, RdpDisplay: new(1440, 900));
        var another = desktop with { Id = Guid.NewGuid(), Name = "Another", Username = "right", Port = ((IPEndPoint)right.LocalEndpoint).Port };
        savedWorkspace.Servers.AddRange([desktop, another]);
        store.Save(savedWorkspace);
        var chooser = new MainWindow(store, vault) { ShowActivated = false, ShowInTaskbar = false };
        chooser.Show();
        try
        {
            Click(chooser, "FolderManager");
            var manager = chooser.OwnedWindows.OfType<Window>().Single(w => w.IsVisible);
            manager.UpdateLayout();
            var tree = chooser.ServerTree;
            var rows = tree.Items.OfType<ServerTreeNode>().Where(n => n.Server != null)
                .Select(n => (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(n)).ToArray();
            if (rows.Length != 4) throw new Exception("Wrong number of VLESS test targets.");
            chooser.SelectRow(rows.Single(r => ((ServerTreeNode)r.DataContext).Server?.Id == desktop.Id), ModifierKeys.None);
            if (!chooser.MenuVless.IsEnabled) throw new Exception("RDP node assignment disabled.");
            chooser.SelectRow(rows[0], ModifierKeys.None);
            chooser.SelectRow(rows[^1], ModifierKeys.Shift);
            if (!chooser.MenuVless.IsEnabled || !chooser.MenuVless.Header.Equals(Ui.F($"为 {4} 条连接设置 VLESS…")))
                throw new Exception("Mixed RDP/SSH node assignment count mismatch.");
            var assign = NextDialog<Window>(manager, Ui.T("设置 VLESS 节点"), dialog =>
            {
                var list = Visuals<ListBox>(dialog).Single();
                if (list.Items.Count != 1 || list.SelectedIndex != -1) throw new Exception("Unexpected shared VLESS choices.");
                list.SelectedIndex = 0;
                Press(DialogDefault(dialog));
            });
            chooser.MenuVless.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, chooser.MenuVless));
            await assign;
            manager.Close();
        }
        finally { chooser.Close(); }
        savedWorkspace = store.Load();
        var savedProfile = savedWorkspace.Servers.Single(s => s.Id == profile.Id);
        var savedSecond = savedWorkspace.Servers.Single(s => s.Id == second.Id);
        desktop = savedWorkspace.Servers.Single(s => s.Id == desktop.Id);
        another = savedWorkspace.Servers.Single(s => s.Id == another.Id);
        if (savedWorkspace.Servers.Any(s => s.Route != route) || savedWorkspace.VlessNodes.Count != 1)
            throw new Exception("Mixed SSH and RDP profiles did not share the same route.");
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
            // This test listener only forwards to the ephemeral SSH and desktop fixtures on the same computer.
            await WriteConfig(upstream, new
            {
                log = new { loglevel = "none" },
                inbounds = new[] { new { listen = "127.0.0.1", port = proxyPort, protocol = "vless",
                    settings = new { clients = new[] { new { id } }, decryption = "none" } } },
                outbounds = new[] { new { protocol = "freedom", settings = new {
                    finalRules = new object[] { new { action = "allow", network = "tcp", ip = new[] { "127.0.0.1/32" },
                        port = $"{sshPort},{desktop.Port},{another.Port}" }, new { action = "block" } }
                } } }
            });
            var connect = window.Dispatcher.InvokeAsync<Task>(() => window.OpenServerAsync(savedProfile)).Task.Unwrap();
            await connect.WaitAsync(TimeSpan.FromSeconds(15));
            if (window.SessionTabs.SelectedItem is not MainWindow.SessionTab { Pane.ActiveShell: not null } tab)
                throw new Exception("VLESS SSH fixture failed: " + (window.SessionTabs.SelectedItem as MainWindow.SessionTab)?.Pane.TerminalMessage.Text);
            for (int i = 0; i < 60 && tab.Pane.FileGrid.Items.Count != 2; i++) await Task.Delay(70);
            if (tab.Pane.FileGrid.Items.Count != 2) throw new Exception("VLESS SFTP fixture failed.");
            await window.OpenServerAsync(savedSecond).WaitAsync(TimeSpan.FromSeconds(15));
            if (window.SessionTabs.SelectedItem is not MainWindow.SessionTab { Pane.ActiveShell: not null } other || tab == other)
                throw new Exception("Second session failed on a shared VLESS node.");
            for (int i = 0; i < 60 && other.Pane.FileGrid.Items.Count != 2; i++) await Task.Delay(70);
            if (other.Pane.FileGrid.Items.Count != 2 || tab.Pane.ActiveShell == null)
                throw new Exception("Expected two active SSH/SFTP tabs on one VLESS node.");
            Console.WriteLine("PASS two simultaneous loopback SSH/SFTP profiles reuse one encrypted VLESS node after reopening.");
            other.Pane.Disconnect();
            tab.Pane.Disconnect();
            await CheckDesktopNodeAsync(window, desktop, another, left, right, upstream, () => StartCore(bundled, true));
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
