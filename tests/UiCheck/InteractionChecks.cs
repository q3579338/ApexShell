using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static void CheckWindowsClipboard()
    {
        var app = new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ApexShell;component/Theme.xaml") });
        const string original = "  printf '测试'\r\n\techo two\n";
        var panel = new CommandPanel();
        panel.Entries.ItemsSource = new[] { new SavedCommand("测试", original) };
        panel.Entries.SelectedIndex = 0;
        Clipboard.SetText("before");
        panel.CopyEntry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, panel.CopyEntry));
        if (Clipboard.GetText() != original) throw new Exception("Windows clipboard did not return the original command text.");
        Console.WriteLine("PASS real Windows clipboard round trip on a private window station, including Unicode, tabs, spaces and line endings.");
    }

    private static void CheckRangeRemoval(MainWindow window, TreeView tree, WorkspaceStore store)
    {
        tree.UpdateLayout();
        var nodes = tree.Items.Cast<ServerTreeNode>().Where(n => n.Server is not null && !n.IsDeleted).Take(3).ToArray();
        TreeViewItem Row(ServerTreeNode n) => (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(n);
        window.SelectRow(Row(nodes[2]), ModifierKeys.None);
        window.SelectRow(Row(nodes[0]), ModifierKeys.Shift);
        if (nodes.Any(n => !n.IsMarked)) throw new Exception("Reverse Shift range failed.");
        window.SelectRow(Row(nodes[1]), ModifierKeys.Control);
        if (nodes[1].IsMarked || !nodes[0].IsMarked || !nodes[2].IsMarked) throw new Exception("Ctrl toggle failed.");
        window.SelectRow(Row(nodes[0]), ModifierKeys.None, keepMarks: true);
        if (!window.MenuRemove.Header.ToString()!.Contains("2")) throw new Exception("Context selection lost.");
        window.RemoveMarked((message, title) =>
        {
            if (!title.Contains("2") || !message.Contains("2 条连接")) throw new Exception("Wrong delete scope.");
            return false;
        });
        if (store.Load().DeletedServers.Count != 0) throw new Exception("Cancel deleted a connection.");
        int confirmations = 0;
        window.RemoveMarked((message, title) => { confirmations++; return title.Contains("2") && message.Contains("2 条连接"); });
        var result = store.Load();
        var ids = new[] { nodes[0].Server!.Id, nodes[2].Server!.Id }.ToHashSet();
        if (confirmations != 1 || !result.DeletedServers.Select(s => s.Id).ToHashSet().SetEquals(ids) || result.Servers.Count != 24)
            throw new Exception("Bulk removal changed the wrong connections.");
        var boundary = DateTimeOffset.UtcNow;
        result.DeletedAt[nodes[0].Server!.Id] = boundary.AddDays(-30);
        result.DeletedAt[nodes[2].Server!.Id] = boundary.AddDays(-30).AddMinutes(1);
        result.ExpireDeleted(boundary);
        if (result.DeletedServers.Single().Id != nodes[2].Server!.Id || result.DeletedAt.Count != 1)
            throw new Exception("Expiry boundary failed.");
        var backup = Path.Combine(store.DirectoryPath,"connections.json.bak");
        if (!File.Exists(backup) || System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(backup)).RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
            throw new Exception("Previous workspace not backed up.");
        Console.WriteLine("PASS 30-day expiry boundary and readable prior connection snapshot.");
        window.ShowDeleted.IsChecked = true;
        window.ShowDeleted.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent, window.ShowDeleted));
        tree.UpdateLayout();
        var removed = tree.Items.Cast<ServerTreeNode>().Where(n => n.IsDeleted && n.Server is not null).ToArray();
        window.SelectRow(Row(removed[0]), ModifierKeys.None);
        window.SelectRow(Row(removed[1]), ModifierKeys.Shift);
        window.MenuRestore.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, window.MenuRestore));
        if (store.Load().DeletedServers.Count != 0 || store.Load().Servers.Count != 26) throw new Exception("Bulk restore failed.");
        var parent = new ServerGroup(Guid.NewGuid(), "父");
        var child = new ServerGroup(Guid.NewGuid(), "子", parent.Id);
        var keep = new ServerGroup(Guid.NewGuid(), "保留", child.Id);
        var host = new ServerProfile(Guid.NewGuid(), "样例", "192.0.2.1", 22, "demo", child.Id);
        var nested = new Workspace { Groups = [child, keep, parent], Servers = [host] };
        var groupIds = new[] { parent.Id, child.Id }.ToHashSet();
        nested.MoveToDeleted(new HashSet<Guid>(), groupIds);
        if (nested.Groups.Single().ParentId != null || nested.Servers.Single().GroupId != null ||
            nested.RestoreDeleted(new HashSet<Guid>(), groupIds) != 2 || nested.Groups.Single(g => g.Id == child.Id).ParentId != parent.Id)
            throw new Exception("Nested multi-group deletion or restore failed.");
        tree.UpdateLayout();
        var beforeCopy = store.Load();
        var originals = tree.Items.Cast<ServerTreeNode>().Where(n => n.Server != null && !n.IsDeleted).Take(2).ToArray();
        window.SelectRow(Row(originals[0]), ModifierKeys.None);
        window.SelectRow(Row(originals[1]), ModifierKeys.Control);
        window.HandleConnectionClipboard("C");
        window.HandleConnectionClipboard("Root");
        tree.UpdateLayout();
        var copies = tree.Items.Cast<ServerTreeNode>().Where(n => n.Server != null && !result.Servers.Concat(result.DeletedServers).Any(x=>x.Id == n.Server.Id) && !ids.Contains(n.Server.Id)).ToArray();
        if (copies.Length != 2 || store.Load().Servers.Count != 28) throw new Exception("Copy multiple connections failed.");
        window.SelectRow(Row(copies[0]), ModifierKeys.None);
        window.SelectRow(Row(copies[1]), ModifierKeys.Control);
        window.HandleConnectionClipboard("X");
        var group = tree.Items.Cast<ServerTreeNode>().First(n=>n.Group!=null && !n.IsDeleted);
        window.SelectRow(Row(group),ModifierKeys.None);
        window.HandleConnectionClipboard("V");
        if (store.Load().Servers.Count(x=>copies.Any(c=>c.Server!.Id==x.Id) && x.GroupId==group.Group!.Id)!=2)
            throw new Exception("Cut to group failed.");
        typeof(MainWindow).GetMethod("Commit",System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(window,[beforeCopy,"测试完成"]);
        Console.WriteLine("PASS multiple connection copies, separate IDs and move to selected folder.");
        Console.WriteLine("PASS Shift range, Ctrl toggle, preserved right-click selection, cancelled and confirmed bulk delete, batch restore and nested groups.");
    }

    private static void CheckCommandMenu(Window owner, string data, string destination)
    {
        var localPath = Path.Combine(data, "command-menu");
        var library = new LocalTools(localPath);
        const string body = "printf '演示'\n  pwd";
        var legacy = new LegacyCommandSet([new("a", "常用", [new("x", "样例", "uptime", true), new("y", "样例", body, false)]),
            new("b", "工具", [new("y", "另一个", "date", true)])], "a", 250, 220, 0, true);
        library.Merge(legacy);
        string? copied = null;
        var panel = new CommandPanel(text => copied = text);
        var dialog = new Window { Owner = owner, Content = panel, Width = 720, Height = 295, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            dialog.Show();
            panel.Bind(library, _ => throw new Exception("Context menu inserted a command."),
                (_, _, _) => throw new Exception("Context menu sent a command."));
            panel.SetConnected(true);
            panel.Groups.SelectedIndex = 0;
            panel.Entries.SelectedIndex = 0;
            dialog.UpdateLayout();
            var right = (ListBoxItem)panel.Entries.ItemContainerGenerator.ContainerFromIndex(1);
            right.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                { RoutedEvent = Mouse.PreviewMouseDownEvent, Source = right });
            if (panel.Entries.SelectedIndex != 1) throw new Exception("Right-click did not select its own entry.");
            var menu = panel.CommandMenu;
            menu.PlacementTarget = right;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            menu.UpdateLayout();
            var order = menu.Items.Cast<object>().Select(x => x is MenuItem m ? m.Header.ToString() : "|");
            if (!order.SequenceEqual(new[] { "添加命令...", "复制命令", "编辑", "删除", "|", "新建文件夹...", "|", "移动到" }))
                throw new Exception("The command menu order changed.");
            CaptureElement(menu, Path.Combine(destination, "command-context-menu.png"));
            panel.CopyEntry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, panel.CopyEntry));
            if (copied != body || library.Snippets.Count != 3) throw new Exception("Copy changed multiline text or created a duplicate.");
            var target = (MenuItem)panel.MoveEntry.Items[1];
            if (((MenuItem)panel.MoveEntry.Items[0]).IsEnabled || !target.IsEnabled) throw new Exception("Incorrect move targets.");
            panel.MoveEntry.IsSubmenuOpen = true;
            panel.MoveEntry.UpdateLayout();
            if (panel.MoveEntry.Template.FindName("PART_Popup", panel.MoveEntry) is not Popup { IsOpen: true })
                throw new Exception("Move submenu did not open.");
            target.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, target));
            menu.IsOpen = false;
            var reloaded = new LocalTools(localPath);
            var moved = reloaded.Snippets.Single(s => s.Text == body);
            if (moved.GroupId != "b" || moved.AppendReturn || reloaded.Merge(legacy).Added != 0 ||
                reloaded.Snippets.Count != 3 || reloaded.Snippets.Where(s => s.GroupId == "b").Select(s => s.Id).Distinct().Count() != 2)
                throw new Exception("Moving a shortcut did not survive reload and reimport.");
            panel.Entries.SelectedIndex = -1;
            menu.IsOpen = true;
            if (panel.CopyEntry.IsEnabled || panel.Edit.IsEnabled || panel.Delete.IsEnabled || panel.MoveEntry.IsEnabled)
                throw new Exception("Blank space acted on the previous command.");
            menu.IsOpen = false;
            void UseDialog(int menuIndex, string title, Action<Window> fill)
            {
                var complete = dialog.Dispatcher.InvokeAsync(() =>
                {
                    var popup = dialog.OwnedWindows.Cast<Window>().Single(w => w.Title == title);
                    try { fill(popup); } finally { if (popup.IsVisible) popup.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                var item = (MenuItem)menu.Items[menuIndex];
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
                complete.Task.GetAwaiter().GetResult();
            }
            UseDialog(5, "新建文件夹", popup =>
            {
                var fields = (StackPanel)((ScrollViewer)popup.Content).Content;
                fields.Children.OfType<TextBox>().Single().Text = "测试文件夹";
                var ok = fields.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.IsDefault);
                ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, ok));
            });
            void FillCommand(Window popup, string text)
            {
                var fields = (StackPanel)popup.Content;
                var inputs = fields.Children.OfType<TextBox>().ToArray();
                inputs[0].Text = "同名测试";
                inputs[1].Text = text;
                var save = fields.Children.OfType<DockPanel>().Single().Children.OfType<Button>().Single();
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, save));
            }
            UseDialog(0, "新建快捷命令", popup => FillCommand(popup, "one"));
            if (panel.Entries.SelectedItem is not SavedCommand added || library.Groups.Single(g => g.Id == added.GroupId).Name != "测试文件夹")
                throw new Exception("Add command missed the active folder.");
            UseDialog(2, "编辑快捷命令", popup => FillCommand(popup, "two"));
            if (panel.Entries.SelectedItem is not SavedCommand edited || edited.Id != added.Id || edited.Text != "two")
                throw new Exception("Edit did not preserve command identity.");
            void ClickDelete(bool yes)
            {
                var answer = NextDialog<Window>(dialog, "删除快捷命令", confirm =>
                    Press(Body(confirm).Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.Content.Equals(yes ? "是" : "否"))));
                panel.Delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, panel.Delete));
                answer.GetAwaiter().GetResult();
            }
            ClickDelete(false);
            if (!library.Snippets.Contains(edited)) throw new Exception("Cancelled delete removed a command.");
            ClickDelete(true);
            if (new LocalTools(localPath).Snippets.Any(x => x.Id == edited.Id) || library.Snippets.Count != 3)
                throw new Exception("Confirmed delete missed its target.");
            Console.WriteLine("PASS right-click target, six menu actions, clipboard payload, empty space, add folder, add/edit, cancel/confirm delete, move submenu, restart and reimport.");
        }
        finally { panel.Unbind(); dialog.Close(); }
    }

}
