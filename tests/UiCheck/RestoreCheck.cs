using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckWorkSessionRestore(MainWindow first, ServerProfile server, WorkspaceStore store)
    {
        if (server.Host != "127.0.0.1" || store.Vault == null ||
            !Path.GetFileName(store.DirectoryPath.TrimEnd(Path.DirectorySeparatorChar)).StartsWith("apex-tab-latency-", StringComparison.Ordinal))
            throw new InvalidOperationException("An isolated loopback fixture and scratch workspace are required.");

        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        static MainWindow[] Windows() => Application.Current.Windows.OfType<MainWindow>().ToArray();
        static MainWindow.SessionTab[] Tabs(MainWindow w) => w.SessionTabs.Items.Cast<MainWindow.SessionTab>().ToArray();
        static void Menu(ItemsControl parent, string header)
        {
            var item = parent.Items.OfType<MenuItem>().Single(m => Equals(m.Header, header));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        }
        static async Task WaitFor(Func<bool> ready, string failure)
        {
            for (int i = 0; i < 150 && !ready(); i++) await Task.Delay(60);
            if (!ready()) throw new Exception(failure);
        }
        static async Task Restore(MainWindow window, bool lastExit, bool accept)
        {
            var prompt = NextDialog<Window>(window, Ui.T("恢复工作现场"), dialog =>
            {
                dialog.UpdateLayout();
                var body = Visuals<TextBlock>(dialog).Select(t => t.Text).FirstOrDefault(s => s.Contains("重新连接"));
                if (body == null || !body.Contains("跳过 3 个") || !body.Contains("不会重放命令"))
                    throw new Exception("Missing restore preview or skipped targets.");
                var buttons = Body(dialog).Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
                if (!Equals(buttons.Single(b => b.IsDefault).Content, "否")) throw new Exception("Restore defaulted to login.");
                Press(buttons.Single(b => Equals(b.Content, accept ? "是" : "否")));
            });
            await window.RestoreWorkSessionAsync(lastExit).WaitAsync(TimeSpan.FromSeconds(60));
            await prompt;
        }
        var second = server with { Id = Guid.NewGuid(), Name = "Second" };
        var deleted = server with { Id = Guid.NewGuid(), Name = "Removed" };
        var moved = server with { Id = Guid.NewGuid(), Name = "Changed user" };
        var relay = server with
        {
            Id = Guid.NewGuid(), Name = "Changed relay",
            Route = new RouteSettings(RouteKind.TcpRelay, server.Host, server.Port == 65535 ? 65534 : server.Port + 1)
        };
        var vista = store.Load();
        vista.Servers.AddRange([second, deleted, moved, relay]);
        var auth = new PortableCredentials(store.DirectoryPath, store.Vault);
        var secret = auth.Read(server) ?? throw new Exception("Fixture missing its synthetic credential.");
        auth.Save(second, secret);
        var manual = Path.Combine(store.DirectoryPath, "saved-session.apx");
        var automatic = Path.Combine(store.DirectoryPath, "last-session.apx");
        try
        {
            if (typeof(MainWindow).GetMethod("Commit", hidden)!.Invoke(first, [vista, "fixture"]) is not true)
                throw new Exception("Could not create the workspace fixture.");
            await first.OpenServerBatchAsync([server.Id, second.Id, server.Id]).WaitAsync(TimeSpan.FromSeconds(30));
            var original = Tabs(first);
            if (original.Length != 3 || original.Any(t => t.Pane.ActiveShell == null)) throw new Exception("Initial SSH tabs failed.");
            var pane = original[0].Pane;
            first.SessionTabs.SelectedIndex = 0;
            var lastPrompt = typeof(SessionPane).GetField("lastTerminalDirectory", hidden)!;
            // The fixture's login prompt and the SFTP listing arrive independently.
            // Move the file browser after both, as the user would on a ready terminal.
            await WaitFor(() => Equals(lastPrompt.GetValue(pane), "~") && pane.FileGrid.ItemsSource != null &&
                pane.FileToolbar.IsEnabled, "Initial SSH prompt or SFTP listing did not arrive.");
            Click(pane, "FilesMode");
            await (Task)typeof(SessionPane).GetMethod("NavigateAsync", hidden)!.Invoke(pane, ["/documents", null, true])!;
            if (pane.CaptureFileView().Directory != "/documents") throw new Exception("Fixture did not change SFTP directory.");

            // These profiles will be removed or changed before the next launch. Never log into them.
            var create = typeof(MainWindow).GetMethod("CreateSession", hidden)!;
            create.Invoke(first, [deleted]);
            create.Invoke(first, [moved]);
            create.Invoke(first, [relay]);
            first.SessionTabs.SelectedIndex = 2;
            first.SessionTabs.SelectedIndex = 0;
            Menu(first.ViewActions, "左右分屏");
            first.SessionHost.ColumnDefinitions[0].Width = new GridLength(3, GridUnitType.Star);
            first.SessionHost.ColumnDefinitions[2].Width = new GridLength(2, GridUnitType.Star);
            Menu(first.WorkspaceActions, "保存当前工作现场");
            var saved = File.ReadAllBytes(manual);
            var plain = WorkspaceFiles.Read<JsonElement>(manual, store.Vault).GetRawText();
            if (saved.AsSpan().IndexOf("/documents"u8) >= 0 || !plain.Contains("/documents") || plain.Contains(secret)
                || plain.Contains(server.Host) || plain.Contains(server.Username) || plain.Contains("fixture-check"))
                throw new Exception("Session payload is unprotected or contains credential, command or connection data.");

            var peer = first.OpenWorkspaceWindow();
            await peer.OpenServerBatchAsync([second.Id, server.Id, second.Id]).WaitAsync(TimeSpan.FromSeconds(30));
            Menu(peer.ViewActions, "移到独立窗口");
            peer.SessionTabs.SelectedIndex = 1;
            Menu(peer.ViewActions, "上下分屏");
            if (pane.CaptureFileView() is not { Directory: "/documents", Files: true, Follow: true })
                throw new Exception($"Unexpected pre-exit file view: {pane.CaptureFileView()}.");
            peer.Close();
            first.Close();
            if (Windows().Length != 0 || !File.Exists(automatic) || !File.ReadAllBytes(manual).SequenceEqual(saved))
                throw new Exception("Sequential shutdown lost the last session or overwrote the manual save.");
            var exitView = WorkspaceFiles.Read<JsonElement>(automatic, store.Vault).GetProperty("Windows")[0].GetProperty("Tabs")[0].GetProperty("Files");
            if (exitView.GetProperty("Directory").GetString() != "/documents") throw new Exception($"Wrong exit snapshot: {exitView}.");

            vista.MoveToDeleted(new HashSet<Guid> { deleted.Id }, new HashSet<Guid>());
            int movedIndex = vista.Servers.FindIndex(s => s.Id == moved.Id);
            vista.Servers[movedIndex] = moved with { Username = "changed" };
            vista.Servers[vista.Servers.FindIndex(s => s.Id == relay.Id)] = relay with
            {
                Route = new RouteSettings(RouteKind.TcpRelay, server.Host, server.Port)
            };
            store.Save(vista);
            var workspaceFile = Path.Combine(store.DirectoryPath, "connections.apx");
            var before = File.ReadAllBytes(workspaceFile);
            var reopened = new MainWindow(store) { ShowActivated = false, ShowInTaskbar = false };
            reopened.Show();
            await Task.Delay(160);
            if (reopened.CommandSessions().Any()) throw new Exception("Startup silently restored SSH tabs.");
            await Restore(reopened, lastExit: true, accept: false);
            if (Windows().Length != 1 || reopened.CommandSessions().Any()) throw new Exception("Cancel started a session.");
            await Restore(reopened, lastExit: true, accept: true);
            var other = Windows().Single(w => w != reopened);
            var live = Tabs(reopened);
            var floating = Application.Current.Windows.OfType<DetachedTabWindow>().Single();
            if (!live.Select(t => t.Pane.Profile.Id).SequenceEqual([server.Id, second.Id, server.Id]) ||
                reopened.SessionTabs.SelectedIndex != 0 || reopened.SessionHost.ColumnDefinitions.Count != 3 ||
                Grid.GetColumn(live[2].View) != 2 || Math.Abs(reopened.SessionHost.ColumnDefinitions[0].Width.Value - .6) > .001 ||
                !Tabs(other).Select(t => t.Pane.Profile.Id).SequenceEqual([second.Id, server.Id]) ||
                other.SessionTabs.SelectedIndex != 1 || other.SessionHost.RowDefinitions.Count != 3 ||
                floating.WorkspaceWindow != other || floating.Content is not SessionPane detached || detached.Profile.Id != second.Id ||
                reopened.CommandSessions().Count() != 6 || reopened.CommandSessions().Any(t => t.Pane.ActiveShell == null))
                throw new Exception("Order, duplicate identity, selection, split pair, split ratio or detached session was lost.");
            await WaitFor(() => new[] { live[0].Pane, live[2].Pane }.All(p => p.FileGrid.ItemsSource != null && p.FileToolbar.IsEnabled) &&
                Equals(lastPrompt.GetValue(live[0].Pane), "~"), "Restored SSH prompt or SFTP listing failed.");
            await Task.Delay(200);
            if (live[0].Pane.CaptureFileView() is not { Directory: "/documents", Files: true, Follow: true } ||
                live[2].Pane.CaptureFileView().Directory != "/")
                throw new Exception($"Wrong restored SFTP views. Expected /documents and /, saw {live[0].Pane.CaptureFileView()} and {live[2].Pane.CaptureFileView()}. Exit state: {exitView}.");

            var previous = live[0].Pane.ActiveShell;
            await Restore(reopened, lastExit: false, accept: true);
            var extra = Windows().Single(w => w != reopened && w != other);
            if (Tabs(extra).Length != 3 || Tabs(extra).Any(t => t.Pane.ActiveShell == null) ||
                !ReferenceEquals(previous, live[0].Pane.ActiveShell) || !File.ReadAllBytes(workspaceFile).SequenceEqual(before))
                throw new Exception("Restoring over a busy workspace replaced an open session or changed the workspace.");
            var damaged = saved.ToArray();
            damaged[^1] ^= 1;
            File.WriteAllBytes(manual, damaged);
            await reopened.RestoreWorkSessionAsync(false);
            if (Windows().Length != 3 || reopened.CommandSessions().Count() != 9 ||
                !reopened.AppStatus.Text.Contains("无法恢复工作现场") || !File.ReadAllBytes(workspaceFile).SequenceEqual(before))
                throw new Exception("A corrupted session changed the workspace or opened a tab.");
            Console.WriteLine("PASS encrypted manual and exit snapshots, empty startup, confirmation/cancel, removed and retargeted tabs skipped, duplicate SSH order, two windows plus detached pane, split ratio/partner, SFTP path, non-destructive restore, corrupt file rejection.");
        }
        finally { foreach (var w in Windows()) w.Close(); }
    }
}
