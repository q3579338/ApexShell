using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private void ManageVlessClicked(object sender, RoutedEventArgs e) => OpenVlessNodes(false);
    private void SetVlessClicked(object sender, RoutedEventArgs e) => OpenVlessNodes(true);

    private void OpenVlessNodes(bool assign)
    {
        if (ImportBusy()) return;
        var ids = markedNodes.Where(n => !n.IsDeleted && n.Server?.Protocol == ProtocolKind.Ssh)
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
        Commit(next, assign ? Ui.F($"已为 {ids.Count} 条 SSH 连接设置 VLESS，下次连接时生效。") : Ui.T("已保存 VLESS 节点。"));
    }
}

internal static partial class Dialogs
{
    internal static bool VlessLibrary(Window owner, Workspace draft, IReadOnlySet<Guid>? ids, PortableVault? vault)
    {
        var panel = new StackPanel { Margin = new Thickness(18) };
        var dialog = Create(owner, ids == null ? Ui.T("VLESS 节点管理") : Ui.T("设置 VLESS 节点"), panel, 498);
        SavedVlessNode? current = null;
        if (ids != null)
        {
            var targets = draft.Servers.Where(s => s.Protocol == ProtocolKind.Ssh && ids.Contains(s.Id)).ToArray();
            if (targets.Length == 0 || targets.Length != ids.Count) return false;
            AddField(panel, Ui.F($"已选 {targets.Length} 条 SSH 连接"), new TextBox
            {
                Name = "VlessTargets", IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 84,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Text = string.Join(" · ", targets.Select(t => t.Name))
            });
            panel.Children.Add(Hint(Ui.T("将替换所选连接的代理设置，下次连接时生效。"), "SecondaryBrush"));
            current = draft.VlessNodes.FirstOrDefault(n => targets.All(t => t.Route == n.Route));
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
        panel.Children.Add(list);
        var status = Hint("", "SecondaryBrush");
        panel.Children.Add(status);
        SavedVlessNode? Selected() => list.SelectedItem as SavedVlessNode;
        void RefreshStatus()
        {
            var node = Selected();
            edit.IsEnabled = node != null;
            remove.IsEnabled = node != null && draft.VlessUsage(node) == 0;
            status.Text = node == null
                ? draft.VlessNodes.Count == 0 ? Ui.T("暂无节点。点“新增节点”粘贴分享链接。") : Ui.T("请选择一个节点。")
                : Ui.F($"{node.Route.Host}:{node.Route.Port} · {draft.VlessUsage(node)} 条连接使用（含回收站）");
        }
        void Reload(SavedVlessNode? selection)
        {
            list.ItemsSource = draft.VlessNodes.ToArray();
            list.SelectedItem = selection;
            if (selection != null) list.ScrollIntoView(selection);
            RefreshStatus();
        }
        list.SelectionChanged += (_, _) => RefreshStatus();
        Reload(current ?? (ids == null ? draft.VlessNodes.FirstOrDefault() : null));
        void Change(SavedVlessNode? previous)
        {
            if (EditVlessNode(dialog, draft, previous, vault) is { } saved) Reload(saved);
        }
        add.Click += (_, _) => Change(null);
        edit.Click += (_, _) => Change(Selected());
        remove.Click += (_, _) =>
        {
            if (Selected() is not { } node || draft.VlessUsage(node) != 0) return;
            if (ConfirmChoice(dialog, Ui.F($"删除节点“{node.Name}”？"), Ui.T("VLESS 节点管理")) != MessageBoxResult.Yes) return;
            draft.VlessNodes.Remove(node);
            Reload(draft.VlessNodes.FirstOrDefault());
        };
        AddButtons(dialog, panel, ids == null ? Ui.T("保存") : Ui.F($"应用到 {ids.Count} 条连接"), () =>
        {
            if (ids != null)
            {
                if (Selected() is not { } node) { list.Focus(); return; }
                draft.ApplyVlessNode(ids, node);
            }
            dialog.DialogResult = true;
        }, primaryFirst: true);
        return dialog.ShowDialog() == true;
    }

    private static SavedVlessNode? EditVlessNode(Window owner, Workspace draft, SavedVlessNode? previous, PortableVault? vault)
    {
        var panel = new StackPanel { Margin = new Thickness(18) };
        var dialog = Create(owner, previous == null ? Ui.T("新增 VLESS 节点") : Ui.T("编辑 VLESS 节点"), panel, 454);
        var name = AddText(panel, Ui.T("节点名称"), previous?.Name);
        name.MaxLength = 100;
        var link = new PasswordBox { MaxLength = 16384 };
        AddField(panel, Ui.T("VLESS 分享链接"), link);
        if (previous != null) panel.Children.Add(Hint(Ui.T("留空保留原链接。更换链接会更新所有使用该节点的连接。"), "SecondaryBrush"));
        var error = Hint("", "DangerBrush");
        panel.Children.Add(error);
        SavedVlessNode? result = null;
        AddButtons(dialog, panel, Ui.T("确定"), () =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name.Text))
                {
                    error.Text = Ui.T("请输入节点名称。");
                    name.Focus();
                    return;
                }
                using var input = link.SecurePassword;
                var route = previous != null && input.Length == 0 ? previous.Route : VlessNode.Parse(link.Password).Protect(vault);
                var node = new SavedVlessNode(name.Text.Trim(), route);
                if (previous == null) draft.AddVlessNode(node);
                else
                {
                    int used = draft.VlessUsage(previous);
                    if (previous.Route != route && used > 0 &&
                        ConfirmChoice(dialog, Ui.F($"更新链接会影响 {used} 条连接（含回收站），下次连接时生效。是否继续？"),
                            Ui.T("编辑 VLESS 节点")) != MessageBoxResult.Yes) return;
                    draft.ReplaceVlessNode(previous, node);
                }
                result = node;
                dialog.DialogResult = true;
            }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException or FormatException or InvalidOperationException)
            {
                error.Text = ex is ArgumentException ? ex.Message : Ui.T("请检查节点名称和分享链接。");
            }
        }, primaryFirst: true);
        dialog.Loaded += (_, _) => name.Focus();
        try { return dialog.ShowDialog() == true ? result : null; }
        finally { link.Clear(); }
    }
}
