using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static Task NextDialog<T>(Window owner, string title, Action<T> action) where T : Window
    {
        var done = new TaskCompletionSource();
        var elapsed = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            if (owner.OwnedWindows.OfType<T>().FirstOrDefault(w => w.IsVisible && w.Title == title) is not { } dialog)
            {
                if (elapsed.Elapsed > TimeSpan.FromSeconds(10)) { timer.Stop(); done.TrySetException(new Exception($"Dialog did not appear: {title}")); }
                return;
            }
            timer.Stop();
            try { action(dialog); done.SetResult(); }
            catch (Exception ex) { if (dialog.IsVisible) dialog.Close(); done.SetException(ex); }
        };
        timer.Start();
        return done.Task;
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Visuals<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static StackPanel Body(Window window) => (StackPanel)((ScrollViewer)window.Content).Content;
    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    private static Button DialogDefault(Window window) => Body(window).Children.OfType<StackPanel>()
        .SelectMany(row => row.Children.OfType<Button>()).Single(button => button.IsDefault);

    private static async Task CheckChoices(Window owner, string destination)
    {
        foreach (var (three, click, expected) in new[]
        {
            (false, "是", MessageBoxResult.Yes), (false, "否", MessageBoxResult.No), (false, "X", MessageBoxResult.No),
            (true, "否", MessageBoxResult.No), (true, "是", MessageBoxResult.Yes), (true, "取消", MessageBoxResult.Cancel), (true, "X", MessageBoxResult.Cancel)
        })
        {
            var next = NextDialog<Window>(owner, "按钮检查", dialog =>
            {
                var buttons = Body(dialog).Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
                if (!buttons.Select(b => (string)b.Content).SequenceEqual(three ? ["是", "否", "取消"] : ["是", "否"]) ||
                    !buttons.Single(b => b.IsDefault && b.IsCancel).Content.Equals(three ? "取消" : "否")) throw new Exception("Confirmation order/default.");
                dialog.UpdateLayout();
                if (buttons[0].Style != dialog.FindResource("PrimaryButton") ||
                    buttons[0].TranslatePoint(new Point(),dialog).X >= buttons[1].TranslatePoint(new Point(),dialog).X)
                    throw new Exception("Affirmative action must be visibly highlighted on the left.");
                if (three && click == "取消") Capture(dialog, Path.Combine(destination, "confirmation.png"));
                if (!three && click == "是") Capture(dialog, Path.Combine(destination, "confirmation-two.png"));
                if (click == "X") dialog.Close(); else Press(buttons.Single(b => b.Content.Equals(click)));
            });
            var answer = Dialogs.ConfirmChoice(owner, three ? "覆盖演示文件？" :
                "关闭演示标签？",
                "按钮检查", MessageBoxImage.Question, three);
            await next;
            if (answer != expected) throw new Exception("Reversed confirmation changed the decision.");
        }
        Console.WriteLine("PASS highlighted Yes/No order, distinct skip/cancel/overwrite, safe Enter and Escape defaults, and title-bar close.");
    }

    private static void CheckKeyImportMenu(SshKeyWindow dialog, string? screenshot = null)
    {
        dialog.UpdateLayout();
        if (!dialog.Toolbar.Children.OfType<Button>().Where(b => b.IsVisible)
                .Select(b => b.Content as string).SequenceEqual(["导入", "编辑", "删除"]) ||
            !dialog.Import.IsEnabled || !Visuals<TextBlock>(dialog.Import).Any(t => t.IsVisible && t.Text == "▾"))
            throw new Exception("Key toolbar must offer one import dropdown, edit and delete.");
        var menu = dialog.Import.ContextMenu;
        if (menu is null || menu.IsOpen) throw new Exception("Expected a closed key import menu.");
        Press(dialog.Import);
        try
        {
            menu.UpdateLayout();
            if (!menu.IsOpen || menu.PlacementTarget != dialog.Import ||
                menu.Placement != System.Windows.Controls.Primitives.PlacementMode.Bottom ||
                !menu.Items.Cast<MenuItem>().Select(item => item.Header as string).SequenceEqual(["导入文件…", "从 FinalShell 导入…"]) ||
                !menu.Items.Cast<MenuItem>().All(item => item.IsVisible && item.IsEnabled))
                throw new Exception("Both key import options must be available under the import button.");
            if (screenshot != null) CaptureElement(menu, screenshot);
        }
        finally { menu.IsOpen = false; }
    }

    private static async Task CheckKeyPickerFolder(string root, string source, string phrase, string destination)
    {
        string data = Path.Combine(root, "picker-import", "Data");
        using var vault = PortableWorkspace.Create(data, null, null).Vault;
        var store = new WorkspaceStore(data, vault);
        var seed = new Workspace();
        FinalShellImporter.Import(source, seed);
        var initial = seed.Servers.Where(p => p.Name is "会话 01" or "待选择").ToList();
        store.Save(new Workspace { Servers = initial });
        var window = new MainWindow(store) { ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            Click(window, "FolderManager");
            var manager = window.OwnedWindows.OfType<Window>().Single(w => w.IsVisible);
            manager.UpdateLayout();
            var node = window.ServerTree.Items.OfType<ServerTreeNode>().Single(n => n.Name == "待选择");
            var row = (TreeViewItem)window.ServerTree.ItemContainerGenerator.ContainerFromItem(node);
            async Task Exercise(SshKeyWindow picker)
            {
                try
                {
                    if (picker.KeyGrid.Items.Count != 0 || !picker.Empty.IsVisible || picker.Empty.Text != "点击「导入」添加 SSH 私钥。" ||
                        picker.Edit.IsEnabled || picker.Remove.IsEnabled || picker.Accept.IsEnabled)
                        throw new Exception("Unexpected empty key picker state.");
                    picker.UpdateLayout();
                    var surface = (FrameworkElement)picker.Content;
                    var bottomRight = picker.Dismiss.TranslatePoint(new Point(picker.Dismiss.ActualWidth, picker.Dismiss.ActualHeight), surface);
                    if (bottomRight.X > surface.ActualWidth || bottomRight.Y > surface.ActualHeight)
                        throw new Exception("Key picker action buttons extend beyond the content area.");
                    Capture(picker, Path.Combine(destination, "key-picker-empty.png"));
                    Capture(picker, Path.Combine(destination, "key-picker-empty-125.png"));
                    CheckKeyImportMenu(picker, Path.Combine(destination, "key-import-menu.png"));
                    var fileDialog = NextDialog<Window>(picker, "导入私钥", dialog => dialog.Close());
                    picker.ImportFile.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, picker.ImportFile));
                    await fileDialog;
                    if (picker.KeyGrid.Items.Count != 0) throw new Exception("Cancelling file import added a key.");
                    if (picker.Accept.TranslatePoint(new Point(),picker).X >= picker.Dismiss.TranslatePoint(new Point(),picker).X)
                        throw new Exception("Private key selection button order.");
                    var unlock = NextDialog<Window>(picker, "解锁导入的私钥", ask =>
                    {
                        Body(ask).Children.OfType<PasswordBox>().Single().Password = phrase;
                        Press(DialogDefault(ask));
                    });
                    await picker.ReadFolderAsync(source);
                    await unlock;
                    if (picker.KeyGrid.Items.Count != 2 || !picker.Feedback.Text.Contains("自动关联 1 条") ||
                        !picker.Feedback.Text.Contains("待选择") || !picker.Feedback.Text.Contains("没有对应编号") || picker.Accept.IsEnabled)
                        throw new Exception("Picker failed to import or silently selected a key for an unmatched profile.");
                    await picker.ReadFolderAsync(Path.Combine(source, "conn"));
                    if (picker.KeyGrid.Items.Count != 2 || !picker.Feedback.Text.Contains("私钥新增 0 把"))
                        throw new Exception("Repeat key-only import created a duplicate.");
                }
                finally { picker.Close(); }
            }
            Task exercise = Task.CompletedTask;
            var shown = NextDialog<SshKeyWindow>(manager, "选择私钥", picker => exercise = Exercise(picker));
            Press(Visuals<Button>(row).Single(b => b.Name == "PickRowKey" && b.IsVisible));
            await shown;
            await exercise;
            var current = store.Load();
            if (!current.Servers.Select(p => p.Id).SequenceEqual(initial.Select(p => p.Id)) || current.Groups.Count != 0 ||
                current.Servers.Single(p => p.Name == "待选择").ManagedKeyId != null ||
                current.Servers.Single(p => p.Name == "会话 01").ManagedKeyId == null)
                throw new Exception("Key-only import altered profiles outside the exact key-ID match.");
            var pickData = Path.Combine(root, "picker-exact", "Data");
            using var fresh = PortableWorkspace.Create(pickData, null, null).Vault;
            var pickStore = new WorkspaceStore(pickData, fresh);
            pickStore.Save(new Workspace { Servers = initial });
            var host = new MainWindow(pickStore) { ShowActivated = false, ShowInTaskbar = false };
            host.Show();
            try
            {
                Click(host, "FolderManager");
                var owner = host.OwnedWindows.OfType<Window>().Single(w => w.IsVisible);
                owner.UpdateLayout();
                var exact = host.ServerTree.Items.OfType<ServerTreeNode>().Single(n => n.Name == "会话 01");
                var exactRow = (TreeViewItem)host.ServerTree.ItemContainerGenerator.ContainerFromItem(exact);
                async Task VerifyMatch(SshKeyWindow picker)
                {
                    try
                    {
                        var unlock = NextDialog<Window>(picker, "解锁导入的私钥", ask =>
                        {
                            Body(ask).Children.OfType<PasswordBox>().Single().Password = phrase;
                            Press(DialogDefault(ask));
                        });
                        await picker.ReadFolderAsync(source);
                        await unlock;
                        if (picker.SelectedKey?.Type != "Ed25519" || !picker.Accept.IsEnabled)
                            throw new Exception("Did not select the matching private key.");
                        picker.KeyGrid.SelectedIndex = -1;
                        await picker.ReadFolderAsync(Path.Combine(source,"conn"));
                        if (picker.SelectedKey?.Type != "Ed25519" || !picker.Feedback.Text.Contains("已匹配"))
                            throw new Exception("Reimport failed to preselect the associated key.");
                        Press(picker.Accept);
                    }
                    finally { if (picker.IsVisible) picker.Close(); }
                }
                var next = NextDialog<SshKeyWindow>(owner, "选择私钥", picker => exercise = VerifyMatch(picker));
                Press(Visuals<Button>(exactRow).Single(b => b.Name == "PickRowKey" && b.IsVisible));
                await next;
                await exercise;
                if (pickStore.Load().Servers.Single(s=>s.Name=="会话 01").ManagedKeyId == null ||
                    pickStore.Load().Servers.Single(s=>s.Name=="待选择").ManagedKeyId != null)
                    throw new Exception("Picker altered unrelated key associations.");
                Console.WriteLine("PASS two different source IDs: exact picker preselection on initial and repeated import, missing ID remains unselected.");
            }
            finally { host.Close(); }
            Console.WriteLine("PASS FinalShell folder import inside empty key picker, passphrase, exact existing association, unmatched ID, deduplication and no extra profiles or groups.");
        }
        finally { window.Close(); }
    }

    private static async Task CheckManagedKeyWorkspace(string root, string destination, string fixtureKey, int port, string fingerprint, string phrase)
    {
        var master = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
        string source = Directory.CreateDirectory(Path.Combine(root, "key-import-source")).FullName;
        string conn = Directory.CreateDirectory(Path.Combine(source, "conn")).FullName;
        string others = Directory.CreateDirectory(Path.Combine(conn, "其余")).FullName;
        byte[] packed = File.ReadAllBytes(Path.ChangeExtension(fixtureKey, ".locked"));
        using var rsa = RSA.Create(2048);
        string rsaText = rsa.ExportRSAPrivateKeyPem();
        string rsaPath = Path.Combine(source, "fixture.pem");
        File.WriteAllText(rsaPath, rsaText);
        File.WriteAllText(Path.Combine(source, "config.json"), JsonSerializer.Serialize(new { secret_key_list = new[] {
            new { id = "shared", name = "共享私钥", key_data = Convert.ToBase64String(packed), delete_time = 0 },
            new { id = "rsa", name = "备用 RSA", key_data = Convert.ToBase64String(Encoding.ASCII.GetBytes(rsaText)), delete_time = 0 },
            new { id = "ignored", name = "已删除", key_data = rsaText, delete_time = 9 }
        }}));
        for (int i = 0; i < 57; i++)
            File.WriteAllText(Path.Combine(i < 6 ? conn : others, i + "_connect_config.json"), JsonSerializer.Serialize(new
            {
                id = "managed-" + i, name = i < 5 ? $"会话 {i + 1:D2}" : i == 5 ? "待选择" : $"演示 {i:D2}",
                host = "127.0.0.1", port, user_name = "key-demo", conection_type = 100, authentication_type = i <= 6 ? 2 : 1,
                secret_key_id = i < 5 ? "shared" : "other-" + i, private_key_path = i == 6 ? "../../fixture.pem" : ""
            }));
        await CheckKeyPickerFolder(root, source, phrase, destination);
        string data = Path.Combine(root, "with-keys", "Data"), copied = Path.Combine(root, "copied-keys", "Data");
        using (var vault = PortableWorkspace.Create(data, master, null).Vault)
        {
            var store = new WorkspaceStore(data, vault);
            var original = new MainWindow(store) { ShowActivated = false, ShowInTaskbar = false };
            original.Show();
            try
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    var unlock = pass > 0 ? Task.CompletedTask : NextDialog<Window>(original, "解锁导入的私钥", dialog =>
                    {
                        var pw = Body(dialog).Children.OfType<PasswordBox>().Single();
                        pw.Password = phrase + "wrong"; Press(DialogDefault(dialog));
                        if (!dialog.IsVisible) throw new Exception("Invalid SSH key passphrase accepted.");
                        pw.Password = phrase; Press(DialogDefault(dialog));
                    });
                    var result = NextDialog<ImportResultWindow>(original, "FinalShell 导入结果", dialog =>
                    {
                        var pending = dialog.KeyChoices.Items.Cast<ImportResultWindow.KeyChoice>().Single();
                        if (pending.Names != "待选择" || !dialog.Report.Text.Contains(pass == 0 ? "自动关联 6 条连接" : "私钥新增 0 把"))
                            throw new Exception("Automatic private key report/group mismatch: " + dialog.Report.Text);
                        if (!pending.Reason.Contains("没有对应编号") || dialog.KeyReviews.Items.Count != 6 ||
                            dialog.KeyReviews.Items.Cast<KeyReview>().Any(r => r.CanSwitch))
                            throw new Exception("Wrong key association details.");
                        if (pass == 0) Capture(dialog, Path.Combine(destination, "automatic-key-import.png"));
                        Click(dialog, "Finish");
                    });
                    await original.ImportFolderAsync(pass == 0 ? source : conn);
                    await Task.WhenAll(unlock, result);
                }
                var workspace = store.Load();
                var known = new SshKeyLibrary(data, vault).Entries.Values;
                if (workspace.Servers.Count != 57 || known.Count() != 2 || !known.Any(k => k.Type == "RSA" && k.Bits == 2048) ||
                    !known.Any(k => k.Type == "Ed25519" && k.Bits == 256) || workspace.Servers.Any(s => s.KeyPath != null))
                    throw new Exception("Import did not produce a portable key library.");
                string sourceFile = Path.Combine(conn,"0_connect_config.json");
                string prior = File.ReadAllText(sourceFile);
                var first = workspace.Servers.Single(s => s.Name == "会话 01");
                var rsaId = known.Single(k=>k.Type=="RSA").Id;
                for (int pass=0;pass<3;pass++)
                {
                    File.WriteAllText(sourceFile, pass==2 ? prior : prior.Replace("\"shared\"", "\"rsa\""));
                    var decision = NextDialog<ImportResultWindow>(original, "FinalShell 导入结果", dialog =>
                    {
                        var changed = dialog.KeyReviews.Items.Cast<KeyReview>().Single(x => x.CanSwitch);
                        if (changed.Server.Id != first.Id || changed.UseSource ||
                            changed.Alternative?.Id != (pass==2 ? first.ManagedKeyId : rsaId)) throw new Exception("Wrong key switch proposal.");
                        if (pass == 0) Capture(dialog, Path.Combine(destination, "changed-key-review.png"));
                        if (pass > 0)
                        {
                            dialog.UpdateLayout();
                            var check = Visuals<CheckBox>(dialog.KeyReviews).Single(c => ReferenceEquals(c.DataContext, changed));
                            check.IsChecked = true;
                        }
                        Click(dialog,"Finish");
                    });
                    await original.ImportFolderAsync(source);
                    await decision;
                    if (store.Load().Servers.Single(x=>x.Id==first.Id).ManagedKeyId != (pass==1 ? rsaId : first.ManagedKeyId))
                        throw new Exception("Reimport did not honor key switch decision.");
                }
                Console.WriteLine("PASS changed FinalShell key selection: preserve local by default, explicit replacement and switch back without duplicate connections.");
                var sample = workspace.Servers.Single(s => s.Name == "会话 01");
                new HostPins(data, vault).Verify(new(sample.Host, sample.Port, "ssh-ed25519", fingerprint), _ => true);
                await CheckChoices(original, destination);
            }
            finally { original.Close(); }
        }
        CopyFolder(data, copied);
        File.Delete(rsaPath);
        File.Delete(Path.Combine(source, "config.json"));
        string keyStore = Path.Combine(copied, "ssh-keys.apx");
        byte[] sealedFile = File.ReadAllBytes(keyStore);
        if (Encoding.UTF8.GetString(sealedFile).Contains(phrase) || Encoding.UTF8.GetString(sealedFile).Contains("PRIVATE KEY") ||
            Encoding.UTF8.GetString(sealedFile).Contains(Convert.ToBase64String(packed))) throw new Exception("Plaintext key material in the portable folder.");
        using var copy = PortableVault.Open(copied, master);
        var tampered = (byte[])sealedFile.Clone();
        tampered[^1] ^= 1;
        File.WriteAllBytes(keyStore, tampered);
        try { _ = new SshKeyLibrary(copied, copy); throw new Exception("Accepted a modified key library."); }
        catch (IOException) { }
        File.WriteAllBytes(keyStore, sealedFile);
        var moved = new MainWindow(new WorkspaceStore(copied, copy)) { ShowActivated = false, ShowInTaskbar = false };
        moved.Show();
        try
        {
            var watch = Stopwatch.StartNew();
            Click(moved, "FolderManager");
            var manager = moved.OwnedWindows.Cast<Window>().Single(w => w.IsVisible);
            manager.UpdateLayout();
            double cold = watch.Elapsed.TotalMilliseconds;
            var items = moved.ServerTree.ItemsSource;
            var times = new List<double>();
            for (int i = 0; i < 7; i++)
            {
                manager.Close();
                watch.Restart();
                Click(moved, "FolderManager"); manager.UpdateLayout();
                times.Add(watch.Elapsed.TotalMilliseconds);
                if (!manager.IsVisible || !ReferenceEquals(items, moved.ServerTree.ItemsSource)) throw new Exception("Opening rebuilt the directory.");
            }
            var tree = moved.ServerTree;
            TreeViewItem Row(ServerTreeNode node) => (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(node);
            var folder = tree.Items.OfType<ServerTreeNode>().Single(n => n.IsGroup);
            watch.Restart(); Row(folder).IsExpanded = true; manager.UpdateLayout();
            double expand = watch.Elapsed.TotalMilliseconds;
            Row(folder).IsExpanded = false; manager.UpdateLayout();
            var nodes = tree.Items.OfType<ServerTreeNode>().Where(n => n.Name.StartsWith("会话")).ToArray();
            watch.Restart(); moved.SelectRow(Row(nodes[0]), ModifierKeys.None); manager.UpdateLayout();
            Console.WriteLine($"PASS 57-profile private desktop, first open {cold:F1} ms, 7 reopens median {times.Order().ElementAt(3):F1} ms, expanding 51 rows {expand:F1} ms, selecting row {watch.Elapsed.TotalMilliseconds:F1} ms.");
            var row = Row(nodes[0]);
            var gear = (Button)row.Template.FindName("RowGear", row);
            if (!gear.IsVisible || gear.TranslatePoint(new Point(gear.ActualWidth, 0), manager).X > manager.ActualWidth) throw new Exception("Gear absent or clipped.");
            var editor = NextDialog<Window>(manager, "编辑连接", dialog =>
            {
                if (dialog is not ServerEditor form || form.ProfileName.Text != nodes[0].Name) throw new Exception("Gear edited the wrong connection.");
                dialog.Close();
            });
            Press(gear); await editor;
            if (moved.SessionTabs.Items.Count != 0) throw new Exception("Gear also opened an SSH tab.");
            var keyDialog = NextDialog<SshKeyWindow>(manager, "密钥管理器", dialog =>
            {
                if (!dialog.KeyGrid.Columns.Select(c => c.Header as string).SequenceEqual(["名称", "类型", "长度"])) throw new Exception("Missing key columns.");
                CheckKeyImportMenu(dialog);
                dialog.KeyGrid.SelectedItem = dialog.KeyGrid.Items.Cast<SshKeyInfo>().Single(k => k.Type == "RSA");
                var rename = NextDialog<Window>(dialog, "编辑私钥", edit =>
                {
                    Body(edit).Children.OfType<TextBox>().First().Text = "已改名 RSA";
                    Press(DialogDefault(edit));
                });
                Click(dialog, "Edit"); rename.GetAwaiter().GetResult();
                if (dialog.SelectedKey?.Name != "已改名 RSA") throw new Exception("Key rename failed.");
                Capture(dialog, Path.Combine(destination, "key-manager.png"));
                var confirm = NextDialog<Window>(dialog, "删除私钥", ask =>
                {
                    Capture(ask, Path.Combine(destination, "key-delete.png"));
                    var yes = Body(ask).Children.OfType<StackPanel>().Single().Children.OfType<Button>().First();
                    if (!yes.Content.Equals("是") || yes.IsDefault) throw new Exception("Private key delete order or default.");
                    Press(yes);
                });
                Click(dialog, "Remove"); confirm.GetAwaiter().GetResult();
                if (dialog.KeyGrid.Items.Count != 1) throw new Exception("Key removal failed.");
                dialog.Close();
            });
            Click(moved, "KeyManager"); await keyDialog;
            var missing = tree.Items.OfType<ServerTreeNode>().Single(n => n.Name == "待选择");
            if (!missing.NeedsKey) throw new Exception("Unmatched key reference not shown.");
            var choose = NextDialog<SshKeyWindow>(manager, "选择私钥", dialog =>
            {
                dialog.KeyGrid.SelectedIndex = 0;
                Capture(dialog, Path.Combine(destination, "select-private-key.png"));
                Click(dialog, "Accept");
            });
            var missingRow = Row(missing);
            var notes = moved.ColumnHeaderBar.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Tag is "4");
            notes.IsChecked = false;
            notes.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, notes));
            manager.UpdateLayout();
            Press(Visuals<Button>(missingRow).Single(b => b.Name == "CompactPickRowKey" && b.IsVisible));
            await choose;
            notes.IsChecked = true;
            notes.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, notes));
            Console.WriteLine("PASS the compact key shortcut is usable with Notes hidden.");
            if (moved.SessionTabs.Items.Count != 0 || !new WorkspaceStore(copied, copy).Load().Servers.Single(s => s.Name == "待选择").ManagedKeyId.HasValue)
                throw new Exception("Selecting a row key did not bind it independently of login.");
            manager.UpdateLayout();
            nodes = tree.Items.OfType<ServerTreeNode>().Where(n => n.Name.StartsWith("会话")).ToArray();
            moved.SelectRow(Row(nodes[0]), ModifierKeys.None); moved.SelectRow(Row(nodes[^1]), ModifierKeys.Shift);
            moved.SelectRow(Row(nodes[2]), ModifierKeys.Control); moved.SelectRow(Row(nodes[2]), ModifierKeys.Control);
            Row(nodes[3]).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                { RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent });
            if (!moved.MenuConnect.IsEnabled || !moved.MenuConnect.Header.Equals("打开选中的 5 条连接")) throw new Exception("Multi-open menu disabled.");
            if (!moved.MenuVless.IsEnabled || !moved.MenuVless.Header.Equals("为 5 条 SSH 连接设置 VLESS…"))
                throw new Exception("Missing VLESS multi-select action.");
            var batch = NextDialog<Window>(manager, "设置 VLESS 节点", dialog =>
            {
                var targets = Visuals<TextBox>(dialog).Single(t => t.Name == "VlessTargets");
                if (nodes.Any(n => !targets.Text.Contains(n.Name)) || !DialogDefault(dialog).Content.Equals("应用到 5 条连接"))
                    throw new Exception("Unexpected VLESS selection.");
                var createNode = NextDialog<Window>(dialog, "新增 VLESS 节点", prompt =>
                {
                    Visuals<TextBox>(prompt).Single(t => t.Name == "VlessName").Text = "Demo";
                    Visuals<PasswordBox>(prompt).Single(t => t.Name == "VlessLink").Password = $"vless://{Guid.NewGuid()}@node.invalid:443?security=tls";
                    Press(DialogDefault(prompt));
                    if (prompt.IsVisible) throw new Exception("VLESS save failed.");
                });
                Press(Visuals<Button>(dialog).Single(b => b.Name == "AddVless"));
                createNode.GetAwaiter().GetResult();
                dialog.UpdateLayout();
                if (Visuals<ListBox>(dialog).Single().SelectedItem is not SavedVlessNode { Name: "Demo" })
                    throw new Exception("New VLESS node not selected.");
                Capture(dialog, Path.Combine(destination, "vless-batch.png"));
                dialog.Close();
            });
            moved.MenuVless.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, moved.MenuVless));
            await batch;
            if (new WorkspaceStore(copied, copy).Load().VlessNodes.Count != 0) throw new Exception("VLESS cancel persisted changes.");
            Console.WriteLine("PASS VLESS five-way context menu, masked input and cancelled transaction.");
            Capture(manager, Path.Combine(destination, "multi-open.png"));
            moved.MenuConnect.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, moved.MenuConnect));
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromSeconds(20) && (moved.SessionTabs.Items.Count != 5 ||
                moved.SessionTabs.Items.Cast<MainWindow.SessionTab>().Any(t => t.Pane.ActiveShell == null || t.Pane.FileGrid.Items.Count != 2))) await Task.Delay(50);
            var tabs = moved.SessionTabs.Items.Cast<MainWindow.SessionTab>().ToArray();
            if (tabs.Length != 5 || !tabs.Select(t => t.Name).SequenceEqual(nodes.Select(n => n.Name)) ||
                tabs.Any(t => t.Pane.ActiveShell == null || t.Pane.FileGrid.Items.Count != 2)) throw new Exception("Wrong batch tab targets, order, key login or SFTP.");
            Console.WriteLine("PASS grouped automatic embedded RSA and protected OpenSSH import, in-folder referenced file, duplicate-only reimport, missing-ID picker, key management, row gear, tamper detection, copied-folder five selected SSH/SFTP sessions in display order.");
        }
        finally { moved.Close(); }
    }
}
