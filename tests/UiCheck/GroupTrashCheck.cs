using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static void CheckGroupTrash(MainWindow window, TreeView tree, WorkspaceStore store)
    {
        var original = store.Load();
        var parent = new ServerGroup(Guid.NewGuid(), "回收站示例");
        var child = new ServerGroup(Guid.NewGuid(), "子分组", parent.Id);
        var leaf = new ServerGroup(Guid.NewGuid(), "内层", child.Id);
        var ssh = new ServerProfile(Guid.NewGuid(), "直接连接", "192.0.2.1", 22, "demo", parent.Id);
        var rdp = new ServerProfile(Guid.NewGuid(), "内层桌面", "192.0.2.2", 3389, "demo", leaf.Id, Protocol: ProtocolKind.Rdp);
        ServerGroup[] folders = [leaf, child, parent];
        ServerProfile[] hosts = [ssh, rdp];
        var fixture = original.Copy();
        fixture.Groups.AddRange(folders);
        fixture.Servers.AddRange(hosts);

        static bool Same<T>(IReadOnlyCollection<T> actual, IReadOnlyCollection<T> expected) =>
            actual.Count == expected.Count && actual.ToHashSet().SetEquals(expected);

        void CheckDeleted(Workspace snapshot)
        {
            if (!Same(snapshot.Groups, original.Groups) || !Same(snapshot.Servers, original.Servers) ||
                !Same(snapshot.DeletedGroups, folders) || !Same(snapshot.DeletedServers, hosts) ||
                snapshot.DeletedAt.Count != 5 || snapshot.DeletedAt.Values.Distinct().Count() != 1 ||
                !snapshot.DeletedAt.Keys.ToHashSet().SetEquals([parent.Id, child.Id, leaf.Id, ssh.Id, rdp.Id]))
                throw new Exception("Group deletion changed unrelated items, flattened descendants or split the batch.");
        }

        void CheckIntact(Workspace snapshot)
        {
            if (!Same(snapshot.Groups, fixture.Groups) || !Same(snapshot.Servers, fixture.Servers) ||
                snapshot.DeletedGroups.Count != 0 || snapshot.DeletedServers.Count != 0 || snapshot.DeletedAt.Count != 0)
                throw new Exception("The original folder hierarchy or connections did not survive cancellation or restore.");
        }

        var none = new HashSet<Guid>();
        var parentOnly = new HashSet<Guid> { parent.Id };
        var overlapping = new HashSet<Guid> { parent.Id, child.Id };
        var desktop = new HashSet<Guid> { rdp.Id };
        var nested = fixture.Copy();
        nested.MoveToDeleted(desktop, overlapping);
        CheckDeleted(nested);
        var expiry = nested.Copy();
        var cutoff = expiry.DeletedAt[parent.Id].AddDays(30);
        expiry.ExpireDeleted(cutoff.AddTicks(-1));
        CheckDeleted(expiry);
        expiry.ExpireDeleted(cutoff);
        if (expiry.DeletedGroups.Count != 0 || expiry.DeletedServers.Count != 0 || expiry.DeletedAt.Count != 0 ||
            !Same(expiry.Groups, original.Groups) || !Same(expiry.Servers, original.Servers))
            throw new Exception("The deleted folder and its contents did not expire together at 30 days.");

        var conflict = nested.Copy();
        var duplicate = parent with { Id = Guid.NewGuid() };
        conflict.Groups.Add(duplicate);
        if (conflict.RestoreDeleted(desktop, overlapping) != 0 || !conflict.Groups.Remove(duplicate))
            throw new Exception("A conflicting folder allowed descendants to escape into the active tree.");
        CheckDeleted(conflict);
        if (nested.RestoreDeleted(desktop, overlapping) != 5)
            throw new Exception("Overlapping folder and host selections were not restored exactly once.");
        CheckIntact(nested);

        var separate = fixture.Copy();
        separate.MoveToDeleted(desktop, none);
        var earlier = DateTimeOffset.UtcNow.AddDays(-1);
        separate.DeletedAt[rdp.Id] = earlier;
        separate.MoveToDeleted(none, parentOnly);
        if (separate.RestoreDeleted(none, parentOnly) != 4 || separate.DeletedServers.Single() != rdp ||
            separate.DeletedAt.Count != 1 || separate.DeletedAt[rdp.Id] != earlier || separate.Servers.Any(s => s.Id == rdp.Id))
            throw new Exception("Restoring a folder consumed or changed a separately deleted connection.");
        if (separate.RestoreDeleted(desktop, none) != 1)
            throw new Exception("A separately deleted connection could not be restored on its own.");
        CheckIntact(separate);

        var commit = typeof(MainWindow).GetMethod("Commit", BindingFlags.NonPublic | BindingFlags.Instance)!;
        void LoadFixture(Workspace snapshot)
        {
            if (commit.Invoke(window, [snapshot, "测试分组"]) is not true)
                throw new Exception("Could not load the group deletion fixture.");
        }

        TreeViewItem CheckTree(bool deleted, ProtocolKind? protocol)
        {
            window.ProtocolFilter.SelectedIndex = protocol switch { ProtocolKind.Ssh => 1, ProtocolKind.Rdp => 2, _ => 0 };
            TreeViewItem Row(ItemsControl container, Guid id)
            {
                if (container is TreeViewItem folder) folder.IsExpanded = true;
                tree.UpdateLayout();
                var node = container.Items.Cast<ServerTreeNode>().Single(n => (n.Group?.Id ?? n.Server?.Id) == id);
                if (node.IsDeleted != deleted || container.ItemContainerGenerator.ContainerFromItem(node) is not TreeViewItem row)
                    throw new Exception($"Missing or misclassified connection manager row: {node.Name}.");
                return row;
            }

            var root = Row(tree, parent.Id);
            if (tree.Items.Cast<ServerTreeNode>().Count(n => n.IsDeleted) != (deleted ? 1 : 0) ||
                root.Items.Count != (protocol is null ? 2 : 1))
                throw new Exception("The manager flattened a deleted subtree or ignored the protocol filter.");
            if (protocol != ProtocolKind.Rdp) Row(root, ssh.Id);
            if (protocol != ProtocolKind.Ssh)
            {
                var inner = Row(root, child.Id);
                var bottom = Row(inner, leaf.Id);
                Row(bottom, rdp.Id);
            }
            return root;
        }

        try
        {
            LoadFixture(fixture.Copy());
            window.SelectRow(CheckTree(false, ProtocolKind.Ssh), ModifierKeys.None);
            int prompts = 0;
            bool Confirm(string message, string title)
            {
                if (window.MenuRemove.Header?.ToString() != "删除…" || !title.StartsWith("删除") ||
                    !message.Contains("将删除") || message.Contains("移除"))
                    throw new Exception("Connection manager delete wording is inconsistent.");
                if (!message.Contains("3 个分组") || !message.Contains("2 条连接") || !message.Contains("30 天"))
                    throw new Exception($"Incorrect folder removal scope: {title} / {message}");
                return ++prompts == 2;
            }
            window.RemoveMarked(Confirm);
            CheckIntact(store.Load());
            window.RemoveMarked(Confirm);
            if (prompts != 2) throw new Exception("Folder removal did not request exactly one confirmation per attempt.");
            CheckDeleted(store.Load());
            CheckTree(true, ProtocolKind.Ssh);
            CheckTree(true, ProtocolKind.Rdp);
            window.SelectRow(CheckTree(true, null), ModifierKeys.None);
            if (!window.MenuRestore.IsEnabled || window.MenuRestore.Visibility != Visibility.Visible ||
                window.MenuRemove.IsEnabled || window.MenuConnect.IsEnabled)
                throw new Exception("Deleted folder menu actions are incorrect.");
            window.MenuRestore.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, window.MenuRestore));
            CheckIntact(store.Load());
            if (!window.ManagerStatus.Text.Contains("已恢复 5 项") || window.ManagerStatus.Text.Contains("跳过"))
                throw new Exception($"Incorrect group restore count: {window.ManagerStatus.Text}");
            CheckTree(false, null);
        }
        finally
        {
            window.ProtocolFilter.SelectedIndex = 0;
            LoadFixture(original);
        }
        Console.WriteLine("PASS folder trash, overlapping selections, separate deletions, collisions, 30-day expiry, SSH/RDP tree, cancel, confirm and restore.");
    }
}
