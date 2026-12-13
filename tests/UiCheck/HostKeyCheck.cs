using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckHostKeyDecisions(string data, string destination, ServerProfile host, string fingerprint, string phrase)
    {
        var dir = Path.Combine(data, "host-key-check", "Data");
        using var vault = PortableWorkspace.Create(dir, null, null).Vault;
        var store = new WorkspaceStore(dir, vault);
        store.Save(new Workspace { Servers = [host] });
        new PortableCredentials(dir, vault).Save(host, phrase);
        var pins = new HostPins(dir, vault);
        var file = Path.Combine(dir, "host-keys.apx");
        var old = new HostIdentity(host.Host, host.Port, "ssh-ed25519", HostIdentity.Sha256([1, 2, 3]));
        var owner = new MainWindow(store) { ShowActivated = false, ShowInTaskbar = false };
        owner.Show();
        var pane = (SessionPane)typeof(MainWindow).GetMethod("CreateSession", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(owner, [host])!;
        var guard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        Exception? failure = null;
        string? click = null;
        bool first = true;
        guard.Tick += (_, _) =>
        {
            foreach (var dialog in owner.OwnedWindows.OfType<Window>().Where(w => w.IsVisible && w.Title is "安全警告" or "SSH 登录").ToArray())
            {
                try
                {
                    dialog.UpdateLayout();
                    var action = click ?? throw new Exception("Unexpected prompt after storing the matching host key.");
                    click = null;
                    var buttons = Visuals<Button>(dialog).Where(b => b.Content is string).ToArray();
                    if (dialog.Title != "安全警告" || !buttons.Select(b => (string)b.Content).SequenceEqual(["只接受本次", "接受并保存", "取消"]) ||
                        !buttons[2].IsDefault || !buttons[2].IsCancel || buttons.Take(2).Any(b => b.IsDefault || b.IsCancel))
                        throw new Exception("Unexpected host-key warning choices.");
                    var fields = Visuals<TextBox>(dialog).Where(b => b.IsReadOnly).ToArray();
                    if (fields.Length != (first ? 1 : 2) || fields[0].Text != fingerprint || !fields[0].IsVisible ||
                        !Visuals<TextBlock>(dialog).Any(t => t.Text.Contains(first ? "首次连接" : "已经改变") && t.Text.Contains(old.Endpoint)))
                        throw new Exception("Wrong host, fingerprint or warning.");
                    if (first) Capture(dialog, Path.Combine(destination, "host-key-first.png"));
                    if (action == "取消")
                    {
                        Capture(dialog, Path.Combine(destination, "host-key-changed-125.png"));
                        var link = Visuals<TextBlock>(dialog).SelectMany(t => t.Inlines.OfType<Hyperlink>()).Single();
                        link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent, link));
                        dialog.UpdateLayout();
                        if (!fields[1].IsVisible || fields[1].Text != old.Fingerprint) throw new Exception("Previous fingerprint unavailable.");
                        Capture(dialog, Path.Combine(destination, "host-key-expanded.png"));
                    }
                    if (action == "X") dialog.Close();
                    else Press(buttons.Single(b => b.Content.Equals(action)));
                }
                catch (Exception error) { failure = error; if (dialog.IsVisible) dialog.Close(); }
            }
        };
        async Task Connect(string? action, bool accepted)
        {
            click = action;
            await pane.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (failure != null) throw failure;
            if (click != null || (pane.ActiveShell != null) != accepted) throw new Exception($"Incorrect host key result for {action ?? "known"}.");
            if (!accepted) return;
            for (int i = 0; i < 70 && pane.FileGrid.Items.Count != 2; i++) await Task.Delay(80);
            if (pane.FileGrid.Items.Count != 2) throw new Exception("SFTP failed for approved peer.");
        }
        using (var cancelled = new CancellationTokenSource())
        {
            var opened = NextDialog<Window>(owner, "安全警告", _ => cancelled.Cancel());
            if (Dialogs.ConfirmHostKey(owner, old, null, cancelled.Token) != HostKeyDecision.Cancel)
                throw new Exception("Cancelled handshake accepted a host key.");
            await opened;
        }
        guard.Start();
        try
        {
            await Connect("只接受本次", true);
            pane.Disconnect();
            if (File.Exists(file)) throw new Exception("First-use Once persisted a key.");
            first = false;
            if (!pins.Verify(old, _ => true) || pins.Verify(old with { Fingerprint = fingerprint }, _ => true))
                throw new Exception("First-use callback replaced a known key.");
            var before = File.ReadAllBytes(file);
            foreach (var action in new[] { "X", "取消", "只接受本次" })
            {
                await Connect(action, action == "只接受本次");
                if (!before.SequenceEqual(File.ReadAllBytes(file))) throw new Exception("Unexpected host pin update.");
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var transport = new SshTransport(pins);
            try
            {
                using var files = await transport.OpenSftpAsync(host, phrase, timeout.Token);
                throw new Exception("Independent SFTP inherited temporary trust.");
            }
            catch (HostPinException) { }
            var alias = host with { Host = "other.invalid", Route = new RouteSettings(RouteKind.TcpRelay, "127.0.0.1", host.Port) };
            pins.Verify(old with { Host = alias.Host, Fingerprint = fingerprint }, _ => true);
            try
            {
                using var files = await transport.OpenSftpAsync(alias, phrase, timeout.Token, terminal: pane.ActiveShell);
                throw new Exception("SFTP fell back to a different endpoint with the same saved key.");
            }
            catch (HostPinException) { }
            pane.Disconnect();
            await Connect("接受并保存", true);
            if (pins.Get(host.Host, host.Port) != fingerprint) throw new Exception("Confirmed replacement not saved.");
            pane.Disconnect();
            await Connect(null, true);
            pane.Disconnect();
            pins.Forget(host.Host, host.Port);
            pins.Verify(old, _ => true);
            var concurrent = old with { Fingerprint = HostIdentity.Sha256([4, 5]) };
            try
            {
                using var session = await transport.OpenTerminalAsync(host, phrase, (_, _) =>
                {
                    pins.Forget(host.Host, host.Port);
                    pins.Verify(concurrent, _ => true);
                    return HostKeyDecision.Save;
                }, TerminalSize.Default, timeout.Token);
                throw new Exception("Stale host key decision overwrote another tab.");
            }
            catch (HostPinException) { }
            if (pins.Get(host.Host, host.Port) != concurrent.Fingerprint) throw new Exception("Lost concurrent pin.");
        }
        finally { guard.Stop(); pane.Close(); owner.Close(); }
        Console.WriteLine("PASS host-key warning order and defaults, handshake cancellation, first use, X/Cancel, session-only SSH + SFTP, isolated trust, endpoint mismatch, save, reconnect and stale update rejection.");
    }
}
