using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class SessionPane
{
    // The tree creates controls only for visible rows. Unvisited folders share one
    // expansion hint and retain the entry's name, not a second copy of its full path.
    internal sealed class FolderNode(string name, FolderNode? parent = null, bool hint = false, SessionPane? owner = null)
        : System.ComponentModel.INotifyPropertyChanged
    {
        private static readonly FolderNode[] Unloaded = [new("…", hint:true)];
        private readonly SessionPane? pane = parent?.pane ?? owner;
        private string? path;
        public string Name { get; } = name;
        public FolderNode? Parent { get; } = parent;
        public string Path => path ??= Parent == null ? Name : RemoteFiles.Combine(Parent.Path,Name);
        public bool IsFolder { get; } = !hint;
        public int Level { get; } = (parent?.Level ?? 0) + 1;
        public Thickness Indent => new(16*(Level-1),0,0,0);
        public bool CanExpand => Children.Length != 0;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public FolderNode[] Children
        {
            get;
            set
            {
                field = value;
                if (IsExpanded && pane != null) pane.folderRowsDirty = true;
                PropertyChanged?.Invoke(this,new(nameof(Children)));
                PropertyChanged?.Invoke(this,new(nameof(CanExpand)));
            }
        } = hint ? [] : Unloaded;
        public bool IsExpanded
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                PropertyChanged?.Invoke(this,new(nameof(IsExpanded)));
                pane?.FolderExpansionChanged(this);
            }
        }
        public bool LoadedChildren;
        public bool LoadingChildren;
        public int Revision;
    }

    private bool syncingTree;
    private DispatcherOperation? queuedFolderSelection;
    private DispatcherOperation? queuedFolderProjection;
    private List<FolderNode> folderRows = [];
    private bool folderRowsDirty;
    private double savedTreeWidth = 180;
    private FolderNode? activeFolder;
    private void SizeDirectoryTree(double width)
    {
        bool show = width >= 555;
        if (!show && FolderWidth.Width.Value > 0) savedTreeWidth = FolderWidth.Width.Value;
        FolderWidth.MinWidth = show ? 95 : 0;
        FolderWidth.MaxWidth = show ? Math.Min(460, width * .42) : 0;
        if (!show || FolderWidth.Width.Value == 0) FolderWidth.Width = new GridLength(show ? savedTreeWidth : 0);
        FolderGap.Width = new GridLength(show ? 5 : 0);
        RemoteTree.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearDirectoryTree()
    {
        queuedFolderSelection?.Abort();
        queuedFolderSelection = null;
        queuedFolderProjection?.Abort();
        queuedFolderProjection = null;
        activeFolder = null;
        RemoteTree.ItemsSource = null;
        folderRows = [];
    }

    private void FolderTreeVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (RemoteTree.IsVisible && activeFolder != null) RevealFolder(activeFolder);
    }

    private void FolderExpansionChanged(FolderNode node)
    {
        if (!node.CanExpand) return;
        folderRowsDirty = true;
        if (syncingTree || closed || !RemoteTree.IsVisible) return;
        if (node.IsExpanded) _ = ExpandFolderAsync(node);
        // Finish the toggle's TwoWay binding before updating its container.
        queuedFolderProjection?.Abort();
        queuedFolderProjection = Dispatcher.InvokeAsync(() =>
        {
            queuedFolderProjection = null;
            if (!closed && folderRows.Count > 0) ProjectFolders(folderRows[0],true);
        },DispatcherPriority.DataBind);
    }

    private void FolderHeaderPressed(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement { DataContext:FolderNode { CanExpand:true } node }) return;
        node.IsExpanded = !node.IsExpanded;
        e.Handled = true;
    }

    private void FolderKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || RemoteTree.SelectedItem is not FolderNode node) return;
        FolderNode? target = null;
        switch (e.Key)
        {
            case Key.Left when !node.IsExpanded || !node.CanExpand: target = node.Parent; break;
            case Key.Left or Key.Subtract: node.IsExpanded = false; break;
            case Key.Right when node.IsExpanded: target = node.Children.FirstOrDefault(n => n.IsFolder); break;
            case Key.Right or Key.Add: if (node.CanExpand) node.IsExpanded = true; break;
            default: return;
        }
        if (target != null) FolderContainer(target)?.Focus();
        e.Handled = true;
    }

    private async Task ExpandFolderAsync(FolderNode node)
    {
        if (node.LoadedChildren || node.LoadingChildren || files is not { } remote ||
            connection is not { IsCancellationRequested:false } live || !RemoteTree.IsVisible) return;
        int revision = node.Revision;
        node.LoadingChildren = true;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(live.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            var entries = await remote.ListAsync(node.Path,timeout.Token);
            if (remote == files && !closed && revision == node.Revision) SetFolderChildren(node,entries);
        }
        catch (Exception)
        {
            if (remote == files && !closed && revision == node.Revision && !node.Children.Any(n => n.IsFolder))
            {
                node.Children = [new(Ui.T("读取失败，收起后重试"),hint:true)];
                if (folderRows.Count > 0) ProjectFolders(folderRows[0],true);
            }
        }
        finally { node.LoadingChildren = false; }
    }

    // Keep already expanded subtrees when a parent is refreshed. Never walk symlinks recursively.
    private void SetFolderChildren(FolderNode node, IReadOnlyList<RemoteEntry> entries)
    {
        node.Revision++;
        node.LoadedChildren = true;
        var previous = node.Children;
        int count = 0;
        bool unchanged = true;
        foreach (var entry in entries)
        {
            if (!entry.Directory || entry.SymbolicLink) continue;
            if (count >= previous.Length || !previous[count].IsFolder || previous[count].Name != entry.Name)
                unchanged = false;
            count++;
        }
        if (unchanged && count == previous.Length) return;

        var existing = previous.Where(n => n.IsFolder).ToDictionary(n => n.Name,StringComparer.Ordinal);
        var next = activeFolder;
        while (next != null && next.Parent != node) next = next.Parent;
        var children = new FolderNode[count];
        int index = 0;
        foreach (var entry in entries)
        {
            if (!entry.Directory || entry.SymbolicLink) continue;
            children[index++] = existing.TryGetValue(entry.Name,out var child) ? child : new FolderNode(entry.Name,node);
            if (child == next) next = null;
        }
        // A restricted or stale ancestor listing may omit the active path.
        if (next != null) children = [..children,next];
        bool prior = syncingTree;
        syncingTree = true;
        try
        {
            node.Children = children;
            if (!prior && folderRows.Count > 0) ProjectFolders(folderRows[0],true);
        }
        finally { syncingTree = prior; }
    }

    private void SyncDirectoryTree(string path, IReadOnlyList<RemoteEntry> entries)
    {
        syncingTree = true;
        try
        {
            var root = folderRows.Count == 0 ? new FolderNode("/",owner:this) : folderRows[0];
            var node = root;
            foreach (string part in path.Split('/',StringSplitOptions.RemoveEmptyEntries))
            {
                var child = Array.Find(node.Children,n => n.IsFolder && n.Name == part);
                if (child == null)
                {
                    child = new FolderNode(part,node);
                    node.Children = node.Children is [{ IsFolder:false }] ? [child] : [..node.Children,child];
                }
                node.IsExpanded = true;
                node = child;
            }
            activeFolder = node;
            SetFolderChildren(node,entries);
            node.IsExpanded = true;
            ProjectFolders(root,false);
            if (RemoteTree.IsVisible) RevealFolder(node);
        }
        finally { syncingTree = false; }
    }

    private void RevealFolder(FolderNode node)
    {
        SelectFolder(node);
        // Ancestors load after the current listing so a slow root never blocks the file grid.
        for (var parent = node.Parent; parent != null; parent = parent.Parent)
            if (parent.IsExpanded) _ = ExpandFolderAsync(parent);
    }

    // A hierarchical panel estimates the height of every sibling from the branches
    // it just measured. One expanded folder can distort a 12,000-row extent. Keep
    // the hierarchy in the model and give WPF a single list of fixed-height rows.
    private void ProjectFolders(FolderNode root, bool preserveView)
    {
        if (!folderRowsDirty && folderRows.Count != 0) return;
        folderRowsDirty = false;
        var rows = new List<FolderNode>(Math.Max(folderRows.Count,root.Children.Length+1));
        Append(root);
        void Append(FolderNode node)
        {
            rows.Add(node);
            if (!node.IsExpanded) return;
            foreach (var child in node.Children)
                if (child.IsFolder) Append(child);
                else rows.Add(new FolderNode(child.Name,node,hint:true));
        }
        if (rows.SequenceEqual(folderRows)) return;
        bool revealing = queuedFolderSelection != null;
        var selected = !revealing && fileAction != null ? RemoteTree.SelectedItem as FolderNode ?? activeFolder : activeFolder;
        int top = (int)(FindItemsPanel(RemoteTree)?.VerticalOffset ?? 0);
        var anchor = top < folderRows.Count ? folderRows[top] : null;
        bool focused = RemoteTree.IsKeyboardFocusWithin;
        bool prior = syncingTree;
        syncingTree = true;
        try { RemoteTree.ItemsSource = folderRows = rows; }
        finally { syncingTree = prior; }
        if (!preserveView || !RemoteTree.IsVisible) return;
        while (selected != null && !rows.Contains(selected)) selected = selected.Parent;
        if (selected == null) return;
        // A late ancestor listing must not cancel navigation to an offscreen child.
        int start = anchor != null ? rows.IndexOf(anchor) : -1;
        if (revealing && selected == activeFolder) SelectFolder(selected);
        else SelectFolder(selected,start >= 0 ? start : top,focused);
    }

    private void SelectFolder(FolderNode node, int? restoreTop = null, bool restoreFocus = false)
    {
        queuedFolderSelection?.Abort();
        queuedFolderSelection = Dispatcher.InvokeAsync(() =>
        {
            queuedFolderSelection = null;
            if ((restoreTop == null && activeFolder != node) || !RemoteTree.IsVisible || closed) return;
            syncingTree = true;
            try
            {
                if (FolderContainer(node) is not { } row) return;
                row.IsSelected = true;
                if (restoreFocus) row.Focus();
                if (restoreTop is int top) FindItemsPanel(RemoteTree)?.SetVerticalOffset(top);
                else row.BringIntoView(new Rect(node.Indent.Left,0,48,21));
            }
            finally { syncingTree = false; }
        },DispatcherPriority.Loaded);
    }

    private TreeViewItem? FolderContainer(FolderNode node)
    {
        var generator = RemoteTree.ItemContainerGenerator;
        if (generator.ContainerFromItem(node) is TreeViewItem row) return row;
        int index = folderRows.IndexOf(node);
        if (index < 0 || FindItemsPanel(RemoteTree) is not { } panel) return null;
        panel.SetVerticalOffset(Math.Max(0,index - Math.Floor(panel.ViewportHeight/2)));
        RemoteTree.UpdateLayout();
        return generator.ContainerFromIndex(index) as TreeViewItem;
    }

    private static VirtualizingStackPanel? FindItemsPanel(DependencyObject parent)
    {
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is VirtualizingStackPanel { IsItemsHost:true } panel) return panel;
            if (child is not TreeViewItem && FindItemsPanel(child) is { } found) return found;
        }
        return null;
    }

    private async void FolderSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (syncingTree || e.NewValue is not FolderNode { IsFolder:true } node) return;
        queuedFolderSelection?.Abort();
        queuedFolderSelection = null;
        if (files == null) return;
        if (node.Path == currentPath && fileAction == null) return;
        if (fileAction != null)
        {
            pendingDirectory = node.Path;
            pendingFromUser = true;
            return;
        }
        await NavigateAsync(node.Path,fromUser:true);
    }
}
