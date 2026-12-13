using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckImportedKeyTabs(string data, string destination, MethodInfo create, string keyFile, int port, string fingerprint)
    {
        var store = new WorkspaceStore(Path.Combine(data, "key-workspace"));
        var window = new MainWindow(store, new WindowsCredentials("ApexShell-UiCheck-" + Guid.NewGuid().ToString("N")))
        { ShowActivated = false, ShowInTaskbar = false };
        var source = Directory.CreateDirectory(Path.Combine(data, "key-source", "conn")).FullName;
        for (int i = 1; i <= 3; i++)
            File.WriteAllText(Path.Combine(source, $"{i}_connect_config.json"), JsonSerializer.Serialize(new
            {
                id = $"sample-{i}", name = $"本机演示 {i}", host = "127.0.0.1", port, conection_type = 100,
                user_name = i == 3 ? "unused" : "key-demo", authentication_type = i == 3 ? 1 : 2, secret_key_id = "shared-test-reference"
            }));
        window.Show();
        try
        {
            for (int pass = 0; pass < 3; pass++)
            {
                int iteration = pass;
                var errors = new TaskCompletionSource();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
                timer.Tick += (_, _) =>
                {
                    if (window.OwnedWindows.OfType<ImportResultWindow>().FirstOrDefault(w => w.IsVisible) is not { } dialog) return;
                    timer.Stop();
                    try
                    {
                        if (!dialog.PasswordWarning.IsVisible || !dialog.PasswordWarning.Text.Contains("登录密码无法导入") ||
                            (iteration > 0 && !dialog.Report.Text.Contains("3 条重复连接")))
                            throw new Exception("Missing first-run or duplicate-only import feedback.");
                        if (iteration < 2)
                        {
                            var group = dialog.KeyChoices.Items.Cast<ImportResultWindow.KeyChoice>().Single();
                            if (group.Profiles.Length != 2) throw new Exception("Shared SSH key was not grouped.");
                            if (iteration == 0) Capture(dialog, Path.Combine(destination, "import-result.png"));
                            else if (dialog.SelectKey(group, Path.ChangeExtension(keyFile, ".pub")) ||
                                !dialog.SelectKey(group, Path.ChangeExtension(keyFile, ".locked")) || !dialog.SelectKey(group, keyFile))
                                throw new Exception("Public/private key file validation failed.");
                        }
                        else if (dialog.KeyChoices.Items.Count != 0) throw new Exception("Reimport replaced a linked key.");
                        Click(dialog, "Finish");
                        errors.SetResult();
                    }
                    catch (Exception ex) { errors.SetException(ex); if (dialog.IsVisible) dialog.Close(); }
                };
                timer.Start();
                try
                {
                    await window.ImportFolderAsync(Directory.GetParent(source)!.FullName);
                    await errors.Task.WaitAsync(TimeSpan.FromSeconds(3));
                }
                finally { timer.Stop(); }
            }
            var workspace = store.Load();
            var host = workspace.Servers.First(p => p.Username == "key-demo");
            if (workspace.Servers.Count != 3 || workspace.Servers.Count(p => p.KeyPath == keyFile) != 2 ||
                host.ImportNote?.Contains(FinalShellImporter.MissingKeyNote) == true ||
                SshKeyFile.RequiresPassphrase(keyFile) || !SshKeyFile.RequiresPassphrase(Path.ChangeExtension(keyFile, ".locked")))
                throw new Exception("Stored key associations or passphrase detection are incorrect.");
            new HostPins(store.DirectoryPath).Verify(new(host.Host, port, "ssh-ed25519", fingerprint), _ => true);
            var pane = (SessionPane)create.Invoke(window, [host])!;
            await pane.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await Until(() => pane.ActiveShell != null && pane.FileGrid.Items.Count == 2);
            Console.WriteLine("PASS import result on first and repeated imports, public-key rejection, encrypted key detection, explicit shared private-key association, passwordless SSH and SFTP.");

            var first = (MainWindow.SessionTab)window.SessionTabs.SelectedItem;
            var secondPane = (SessionPane)create.Invoke(window, [workspace.Servers.Single(p => p.Username == "key-demo" && p.Id != host.Id)])!;
            var second = (MainWindow.SessionTab)window.SessionTabs.SelectedItem;
            var menu = window.SessionMenu;
            string[] expected = ["复制标签", "|", "连接", "连接全部", "|", "断开", "|", "关闭", "|", "关闭其他", "关闭全部"];
            if (!menu.Items.Cast<object>().Select(i => (i as MenuItem)?.Header?.ToString() ?? "|").SequenceEqual(expected))
                throw new Exception("Tab menu actions or separators differ from the reference.");

            async Task Open(MainWindow.SessionTab tab)
            {
                window.UpdateLayout();
                var row = (ListBoxItem)window.SessionTabs.ItemContainerGenerator.ContainerFromItem(tab);
                var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
                    BindingFlags.NonPublic | BindingFlags.Instance, null, [row, true, 3d, 4d], null)!;
                row.RaiseEvent(args);
                if (!ReferenceEquals(menu.Tag, tab) || !ReferenceEquals(window.SessionTabs.SelectedItem, tab))
                    throw new Exception("Right-click did not target its row.");
                menu.PlacementTarget = row;
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
                await Task.Delay(45);
            }
            async Task Invoke(MenuItem item)
            {
                if (!item.IsEnabled) throw new Exception($"Disabled menu item: {item.Header}");
                ((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)!).Invoke();
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                menu.IsOpen = false;
            }

            await Open(first);
            if (window.ConnectTab.IsEnabled || !window.DisconnectTab.IsEnabled || !window.ConnectAllTabs.IsEnabled)
                throw new Exception("Connected tab menu state is incorrect.");
            CaptureElement(menu, Path.Combine(destination, "tab-context-connected-125.png"));
            await Invoke(window.DisconnectTab);
            if (pane.ActiveShell is not null || pane.FileToolbar.IsEnabled || window.SessionTabs.Items.Count != 2)
                throw new Exception("Disconnect left transport active or removed the tab.");
            await Open(first);
            if (!window.ConnectTab.IsEnabled || window.DisconnectTab.IsEnabled) throw new Exception("Disconnected tab menu state is incorrect.");
            CaptureElement(menu, Path.Combine(destination, "tab-context-disconnected-125.png"));
            await Invoke(window.ConnectTab);
            await Until(() => pane.ActiveShell != null && pane.FileGrid.Items.Count == 2);
            var keptShell = pane.ActiveShell;
            await Open(first);
            await Invoke(window.ConnectAllTabs);
            await Until(() => secondPane.ActiveShell != null && secondPane.FileGrid.Items.Count == 2);
            if (pane.ActiveShell != keptShell || window.SessionTabs.Items.Count != 2) throw new Exception("Connect all reopened a live or saved-only profile.");
            await Open(second);
            await Invoke(window.DuplicateTab);
            await Until(() => window.SessionTabs.SelectedItem is MainWindow.SessionTab t && t != second && t.Pane.ActiveShell != null);
            var duplicate = (MainWindow.SessionTab)window.SessionTabs.SelectedItem;
            if (duplicate.Pane.Profile.Id != secondPane.Profile.Id || duplicate.Pane.ActiveShell == secondPane.ActiveShell ||
                window.SessionTabs.Items.Count != 3 || store.Load().Servers.Count != 3)
                throw new Exception("Duplicate did not create an independent session for the same connection.");
            await Open(second);
            if (window.ConnectAllTabs.IsEnabled) throw new Exception("No disconnected tabs remained.");
            await Invoke(window.CloseOneTab);
            if (window.SessionTabs.Items.Contains(second) || duplicate.Pane.ActiveShell == null) throw new Exception("Single close affected the wrong tab.");
            await Open(first);
            await Invoke(window.CloseOtherTabs);
            if (window.SessionTabs.Items.Count != 1 || pane.ActiveShell != keptShell) throw new Exception("Close other dropped the target session.");
            await Open(first);
            await Invoke(window.CloseEveryTab);
            if (window.SessionTabs.Items.Count != 0 || !window.WelcomePanel.IsVisible || store.Load().Servers.Count != 3)
                throw new Exception("Close all did not return to the directory with profiles intact.");
            Console.WriteLine("PASS WPF tab menu order, separators, states, nonselected target, all seven activated actions, SSH/SFTP reconnect, independent duplicate and preserved saved profiles.");
            var moved = Path.Combine(data, "relocated-key");
            File.Move(keyFile, moved);
            var wrongKey = Path.Combine(data, "unregistered-fixture-key");
            using (var rsa = RSA.Create(2048)) File.WriteAllText(wrongKey, rsa.ExportRSAPrivateKeyPem());
            try
            {
                int picked = 0;
                window.KeyFilePicker = (_, profile) => { picked++; return null; };
                await window.OpenServerAsync(host);
                if (picked != 1 || window.SessionTabs.Items.Count != 0) throw new Exception("Cancelling the missing-key picker opened a session.");
                window.KeyFilePicker = (_, profile) => { picked++; return wrongKey; };
                await window.OpenServerAsync(host);
                var rejected = (MainWindow.SessionTab)window.SessionTabs.SelectedItem;
                if (rejected.Pane.ActiveShell != null || !rejected.Pane.KeyFileButton.IsVisible)
                    throw new Exception("The wrong key could not be replaced from the session.");
                window.KeyFilePicker = (_, profile) => { picked++; return moved; };
                Click(rejected.Pane, "KeyFileButton");
                await Until(() => rejected.Pane.ActiveShell != null && rejected.Pane.FileGrid.Items.Count == 2);
                var linked = store.Load().Servers.Single(p => p.Id == host.Id);
                if (linked.KeyPath != moved || picked != 3 || window.SessionTabs.SelectedItem is not MainWindow.SessionTab { Pane.ActiveShell: not null })
                    throw new Exception("Choosing a replacement key did not persist and continue SSH login.");
                await window.OpenServerAsync(host);
                if (picked != 3 || window.SessionTabs.Items.Count != 2) throw new Exception("The same saved key prompted again.");
                Console.WriteLine("PASS missing-key picker cancellation, rejected key replacement within the same tab, persisted file and immediate SSH/SFTP login without reimport.");
            }
            finally { File.Move(moved, keyFile); File.Delete(wrongKey); }
        }
        finally
        {
            var close = typeof(MainWindow).GetMethod("CloseTab", BindingFlags.Instance | BindingFlags.NonPublic)!;
            foreach (var tab in window.SessionTabs.Items.Cast<MainWindow.SessionTab>().ToArray()) close.Invoke(window, [tab]);
            window.Close();
        }

        static async Task Until(Func<bool> success)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!success()) await Task.Delay(45, timeout.Token);
        }
    }
}
