using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private readonly HashSet<ServerTreeNode> markedNodes = [];
    private ServerTreeNode? rangeAnchor;
    private bool syncingTree;

    private void SetMarks(IEnumerable<ServerTreeNode> nodes)
    {
        var next = nodes.ToHashSet();
        foreach (var old in markedNodes.Except(next)) old.IsMarked = false;
        foreach (var added in next.Except(markedNodes)) added.IsMarked = true;
        markedNodes.Clear();
        markedNodes.UnionWith(next);
        if (manager is not null) ManagerStatus.Text = next.Count > 1 ? Ui.F($"已选 {next.Count} 项") : "";
        UpdateActions();
    }

    private void ResetMarks()
    {
        rangeAnchor = null;
        SetMarks([]);
    }

    // Groups in a filtered view can also contain hidden connections. Never include
    // those groups implicitly in a range, clipboard operation, or bulk delete.
    private IEnumerable<ServerTreeNode> RangeTargets(IEnumerable<ServerTreeNode> rows) =>
        !string.IsNullOrWhiteSpace(ManagerSearch.Text) || ProtocolFilter.SelectedIndex > 0
            ? rows.Where(n => !n.IsGroup) : rows;

    internal void SelectAllVisible()
    {
        if (directory is null) return;
        var targets = RangeTargets(directory.VisibleNodes()).ToArray();
        rangeAnchor = targets.FirstOrDefault();
        SetMarks(targets);
    }

    private void MarkTreeNode(ServerTreeNode node, ModifierKeys modifiers)
    {
        bool additive = modifiers.HasFlag(ModifierKeys.Control);
        if (modifiers.HasFlag(ModifierKeys.Shift) && rangeAnchor is not null && directory is not null)
        {
            var rows = directory.VisibleNodes();
            int start = rows.IndexOf(rangeAnchor), end = rows.IndexOf(node);
            if (start >= 0 && end >= 0)
            {
                var range = RangeTargets(rows.Skip(Math.Min(start, end)).Take(Math.Abs(start - end) + 1));
                SetMarks(additive ? markedNodes.Concat(range) : range);
                return;
            }
        }
        rangeAnchor = node;
        if (!additive) SetMarks([node]);
        else if (node.IsMarked) SetMarks(markedNodes.Where(n => n != node));
        else SetMarks(markedNodes.Append(node));
    }

    internal void SelectRow(TreeViewItem row, ModifierKeys modifiers, bool keepMarks = false)
    {
        if (row.DataContext is not ServerTreeNode node) return;
        syncingTree = true;
        try { row.Focus(); row.IsSelected = true; }
        finally { syncingTree = false; }
        if (!keepMarks) MarkTreeNode(node, modifiers);
    }

    private void TreeLeftDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(null, source) is not TreeViewItem row) return;
        if (OnRowButton(source)) return;
        SelectRow(row, Keyboard.Modifiers);
        if (e.ClickCount == 1 || Keyboard.Modifiers != ModifierKeys.None) e.Handled = true;
    }

    private static bool OnRowButton(object? source)
    {
        for (var visual = source as DependencyObject; visual != null; )
        {
            if (visual is ButtonBase) return true;
            if (visual is TreeViewItem or DataGridRow) break;
            visual = visual is FrameworkContentElement content ? content.Parent : VisualTreeHelper.GetParent(visual);
        }
        return false;
    }

    private void TreeNavigationKey(object sender, KeyEventArgs e)
    {
        if (directory is null) return;
        var modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.Control && e.Key is Key.X or Key.C or Key.V)
        {
            HandleConnectionClipboard(e.Key.ToString());
            e.Handled = true;
            return;
        }
        if (e.Key == Key.A && modifiers == ModifierKeys.Control)
        {
            SelectAllVisible();
            e.Handled = true;
            return;
        }
        if (!modifiers.HasFlag(ModifierKeys.Shift) || e.Key is not (Key.Up or Key.Down or Key.Home or Key.End)) return;
        var rows = directory.VisibleNodes();
        if (rows.Count == 0) return;
        var current = ServerTree.SelectedItem as ServerTreeNode;
        int index = current is null ? -1 : rows.IndexOf(current);
        int target = e.Key switch
        {
            Key.Home => 0, Key.End => rows.Count - 1,
            Key.Up => Math.Max(0, index - 1), _ => Math.Min(rows.Count - 1, index + 1)
        };
        if (FindRow(ServerTree, rows[target]) is { } row)
        {
            rangeAnchor ??= current ?? rows[target];
            SelectRow(row, modifiers);
            row.BringIntoView();
        }
        e.Handled = true;
    }

    private static TreeViewItem? FindRow(ItemsControl parent, ServerTreeNode node)
    {
        if (parent.ItemContainerGenerator.ContainerFromItem(node) is TreeViewItem match) return match;
        foreach (var child in parent.Items.OfType<ServerTreeNode>().Where(n => n.IsExpanded))
            if (parent.ItemContainerGenerator.ContainerFromItem(child) is TreeViewItem branch && FindRow(branch, node) is { } found)
                return found;
        return null;
    }

    private void TreeCollapsed(object sender, RoutedEventArgs e)
    {
        if (directory is null || markedNodes.Count == 0 || e.OriginalSource is not TreeViewItem { DataContext: ServerTreeNode collapsed }) return;
        // IsExpanded's binding can update after the routed event.
        collapsed.IsExpanded = false;
        var visible = directory.VisibleNodes().ToHashSet();
        if (rangeAnchor is not null && !visible.Contains(rangeAnchor)) rangeAnchor = collapsed;
        if (markedNodes.Any(n => !visible.Contains(n))) SetMarks(markedNodes.Where(visible.Contains));
    }
}
