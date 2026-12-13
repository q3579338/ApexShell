using System.Windows.Input;
using System.Windows;
using System.Windows.Controls;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private void ManageVlessClicked(object sender, RoutedEventArgs e) => OpenVlessNodes(false);
    private void SetVlessClicked(object sender, RoutedEventArgs e) => OpenVlessNodes(true);

    private Dialogs.VlessPickerUpdate? ManageVlessFromEditor(Window owner, SavedVlessNode? selected)
    {
        if (ImportBusy()) return null;
        var original = workspace;
        var draft = original.Copy();
        SavedVlessNode? retained = selected;
        if (!Dialogs.VlessLibrary(owner, draft, null, store.Vault, selected, value => retained = value)) return null;
        if (!ReferenceEquals(original, workspace))
        {
            MessageBox.Show(owner, Ui.T("连接已在其他窗口更改，请重新选择。"), Ui.T("VLESS 节点管理"));
            return null;
        }
        if (!original.VlessNodes.SequenceEqual(draft.VlessNodes) && !Commit(draft, Ui.T("已保存 VLESS 节点。"))) return null;
        return new(workspace.VlessNodes, retained);
    }

    private void OpenVlessNodes(bool assign)
    {
        if (ImportBusy()) return;
        var ids = markedNodes.Where(n => !n.IsDeleted && SavedVlessNode.Supports(n.Server))
            .Select(n => n.Server!.Id).ToHashSet();
        if (assign && ids.Count == 0) return;
        var original = workspace;
        var next = original.Copy();
        if (!Dialogs.VlessLibrary(DialogOwner, next, assign ? ids : null, store.Vault)) return;
        if (!ReferenceEquals(original, workspace))
        {
            MessageBox.Show(DialogOwner, Ui.T("连接已在其他窗口更改，请重新选择。"), Ui.T("VLESS 节点管理"));
            return;
        }
        Commit(next, assign ? Ui.F($"已为 {ids.Count} 条连接设置 VLESS，下次连接时生效。") : Ui.T("已保存 VLESS 节点。"));
    }
}

internal static partial class Dialogs
{
    private static string RdpProxySignInHint => Ui.T("通过 VLESS 代理连接 Windows 远程桌面（RDP）时，每次都需手动输入密码。");

    internal sealed record VlessPickerUpdate(IReadOnlyList<SavedVlessNode> Nodes, SavedVlessNode? Selected);

    internal static bool VlessLibrary(Window owner, Workspace draft, IReadOnlySet<Guid>? ids, PortableVault? vault,
        SavedVlessNode? initial = null, Action<SavedVlessNode?>? onSaved = null)
    {
        var panel = new StackPanel { Margin = new Thickness(18) };
        var dialog = Create(owner, ids == null ? Ui.T("VLESS 节点管理") : Ui.T("设置 VLESS 节点"), panel, ids == null ? Math.Min(730, SystemParameters.WorkArea.Width - 24) : 498);
        SavedVlessNode? current = initial;
        var retained = initial;
        if (ids != null)
        {
            var targets = draft.Servers.Where(s => SavedVlessNode.Supports(s) && ids.Contains(s.Id)).ToArray();
            if (targets.Length == 0 || targets.Length != ids.Count) return false;
            AddField(panel, Ui.F($"已选 {targets.Length} 条连接"), new TextBox
            {
                Name = "VlessTargets", IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 84,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Text = string.Join(" · ", targets.Select(t => t.Name))
            });
            panel.Children.Add(Hint(Ui.T("将替换所选连接的代理设置，下次连接时生效。"), "SecondaryBrush"));
            if (targets.Any(t => t.Protocol == ProtocolKind.Rdp))
                panel.Children.Add(Hint(RdpProxySignInHint, "SecondaryBrush"));
            current = draft.VlessNodes.FirstOrDefault(n => targets.All(n.IsUsedBy));
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(row);
        Button Tool(string name, string caption)
        {
            var b = new Button { Name = name, Content = caption, MinWidth = 76, Margin = new Thickness(0, 0, 8, 0) };
            row.Children.Add(b);
            return b;
        }
        var add = Tool("AddVless", Ui.T("新增节点…"));
        var edit = Tool("EditVless", Ui.T("编辑…"));
        var remove = Tool("RemoveVless", Ui.T("删除"));
        if (ids != null) edit.Visibility = remove.Visibility = Visibility.Collapsed;
        var list = new ListBox { Name = "VlessList", Height = 172, Margin = new Thickness(0, 0, 0, 8) };
        var status = Hint("", "SecondaryBrush");
        var details = ids == null ? new VlessSummary(dialog, draft, vault) : null;
        if (details == null) panel.Children.Add(list);
        else
        {
            list.Height = 300;
            list.Margin = new Thickness(0);
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(38, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(62, GridUnitType.Star) });
            grid.Children.Add(list);
            Grid.SetColumn(details, 1);
            grid.Children.Add(details);
            panel.Children.Add(grid);
            list.MouseDoubleClick += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject target &&
                    ItemsControl.ContainerFromElement(list, target) is ListBoxItem { Content: SavedVlessNode node })
                    Change(node);
            };
        }
        panel.Children.Add(status);
        SavedVlessNode? Selected() => list.SelectedItem as SavedVlessNode;
        void RefreshStatus()
        {
            var node = Selected();
            details?.SelectNode(node);
            edit.IsEnabled = node != null;
            remove.IsEnabled = node != null && draft.VlessUsage(node) == 0;
            status.Text = node == null
                ? draft.VlessNodes.Count == 0 ? Ui.T("暂无节点。点“新增节点”粘贴分享链接。") : Ui.T("请选择一个节点。")
                : Ui.F($"{node.Route.Host}:{node.Route.Port} · {draft.VlessUsage(node)} 条连接使用（含回收站）");
        }
        bool reloading = false;
        void Reload(SavedVlessNode? selection)
        {
            reloading = true;
            list.ItemsSource = draft.VlessNodes.ToArray();
            list.SelectedItem = selection;
            if (selection != null) list.ScrollIntoView(selection);
            reloading = false;
            RefreshStatus();
        }
        list.SelectionChanged += (_, _) => { if (!reloading) RefreshStatus(); };
        Reload(current ?? (ids == null ? draft.VlessNodes.FirstOrDefault() : null));
        void Change(SavedVlessNode? previous)
        {
            if (EditVlessNode(dialog, draft, previous, vault) is not { } saved) return;
            if (previous != null && previous == retained) retained = saved;
            Reload(saved);
        }
        add.Click += (_, _) => Change(null);
        edit.Click += (_, _) => Change(Selected());
        remove.Click += (_, _) =>
        {
            if (Selected() is not { } node || draft.VlessUsage(node) != 0) return;
            if (ConfirmChoice(dialog, Ui.F($"删除节点“{node.Name}”？"), Ui.T("VLESS 节点管理")) != MessageBoxResult.Yes) return;
            draft.VlessNodes.Remove(node);
            if (retained == node) retained = null;
            Reload(draft.VlessNodes.FirstOrDefault());
        };
        AddButtons(dialog, panel, ids == null ? Ui.T("保存") : Ui.F($"应用到 {ids.Count} 条连接"), () =>
        {
            if (ids != null)
            {
                if (Selected() is not { } node) { list.Focus(); return; }
                draft.ApplyVlessNode(ids, node);
            }
            onSaved?.Invoke(retained);
            dialog.DialogResult = true;
        }, primaryFirst: true);
        return dialog.ShowDialog() == true;
    }

}
