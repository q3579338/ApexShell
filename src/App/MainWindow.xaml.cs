using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class MainWindow : Window
{
    private readonly WorkspaceStore store;
    private readonly HostPins pins;
    private readonly SshKeyLibrary? keyLibrary;
    private readonly LocalTools tools;
    private readonly ISshCredentials credentials;
    private Workspace workspace;
    private readonly ObservableCollection<SessionTab> sessions = [];
    private readonly WindowGroup group;
    internal Func<Window, ServerProfile, string?> KeyFilePicker { get; set; } = Dialogs.ChoosePrivateKey;
    private double sidebarWidth = 215;
    private readonly Dictionary<SessionPane, ResourceSidebar> sidebars = [];
    private ResourceSidebar? displayedSidebar;
    private ResourceSidebar? lastSidebar;
    internal ResourceSidebar Sidebar => displayedSidebar ?? IdleSidebar;
    private ConnectionIndex? directory;
    private (Workspace, string, ProtocolKind?, bool)? indexedView;
    private bool openingMarked;

    public MainWindow(WorkspaceStore store) : this(store, store.Vault is { } vault
        ? new PortableCredentials(store.DirectoryPath, vault) : new WindowsCredentials()) { }

    internal MainWindow(WorkspaceStore store, ISshCredentials credentials) : this(store, credentials, null) { }

    private MainWindow(WorkspaceStore store, ISshCredentials credentials, MainWindow? source)
    {
        this.store = store;
        group = source?.group ?? new WindowGroup();
        workspace = source?.workspace ?? store.Load();
        pins = source?.pins ?? new HostPins(store.DirectoryPath, store.Vault);
        this.credentials = credentials;
        if (store.Vault != null) keyLibrary = source?.keyLibrary ?? new SshKeyLibrary(store.DirectoryPath, store.Vault);
        tools = source?.tools ?? new LocalTools(store.DirectoryPath, store.Vault);
        if (source == null && tools.LoadError == null)
        {
            Ui.SetLanguage(tools.Preferences.UiLanguage);
            Ui.RememberLanguage(store.DirectoryPath, tools.Preferences.UiLanguage);
        }
        InitializeComponent();
        RefreshShortcutHints();
        tools.AppearanceChanged += RefreshShortcutHints;
        Ui.Changed += LanguageChanged;
        SessionTabs.ItemsSource = sessions;
        SidebarColumn.Width = new GridLength(sidebarWidth = tools.SidebarWidth);
        LoadPlacement();
        sessions.CollectionChanged += (_, _) =>
        {
            for (int i = 0; i < sessions.Count; i++) sessions[i].Index = i + 1;
            if (SessionMenu.Tag is SessionTab target && !sessions.Contains(target))
            {
                SessionMenu.Tag = null;
                SessionMenu.IsOpen = false;
            }
            else if (SessionMenu.IsOpen) UpdateSessionMenu();
        };
        if (tools.LoadError is not null) AppStatus.Text = tools.LoadError;
        UpdateTree();
        group.Windows.Add(this);
        Closed += WorkspaceWindowClosed;
    }

    private ServerTreeNode? Selected => markedNodes.Count == 1 ? markedNodes.First() : null;
    private Guid? SelectedGroup => Selected?.IsDeleted == true ? null : Selected?.Group?.Id ?? Selected?.Server?.GroupId;
    private Brush Brush(string key) => (Brush)FindResource(key);

    private void LanguageChanged()
    {
        if (managerWindow != null) managerWindow.Title = Ui.T("连接管理器");
        if (tray?.ContextMenuStrip is { } menu)
        {
            menu.Items[0].Text = Ui.T("显示工作台");
            menu.Items[1].Text = Ui.T("退出");
        }
        foreach (var tab in sessions.Concat(detached))
        {
            tab.RefreshTitle();
            if (Window.GetWindow(tab.View) is DetachedTabWindow window)
                window.Title = Ui.F($"{tab.Name}  ·  ApexShell  ·  关闭窗口返回标签");
        }
        directory?.RefreshKeys(keyLibrary?.Entries);
        UpdateTree();
        RefreshShortcutHints();
        if (SessionTabs.SelectedItem is not SessionTab) AppStatus.Text = Ui.T("配置保存在本机");
    }

    private void UpdateTree()
    {
        string filter = (manager == null ? SearchBox : ManagerSearch).Text.Trim();
        ProtocolKind? protocol = manager is null ? null : ProtocolFilter.SelectedIndex switch
        {
            1 => ProtocolKind.Ssh, 2 => ProtocolKind.Rdp, _ => null
        };
        bool deleted = manager != null && ShowDeleted.IsChecked == true;
        var view = (workspace, filter, protocol, deleted);
        if (directory == null || indexedView != view)
        {
            ResetMarks();
            directory = new ConnectionIndex(workspace, filter, protocol, deleted, keyLibrary?.Entries);
            indexedView = view;
            ServerTree.ItemsSource = directory.Roots;
        }
        NoManagerMatches.Text = directory.Roots.Count > 0 ? "" : workspace.Servers.Count == 0 ? Ui.T("暂无连接") : Ui.T("没有匹配的连接");
        ExpandButton.IsEnabled = CollapseButton.IsEnabled = directory.Roots.Any(n => n.IsGroup);
        InventoryStatus.Text = Ui.F($"{workspace.Servers.Count} 条连接　·　{workspace.Groups.Count} 个分组");
        bool quickSearchEmpty = SearchBox.Text.Length == 0;
        SearchHint.Visibility = quickSearchEmpty ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = quickSearchEmpty ? Visibility.Collapsed : Visibility.Visible;
        UpdateDirectory();
        UpdateActions();
    }

    private void UpdateDirectory()
    {
        if (directory is null || manager is not null) return;
        bool show = SearchBox.Text.Trim().Length > 0;
        IEnumerable<ConnectionRow> source = show ? directory.Rows(null) : [];
        var rows = (QuickSort.SelectedIndex switch
        {
            1 => source.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => source.OrderBy(x => x.Endpoint, StringComparer.OrdinalIgnoreCase),
            3 => source.OrderBy(x => x.GroupName, StringComparer.CurrentCultureIgnoreCase),
            _ => source.OrderByDescending(x => tools.LastVisit(x.Server.Id))
        }).ToArray();
        bool firstRun = workspace.Servers.Count == 0 && SearchBox.Text.Trim().Length == 0;
        OpenDirectory.Visibility = !firstRun && !show && manager is null ? Visibility.Visible : Visibility.Collapsed;
        ConnectionDirectory.Visibility = firstRun || !show ? Visibility.Collapsed : Visibility.Visible;
        FirstRunPanel.Visibility = firstRun ? Visibility.Visible : Visibility.Collapsed;
        NoResults.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        DirectoryTitle.Text = show ? Ui.T("搜索结果") : "";
        GroupBack.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ConnectionGrid.ItemsSource = rows;
    }

    private void UpdateActions()
    {
        if (MenuConnect is null || TreePaste is null) return;
        UpdateClipboardMenu();
        var current = Selected;
        bool removed = markedNodes.Count > 0 && markedNodes.All(n => n.IsDeleted);
        int connections = markedNodes.Count(n => n.Server != null && !n.IsDeleted);
        MenuConnect.Header = connections > 1 ? Ui.F($"打开选中的 {connections} 条连接") : Ui.T("打开连接");
        MenuConnect.IsEnabled = connections > 0 && !openingMarked && !importing;
        MenuWorkspaceDesktop.Visibility = current is { IsDeleted: false, Server: { Protocol: ProtocolKind.Rdp, RequiresProxy: false, Route: null or { Kind: RouteKind.Direct } } } &&
            credentials is PortableCredentials ? Visibility.Visible : Visibility.Collapsed;
        MenuWorkspaceDesktop.IsEnabled = MenuConnect.IsEnabled && MenuWorkspaceDesktop.Visibility == Visibility.Visible;
        int eligible = markedNodes.Count(n => !n.IsDeleted && SavedVlessNode.Supports(n.Server));
        MenuVless.IsEnabled = eligible > 0 && !importing && !openingMarked;
        MenuVless.Header = eligible > 1 ? Ui.F($"为 {eligible} 条连接设置 VLESS…") : Ui.T("设置 VLESS 节点…");
        MenuEdit.IsEnabled = current is not null && !removed && !importing;
        MenuRemove.IsEnabled = !importing && markedNodes.Any(n => !n.IsDeleted);
        int activeCount = markedNodes.Count(n => !n.IsDeleted);
        MenuRemove.Header = activeCount > 1 ? Ui.F($"删除选中的 {activeCount} 项…") : Ui.T("删除…");
        MenuRestore.Visibility = removed ? Visibility.Visible : Visibility.Collapsed;
        MenuRestore.IsEnabled = !importing;
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (ServerTree is null) return;
        if (manager is not null) manager.Close();
        ShowDirectory();
        UpdateTree();
    }

    private async void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SearchBox.Clear(); e.Handled = true; return; }
        if (e.Key is not (Key.Enter or Key.Down) || ConnectionGrid.Items.Count == 0) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        var first = (ConnectionRow)ConnectionGrid.Items[0];
        if (e.Key == Key.Enter && ConnectionGrid.Items.Count == 1)
        {
            await OpenDirectoryRowAsync(first);
            return;
        }
        // A partial search can match unrelated servers. Show the target before connecting.
        ConnectionGrid.SelectedItem = first;
        ConnectionGrid.CurrentCell = new DataGridCellInfo(first, ConnectionGrid.Columns[0]);
        var column = ConnectionGrid.Columns[0];
        ConnectionGrid.ScrollIntoView(first, column);
        ConnectionGrid.UpdateLayout();
        // DataGridRow is not focusable by default. Arrow keys and Enter need a cell.
        if (column.GetCellContent(first)?.Parent is not DataGridCell cell || !cell.Focus())
            ConnectionGrid.Focus();
    }

    // The window receives preview events before the SFTP view, including in split and detached tabs.
    internal static bool IsFileShortcut(ShortcutChord chord, object? source)
    {
        bool folder = chord.VirtualKey == 0x4E && chord.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
        bool filter = chord is { VirtualKey: 0x46, Modifiers: ModifierKeys.Control };
        if ((!folder && !filter) || source is not Visual visual) return false;
        for (DependencyObject? item = visual; item != null; item = VisualTreeHelper.GetParent(item))
            if (item is SessionPane pane)
            {
                Visual scope = folder ? pane.FileGrid : pane.FileArea;
                return visual == scope || scope.IsAncestorOf(visual);
            }
        return false;
    }

    private void AboutClicked(object sender, RoutedEventArgs e) =>
        new AboutWindow { Owner = this }.ShowDialog();

    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && pressedTab is not null)
        {
            CancelTabDrag();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && manager is not null && sender == manager)
        {
            if (ManagerSearch.Text.Length > 0) ManagerSearch.Clear(); else manager.Close();
            e.Handled = true;
            return;
        }
        var chord = ShortcutChord.From(e);
        if (IsFileShortcut(chord, e.OriginalSource)) return;
        if (!shortcutMap.TryGetValue(chord.Code, out var action))
        {
            // Legacy aliases belong to the desktop UI. In an SSH terminal ^K and ^M are input.
            if (chord.Modifiers != ModifierKeys.Control || chord.VirtualKey is not (0x4B or 0x4D) ||
                e.OriginalSource is Microsoft.Web.WebView2.Wpf.WebView2 ||
                (sender is Window root && FocusManager.GetFocusedElement(root) is Microsoft.Web.WebView2.Wpf.WebView2)) return;
            var alias = chord.VirtualKey == 0x4B ? "quick" : "manager";
            if (shortcutMap.GetValueOrDefault(ShortcutBindings.All.Single(a => a.Id == alias).Default.Code) != alias) return;
            action = alias;
        }
        var host = sender as Window ?? this;
        var pane = host is DetachedTabWindow ? host.Content as SessionPane : (SessionTabs.SelectedItem as SessionTab)?.Pane;
        if (host == manager && action is not ("manager" or "quick" or "newWindow")) return;
        if (action is "copy" or "paste" or "find" or "reconnect")
        {
            if (pane is null || !pane.IsTerminalShortcutTarget(action, e.OriginalSource)) return;
            e.Handled = e.IsRepeat || pane.RunTerminalShortcut(action);
            return;
        }
        e.Handled = e.IsRepeat || RunWindowShortcut(action, sourceWindow: host);
    }

    private void ClearSearchClicked(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void ShowAllClicked(object sender, RoutedEventArgs e)
    {
        if (manager is not null)
        {
            ManagerSearch.Clear();
            ProtocolFilter.SelectedIndex = 0;
            ShowDeleted.IsChecked = false;
            UpdateTree();
            return;
        }
        ShowDirectory();
        if (SearchBox.Text.Length > 0) SearchBox.Clear();
        else UpdateTree();
    }

    private static bool ClearTreeSelection(ItemsControl parent)
    {
        foreach (var node in parent.Items)
        {
            if (parent.ItemContainerGenerator.ContainerFromItem(node) is not TreeViewItem item) continue;
            if (item.IsSelected)
            {
                item.IsSelected = false;
                return true;
            }
            if (item.HasItems && ClearTreeSelection(item)) return true;
        }
        return false;
    }

    private void ShowSidebar(SessionPane? pane)
    {
        var target = IdleSidebar;
        if (pane is not null && !sidebars.TryGetValue(pane, out target))
        {
            target = new ResourceSidebar { Visibility = Visibility.Collapsed };
            sidebars.Add(pane, target);
            SidebarHost.Children.Add(target);
        }
        target.SortByMemory = Sidebar.SortByMemory;
        target.Bind(pane);
        if (Sidebar == target) return;
        if (lastSidebar is not null && lastSidebar != target) lastSidebar.Visibility = Visibility.Collapsed;
        lastSidebar = Sidebar;
        lastSidebar.Visibility = Visibility.Hidden;
        displayedSidebar = target;
        target.Visibility = Visibility.Visible;
    }

    private void WorkspaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Limit the rendered sidebar only. A larger window should recover the user's preferred width.
        const int contentWidth = 560, frameAndDivider = 20;
        if (e.WidthChanged && SidebarColumn is not null)
            SidebarColumn.MaxWidth = Math.Clamp(e.NewSize.Width - contentWidth - frameAndDivider, 175, 420);
    }

    private void ToggleSidebar(object sender, RoutedEventArgs e)
    {
        bool hide = SidebarHost.Visibility == Visibility.Visible;
        if (hide) sidebarWidth = SidebarColumn.Width.Value;
        SidebarHost.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        SidebarColumn.MinWidth = hide ? 0 : 175;
        SidebarColumn.Width = new GridLength(hide ? 0 : sidebarWidth);
        SidebarDividerColumn.Width = new GridLength(hide ? 0 : 4);
    }

    private void ExpandGroupsClicked(object sender, RoutedEventArgs e)
    {
        if (directory is not null) SetGroupsExpanded(directory.Roots, sender == ExpandButton);
    }

    private static void SetGroupsExpanded(IEnumerable<ServerTreeNode> nodes, bool expanded)
    {
        foreach (var node in nodes.Where(node => node.IsGroup))
        {
            node.IsExpanded = expanded;
            SetGroupsExpanded(node.Children, expanded);
        }
    }

    private void TreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!syncingTree && e.NewValue is ServerTreeNode node) MarkTreeNode(node, ModifierKeys.None);
    }

    private void TreeRightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(null, source) is TreeViewItem { DataContext: ServerTreeNode node } item)
        {
            SelectRow(item, ModifierKeys.None, keepMarks: node.IsMarked);
        }
        else { ResetMarks(); ClearTreeSelection(ServerTree); UpdateActions(); }
    }

    private void TreeMenuOpened(object sender, RoutedEventArgs e) => UpdateActions();

    // The modeless manager may have changed a route while a quick search result was visible.
    internal Task OpenDirectoryRowAsync(ConnectionRow row) =>
        OpenServerAsync(workspace.Servers.Find(s => s.Id == row.Server.Id));

    private async void DirectoryConnectClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ConnectionRow row }) await OpenDirectoryRowAsync(row);
    }

    private void DirectoryEditClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ConnectionRow row } &&
            workspace.Servers.Find(s => s.Id == row.Server.Id) is { } current) EditServer(current);
    }

    private async void DirectoryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (OnRowButton(e.OriginalSource)) return;
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(ConnectionGrid, source) is not DataGridRow { Item: ConnectionRow row }) return;
        e.Handled = true;
        await OpenDirectoryRowAsync(row);
    }

    private async void DirectoryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
            return;
        }
        if (e.Key != Key.Enter || OnRowButton(e.OriginalSource) || ConnectionGrid.SelectedItem is not ConnectionRow row) return;
        e.Handled = true;
        if (!e.IsRepeat) await OpenDirectoryRowAsync(row);
    }

    private void ShowDirectory()
    {
        manager?.Close();
        SessionTabs.SelectedIndex = -1;
        UpdateDirectory();
        WelcomePanel.Visibility = Visibility.Visible;
    }

    private void FocusSearch()
    {
        if (manager is not null) { manager.Activate(); ManagerSearch.Focus(); ManagerSearch.SelectAll(); return; }
        ShowDirectory();
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void ManagerClicked(object sender, RoutedEventArgs e) => ShowDirectory();
    private void NewSessionClicked(object sender, RoutedEventArgs e) { manager?.Close(); FocusSearch(); }

    private void ScrollTabs(object sender, MouseWheelEventArgs e)
    {
        if (sessions.Count == 0) return;
        SessionTabs.SelectedIndex = Math.Clamp(SessionTabs.SelectedIndex - Math.Sign(e.Delta), 0, sessions.Count - 1);
        e.Handled = true;
    }

    private bool Commit(Workspace next, string message)
    {
        if (group.ImportOwner != this && ImportBusy()) return false;
        try
        {
            var conflicts = next.VlessJumpConflicts(workspace);
            if (conflicts.Length != 0)
            {
                MessageBox.Show(DialogOwner,
                    Ui.F($"所选服务器仍是以下连接的直连跳板机，请先更换跳板机或取消选择该服务器。\n{string.Join("、", conflicts)}"),
                    Ui.T("未更改代理设置"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            next.CollectVlessNodes();
            store.Save(next);
            foreach (var peer in group.Windows) peer.workspace = next;
            foreach (var peer in group.Windows) peer.UpdateTree();
            AppStatus.Text = message;
            if (manager is not null) ManagerStatus.Text = message;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowError(Ui.T("无法保存本机配置"), error);
            return false;
        }
    }

    private void ShowError(string title, Exception error)
    {
        AppStatus.Text = title;
        MessageBox.Show(DialogOwner, error.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private IReadOnlyList<Dialogs.GroupChoice> GroupChoices()
    {
        string PathFor(ServerGroup group)
        {
            var names = new Stack<string>();
            var seen = new HashSet<Guid>();
            for (ServerGroup? current = group; current is not null && seen.Add(current.Id);
                 current = workspace.Groups.FirstOrDefault(x => x.Id == current!.ParentId))
                names.Push(current.Name);
            return string.Join(" / ", names);
        }

        return [new(null, Ui.T("未分组")), .. workspace.Groups.Select(group => new Dialogs.GroupChoice(group.Id, PathFor(group))).OrderBy(x => x.Label)];
    }

    private void NewServerClicked(object sender, RoutedEventArgs e) => EditServer(null);

    private void EditServer(ServerProfile? previous)
    {
        if (importing) { AppStatus.Text = Ui.T("正在导入连接，请稍候。"); return; }
        bool hasSavedPassword;
        try
        {
            hasSavedPassword = previous is { Authentication: AuthenticationKind.Password } &&
                credentials is PortableCredentials portable && portable.HasPassword(previous);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        {
            ShowError(Ui.T("无法读取工作区凭据"), ex);
            return;
        }
        var expected = previous;
        Dialogs.VlessPickerUpdate? ManageNodes(Window owner, SavedVlessNode? selected)
        {
            if (expected != null && workspace.Servers.Find(s => s.Id == expected.Id) != expected)
            {
                MessageBox.Show(owner, Ui.T("连接已在其他窗口更改，请重新选择。"), Ui.T("编辑连接"));
                return null;
            }
            var result = ManageVlessFromEditor(owner, selected);
            // Node edits are committed independently of the enclosing editor.
            if (result != null && previous != null) expected = workspace.Servers.Find(s => s.Id == previous.Id);
            return result;
        }
        var edit = Dialogs.EditServer(DialogOwner, previous, GroupChoices(), SelectedGroup, workspace.Servers, store.Vault,
            CurrentKey(previous), keyLibrary == null ? null : (owner, current) => SelectManagedKey(owner, current, previous?.Id),
            savedNodes: workspace.VlessNodes, manageNodes: ManageNodes, hasSavedPassword: hasSavedPassword);
        if (edit is null) return;
        var updated = edit.Profile;
        var next = workspace.Copy();
        if (previous is null) next.Servers.Add(updated);
        else
        {
            int index = next.Servers.FindIndex(x => x.Id == previous.Id);
            if (index < 0 || next.Servers[index] != expected)
            {
                MessageBox.Show(DialogOwner, Ui.T("连接已在其他窗口更改，请重新选择。"), Ui.T("编辑连接"));
                return;
            }
            next.Servers[index] = updated;
        }
        if (!Commit(next, Ui.F($"已保存连接「{updated.Name}」，下次连接时生效。"))) return;
        if (edit.Password is { Length: > 0 } password)
        {
            try { credentials.Save(updated, password); }
            catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException)
            { ShowError(Ui.T("连接已保存，密码未能保存"), ex); return; }
        }
        if (previous == null || (previous.Protocol == ProtocolKind.Rdp && !hasSavedPassword)) return;
        if (!edit.ClearRdpPassword && previous.Host.Equals(updated.Host, StringComparison.OrdinalIgnoreCase) &&
            previous.Port == updated.Port && previous.Protocol == updated.Protocol && previous.Username == updated.Username &&
            (updated.Protocol == ProtocolKind.Rdp || (previous.Authentication == updated.Authentication &&
                previous.ManagedKeyId == updated.ManagedKeyId &&
                string.Equals(previous.KeyPath, updated.KeyPath, StringComparison.OrdinalIgnoreCase)))) return;
        try { credentials.Forget(previous); }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        { ShowError(Ui.T("旧连接凭据未删除"), error); }
    }

    private void NewGroupClicked(object sender, RoutedEventArgs e)
    {
        if (importing) { AppStatus.Text = Ui.T("正在导入连接，请稍候。"); return; }
        string? name = Dialogs.AskText(DialogOwner, Ui.T("新建服务器分组"), Ui.T("分组名称"));
        if (name is null) return;
        var parent = SelectedGroup;
        if (workspace.Groups.Any(x => x.ParentId == parent && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            ManagerStatus.Text = AppStatus.Text = Ui.T("这个位置已有同名分组。");
            return;
        }
        var next = workspace.Copy();
        next.Groups.Add(new ServerGroup(Guid.NewGuid(), name, parent));
        Commit(next, Ui.F($"已创建分组「{name}」。"));
    }

    private void EditClicked(object sender, RoutedEventArgs e)
    {
        if (importing || Selected?.IsDeleted == true) return;
        if (Selected?.Server is { } server) { EditServer(server); return; }
        if (Selected?.Group is not { } group) return;
        var name = Dialogs.AskText(DialogOwner, Ui.T("重命名分组"), Ui.T("分组名称"), group.Name);
        if (name is null || name == group.Name) return;
        if (workspace.Groups.Any(x => x.Id != group.Id && x.ParentId == group.ParentId && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            ManagerStatus.Text = AppStatus.Text = Ui.T("这个位置已有同名分组。");
            return;
        }
        var next = workspace.Copy();
        next.Groups[next.Groups.FindIndex(x => x.Id == group.Id)] = group with { Name = name };
        Commit(next, Ui.F($"已重命名为「{name}」。"));
    }

    private void RemoveClicked(object sender, RoutedEventArgs e) =>
        RemoveMarked((message, title) => Dialogs.ConfirmChoice(DialogOwner, message, title, MessageBoxImage.Question) == MessageBoxResult.Yes);

    internal void RemoveMarked(Func<string, string, bool> confirm)
    {
        if (importing) return;
        var selected = markedNodes.Where(n => !n.IsDeleted).ToArray();
        if (selected.Length == 0) return;
        var original = workspace;
        var next = original.Copy();
        next.MoveToDeleted(
            selected.Select(n => n.Server).OfType<ServerProfile>().Select(s => s.Id).ToHashSet(),
            selected.Select(n => n.Group).OfType<ServerGroup>().Select(g => g.Id).ToHashSet());
        var servers = next.DeletedServers.Skip(original.DeletedServers.Count).ToArray();
        int groups = next.DeletedGroups.Count - original.DeletedGroups.Count;
        if (servers.Length == 0 && groups == 0) return;
        var standalone = servers.Where(s => s.GroupId is not Guid parent || !next.SameRemoval(s.Id, parent)).ToArray();
        var title = selected.Length == 1 ? Ui.F($"删除「{selected[0].Name}」") : Ui.F($"删除选中的 {selected.Length} 项");
        var counts = new List<string>();
        if (servers.Length > 0) counts.Add(Ui.F($"{servers.Length} 条连接"));
        if (groups > 0) counts.Add(Ui.F($"{groups} 个分组"));
        var message = Ui.F($"将删除{string.Join(Ui.T("和"), counts)}，30 天内可以在“显示已删除”中恢复。");
        if (groups > 0) message += Ui.T("\n子分组和连接会随文件夹一起删除，恢复时保留原有层级。");
        if (servers.Length > standalone.Length) message += Ui.T("\n随文件夹删除的连接在回收站期间保留已保存的登录凭据。");
        if (standalone.Length > 0) message += Ui.F($"\n单独删除的 {standalone.Length} 条连接将清除已保存的登录凭据。");
        if (!confirm(message, title)) return;
        if (!ReferenceEquals(workspace, original))
        {
            ManagerStatus.Text = Ui.T("连接已在其他窗口更改，请重新选择。");
            return;
        }
        if (!Commit(next, Ui.F($"已删除{string.Join(Ui.T("和"), counts)}。"))) return;
        int failed = 0;
        foreach (var server in standalone)
        {
            try { credentials.Forget(server); }
            catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException) { failed++; }
        }
        if (failed > 0)
            MessageBox.Show(DialogOwner, Ui.F($"{failed} 条连接的本机凭据未能清除。"), Ui.T("登录凭据"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void ImportClicked(object sender, RoutedEventArgs e)
    {
        if (importing) return;
        var dialog = new ImportCenter(DialogOwner, workspace, tools.ImportDirectory);
        if (dialog.ShowDialog() != true) return;
        if (dialog.RestoreRequested) { ImportBackup(); return; }
        if (dialog.FinalShellFolder is { } folder)
        {
            await ImportFolderAsync(folder);
            return;
        }
        var next = dialog.ApplyTo(workspace);
        int count = next.Servers.Count - workspace.Servers.Count;
        if (count > 0) Commit(next, Ui.F($"已导入 {count} 条连接，新增 {next.Groups.Count - workspace.Groups.Count} 个分组。原连接和密码已保留。"));
    }

    internal async Task ImportFolderAsync(string folder)
    {
        if (importing) return;
        foreach (var window in group.Windows) window.StopQueuedStarts();
        group.ImportOwner = this;
        foreach (var peer in group.Windows) peer.UpdateActions();
        AppStatus.Text = Ui.T("正在读取 FinalShell 连接…");
        try
        {
            var next = workspace.Copy();
            var availableKeys = keyLibrary?.Entries.Keys.ToHashSet();
            var summary = await Task.Run(() => FinalShellImporter.Import(folder, next, availableKeys));
            var keys = await ImportKeysAsync(folder, summary, DialogOwner);
            int linked = ApplyImportedKeys(next, keys.Links);
            string shortcutReport;
            bool hasCommands = false;
            try
            {
                var source = await Task.Run(() => FinalShellCommands.Read(folder));
                var merge = tools.Merge(source);
                tools.RememberImportDirectory(folder, source.Options);
                foreach (var peer in group.Windows) peer.CloseOnConnect.IsChecked = tools.Preferences.CloseOnConnect;
                hasCommands = source.Groups.Count > 0;
                shortcutReport = hasCommands
                    ? Ui.F($"快捷命令新增 {merge.Added} 条、{merge.AddedGroups} 组，已有 {merge.Duplicates} 条")
                    : source.HasConfiguration ? Ui.T("没有快捷命令") : Ui.T("未找到主目录 config.json");
                if (merge.Skipped > 0) shortcutReport += Ui.F($"，跳过 {merge.Skipped} 条无效项目");
                if (merge.AddedGroups > 0 && SidebarHost.Visibility == Visibility.Visible)
                    SidebarColumn.Width = new GridLength(sidebarWidth = tools.SidebarWidth);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException or InvalidDataException)
            {
                shortcutReport = Ui.T("导入快捷命令失败，原命令已保留。请检查主目录 config.json 和本机命令库。");
            }
            if (summary.Servers == 0 && summary.Duplicates == 0 && summary.Groups == 0 && !hasCommands && keyLibrary == null)
            {
                AppStatus.Text = Ui.T("没有可导入的连接。") + shortcutReport;
                return;
            }
            string result = Ui.F($"导入 {summary.Servers - summary.RemoteDesktops} 条 SSH、{summary.RemoteDesktops} 条 RDP，新增 {summary.Groups} 个分组");
            if (summary.Duplicates > 0) result += Ui.F($"，跳过 {summary.Duplicates} 条重复连接");
            if (summary.OtherProtocols > 0) result += Ui.F($"，跳过 {summary.OtherProtocols} 条其他协议");
            if (summary.Invalid > 0) result += Ui.F($"，{summary.Invalid} 条配置无法读取");
            if (summary.NeedsAttention > 0) result += Ui.F($"，{summary.NeedsAttention} 条需要核对用户名或网络设置");
            result += "。" + shortcutReport + "。" + keys.Report;
            if (summary.Servers + summary.Groups + linked > 0 && !Commit(next, result)) return;
            AppStatus.Text = result;
            new ImportResultWindow(DialogOwner, result, keys.Pending, paths => SaveImportedKeys(paths, keys.Reviewed),
                keyLibrary == null ? null : SelectManagedKey, id => keyLibrary?.Entries.GetValueOrDefault(id),
                keys.Reasons, keys.Reviewed).ShowDialog();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError(Ui.T("导入失败"), error);
        }
        finally
        {
            group.ImportOwner = null;
            RefreshSharedKeys();
            foreach (var peer in group.Windows) peer.UpdateActions();
        }
    }

    private async void ConnectClicked(object sender, RoutedEventArgs e) => await OpenSelectedAsync();

    internal bool SaveImportedKeys(IReadOnlyDictionary<Guid, SshKeySelection> paths, IReadOnlyList<KeyReview>? reviews = null)
    {
        var next = workspace.Copy();
        int linked = ApplyImportedKeys(next, paths);
        foreach (var review in reviews ?? [])
        {
            if (!review.UseSource || review.Alternative is not { Id: Guid id } key) continue;
            var index = next.Servers.FindIndex(s => s == review.Server);
            if (index < 0 || keyLibrary?.Entries.ContainsKey(id) != true)
            {
                ShowError(Ui.T("无法更换私钥"), new IOException(Ui.T("连接或密钥已改变，请重新导入并核对。")));
                return false;
            }
            next.Servers[index] = WithKey(next.Servers[index], key);
            linked++;
        }
        return linked == 0 || Commit(next, Ui.F($"已为 {linked} 条连接关联本机 SSH 私钥。"));
    }

    private int ApplyImportedKeys(Workspace next, IReadOnlyDictionary<Guid, SshKeySelection> paths)
    {
        int linked = 0;
        for (int i = 0; i < next.Servers.Count; i++)
        {
            var profile = next.Servers[i];
            if (profile.Authentication != AuthenticationKind.PrivateKey || CurrentKey(profile) != null ||
                !paths.TryGetValue(profile.Id, out var choice)) continue;
            next.Servers[i] = WithKey(profile, choice);
            linked++;
        }
        return linked;
    }

    private static ServerProfile WithKey(ServerProfile profile, SshKeySelection key)
    {
        var note = profile.ImportNote?.Replace(FinalShellImporter.MissingKeyNote, "");
        return profile with { KeyPath = key.Path, ManagedKeyId = key.Id, ImportNote = string.IsNullOrEmpty(note) ? null : note };
    }

    private ServerProfile? EnsurePrivateKey(Window owner, ServerProfile profile, bool replace = false)
    {
        if (profile.Protocol != ProtocolKind.Ssh || profile.Authentication != AuthenticationKind.PrivateKey)
            return profile;
        var index = workspace.Servers.FindIndex(p => p.Id == profile.Id && p.Authentication == profile.Authentication &&
            p.Host.Equals(profile.Host, StringComparison.OrdinalIgnoreCase) && p.Username == profile.Username && p.Port == profile.Port);
        if (!replace)
        {
            var existing = CurrentKey(index >= 0 ? workspace.Servers[index] : profile);
            if (existing != null && (existing.Id.HasValue || File.Exists(existing.Path))) return WithKey(profile, existing);
        }
        if (ImportBusy()) return null;
        var chosen = keyLibrary != null ? SelectManagedKey(owner, CurrentKey(profile), profile.Id) :
            KeyFilePicker(owner, profile) is string file ? SshKeySelection.File(file) : null;
        if (chosen == null) return null;
        if (index >= 0 && CurrentKey(workspace.Servers[index]) == chosen)
            return WithKey(profile, chosen);
        if (index >= 0)
        {
            var next = workspace.Copy();
            next.Servers[index] = WithKey(next.Servers[index], chosen);
            if (!Commit(next, Ui.F($"已为「{profile.Name}」关联本机 SSH 私钥。"))) return null;
        }
        return WithKey(profile, chosen);
    }

    private SshKeySelection? CurrentKey(ServerProfile? profile)
    {
        if (profile?.ManagedKeyId is Guid id) return keyLibrary?.Entries.GetValueOrDefault(id) is { } info ? SshKeySelection.Managed(info) : null;
        return profile?.KeyPath is string file ? SshKeySelection.File(file) : null;
    }

    private int KeyUses(Guid id) => workspace.Servers.Concat(workspace.DeletedServers).Count(p => p.ManagedKeyId == id);

    private SshKeySelection? SelectManagedKey(Window owner, SshKeySelection? current, Guid? target)
    {
        if (keyLibrary == null) return null;
        var before = keyLibrary.Entries;
        var picker = new SshKeyWindow(owner, keyLibrary, KeyUses, true, tools.ImportDirectory,
            (dialog, folder) => ImportKeyFolderAsync(dialog, folder, target), current?.Id);
        var result = picker.ShowDialog() == true ? picker.SelectedKey : null;
        if (!ReferenceEquals(before, keyLibrary.Entries)) RefreshSharedKeys();
        return result == null ? null : SshKeySelection.Managed(result);
    }

    private void ManageKeysClicked(object sender, RoutedEventArgs e)
    {
        if (keyLibrary == null || ImportBusy()) return;
        var before = keyLibrary.Entries;
        new SshKeyWindow(DialogOwner, keyLibrary, KeyUses, false, tools.ImportDirectory,
            (dialog, folder) => ImportKeyFolderAsync(dialog, folder)).ShowDialog();
        if (!ReferenceEquals(before, keyLibrary.Entries)) RefreshSharedKeys();
    }

    private void ServerGearClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { DataContext: ServerTreeNode { IsDeleted: false, Server: { } profile } }) EditServer(profile);
    }

    private void RowKeyClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!importing && sender is Button { DataContext: ServerTreeNode { IsDeleted: false, Server: { } profile } })
            EnsurePrivateKey(DialogOwner, profile);
    }

    private async void TreeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (OnRowButton(e.OriginalSource)) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) { e.Handled = true; return; }
        if (Selected?.IsDeleted == true) return;
        if (Selected?.Server is not null && e.OriginalSource is DependencyObject element &&
            ItemsControl.ContainerFromElement(null, element) is TreeViewItem { DataContext: ServerTreeNode node } &&
            node.Server is not null)
        {
            e.Handled = true;
            await OpenSelectedAsync();
        }
    }

    private async void TreeKeyDown(object sender, KeyEventArgs e)
    {
        if (OnRowButton(e.OriginalSource)) return;
        if (e.Key == Key.Delete && markedNodes.Count > 0) { RemoveClicked(sender, e); e.Handled = true; return; }
        if (Selected?.IsDeleted == true) return;
        if (e.Key == Key.F2 && Selected != null) { EditClicked(sender, e); e.Handled = true; return; }
        if (e.Key != Key.Enter || !MenuConnect.IsEnabled) return;
        e.Handled = true;
        await OpenSelectedAsync();
    }

    private async Task OpenSelectedAsync()
    {
        if (directory == null || openingMarked || importing) return;
        var targets = directory.VisibleNodes().Where(n => n.Server != null && !n.IsDeleted && markedNodes.Contains(n))
            .Select(n => n.Server!.Id).ToArray();
        if (targets.Length == 0) return;
        openingMarked = true;
        UpdateActions();
        try
        {
            await OpenServerBatchAsync(targets);
        }
        finally { openingMarked = false; UpdateActions(); }
    }

    private readonly CancellationTokenSource pendingDesktops = new();
    internal Func<System.Diagnostics.ProcessStartInfo, System.Diagnostics.Process?> StartProxiedDesktop { get; set; } = System.Diagnostics.Process.Start;
    internal Action<ServerProfile, string> OpenSystemDesktop { get; set; } = RemoteDesktop.Open;
    internal Func<ServerProfile, string, bool> OpenWorkspaceDesktop { get; set; } = WorkspaceDesktop.TryOpen;

    private async void WorkspaceDesktopClicked(object sender, RoutedEventArgs e)
    {
        if (openingMarked || importing || Selected is not { IsDeleted: false, Server: { Protocol: ProtocolKind.Rdp } server }) return;
        await OpenServerCoreAsync(server, null, useWorkspacePassword: true);
    }

    internal Task OpenServerAsync(ServerProfile? server) =>
        OpenServerCoreAsync(server, SessionTabs.SelectedItem as SessionTab);

    private async Task OpenServerCoreAsync(ServerProfile? server, SessionTab? prior, Action<SessionTab>? added = null,
        bool useWorkspacePassword = false)
    {
        if (server is null) return;
        try
        {
            server = EnsurePrivateKey(DialogOwner, server);
            if (server is null) return;
            server.ValidateForConnection();
            string? password = null;
            bool viaNode = server.Protocol == ProtocolKind.Rdp && server.Route?.Kind == RouteKind.Vless;
            if (useWorkspacePassword && !viaNode)
            {
                if (server.Protocol != ProtocolKind.Rdp || credentials is not PortableCredentials vault) return;
                password = vault.Read(server);
                if (string.IsNullOrEmpty(password))
                {
                    ManagerStatus.Text = AppStatus.Text = Ui.T("请在连接设置中填写并保存远程桌面密码。");
                    EditServer(server);
                    return;
                }
            }
            if (manager is not null && CloseOnConnect.IsChecked == true) manager.Close();
            if (server.Protocol == ProtocolKind.Rdp)
            {
                if (viaNode)
                {
                    AppStatus.Text = Ui.F($"正在启动 VLESS · {server.Name}");
                    await RemoteDesktop.OpenViaNodeAsync(server, store.DirectoryPath, store.Vault,
                        StartProxiedDesktop, pendingDesktops.Token);
                    if (exiting) return;
                }
                else if (password == null)
                    OpenSystemDesktop(server, store.DirectoryPath);
                else if (!OpenWorkspaceDesktop(server, password))
                {
                    if (Dialogs.ConfirmChoice(DialogOwner,
                        Ui.T("无法启动 Windows 远程桌面控件。是否改用系统客户端？本次不会传入工作区密码。"),
                        Ui.T("远程桌面"), MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                    OpenSystemDesktop(server, store.DirectoryPath);
                }
                RecordVisit(server);
                AppStatus.Text = viaNode ? Ui.F($"已打开 Windows 远程桌面 · {server.Name} · VLESS")
                    : Ui.F($"已打开 Windows 远程桌面 · {server.Name}");
                return;
            }
            var pane = added == null ? CreateSession(server) : AddSession(server, added);
            await pane.ConnectAsync();
            if (added != null && pane.Visibility == Visibility.Hidden && pane != previous?.Pane)
                pane.Visibility = Visibility.Collapsed;
            if (pane.ActiveShell is not null)
            {
                RecordVisit(server);
                if (added == null && !tools.Preferences.AutoSelect && prior is not null && sessions.Contains(prior) &&
                    SessionTabs.SelectedItem is SessionTab current && current.Pane == pane) SessionTabs.SelectedItem = prior;
            }
        }
        catch (OperationCanceledException) when (exiting) { }
        catch (Exception error) when (error is ArgumentException or Win32Exception or IOException or UnauthorizedAccessException
            or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        { if (!exiting) ShowError(Ui.T("无法打开连接"), error); }
    }

    private SessionPane CreateSession(ServerProfile server) => AddSession(server, null);

    private SessionPane AddSession(ServerProfile server, Action<SessionTab>? added)
    {
        var pane = new SessionPane(server, new SshTransport(pins, keyLibrary), credentials, store.DirectoryPath, id => workspace.Servers.FirstOrDefault(x => x.Id == id), tools);
        pane.ResolveKeyFile = EnsurePrivateKey;
        if (SidebarHost.Visibility != Visibility.Visible) ToggleSidebar(this, new RoutedEventArgs());
        pane.CommandSessions = CommandSessions;
        pane.CompareBatch = ShowBatch;
        var tab = new SessionTab(server.Name, pane);
        bool activate = added == null || SessionTabs.SelectedItem == null;
        // WebView2 needs its first native layout even for an unselected batch tab.
        if (!activate) pane.Visibility = Visibility.Hidden;
        SessionHost.Children.Add(pane);
        sessions.Add(tab);
        pane.StatusChanged += (_, _) =>
        {
            if (SessionMenu.IsOpen) UpdateSessionMenu();
            if (!exiting && pane.ActiveShell is null) CloseDetails(pane);
            if (sidebars.TryGetValue(pane, out var monitor)) monitor.Bind(pane);
            if (ReferenceEquals(tab, SessionTabs.SelectedItem)) AppStatus.Text = $"{tab.Name}  ·  {pane.ConnectionLabel}";
        };
        if (activate)
        {
            SessionTabs.SelectedItem = tab;
            AppStatus.Text = Ui.F($"正在打开 {server.Name}…");
        }
        added?.Invoke(tab);
        return pane;
    }

    private void SessionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (SessionHost is null) return;
        var selected = SessionTabs.SelectedItem as SessionTab;
        LayoutSessions(selected);
        ShowSidebar(selected?.Pane);
        WelcomePanel.Visibility = selected is null ? Visibility.Visible : Visibility.Collapsed;
        ManagerTab.Visibility = HomeFooter.Visibility = WelcomePanel.Visibility;
        if (selected is null) { AppStatus.Text = Ui.T("配置保存在本机"); return; }
        AppStatus.Text = $"{selected.Name}  ·  {selected.Pane.ConnectionLabel}";
        SessionTabs.ScrollIntoView(selected);
    }

    internal void OpenDetails(SessionPane pane, bool processes, Func<MonitorPanel> create, ProcessInfo? focus = null)
    {
        var all = sessions.Concat(detached);
        if (!all.Any(t => t.Pane == pane && t.Detail is null)) return;
        var tab = all.FirstOrDefault(t => t.Pane == pane && t.Detail?.ProcessesOnly == processes);
        if (tab is null)
        {
            var view = create();
            tab = new SessionTab((processes ? Ui.T("进程-") : Ui.T("系统信息-")) + pane.Profile.Name, pane, view);
            SessionHost.Children.Add(view);
            sessions.Add(tab);
        }
        if (detached.Contains(tab)) Window.GetWindow(tab.View)?.Activate();
        else
        {
            SessionTabs.SelectedItem = tab;
            if (Window.GetWindow(pane) is DetachedTabWindow) Activate();
        }
        if (focus != null) tab.Detail!.FocusProcess(focus);
    }

    private void CloseDetails(SessionPane pane)
    {
        foreach (var detail in sessions.Concat(detached).Where(t => t.Pane == pane && t.Detail is not null).ToArray())
            CloseTab(detail);
    }

    private void CloseSessionClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SessionTab tab }) CloseTab(tab);
    }

    private void CloseTab(SessionTab tab)
    {
        bool inWindow = detached.Contains(tab);
        if (!inWindow && !sessions.Contains(tab)) return;
        if (tab.Detail is null) CloseDetails(tab.Pane);
        bool wasActive = ReferenceEquals(tab, SessionTabs.SelectedItem);
        if (tab.Detail is { } detail) detail.Dispose(); else tab.Pane.Close();
        if (inWindow)
        {
            detached.Remove(tab);
            Window.GetWindow(tab.View)?.Close();
        }
        else
        {
            SessionHost.Children.Remove(tab.View);
            var index = sessions.IndexOf(tab);
            sessions.Remove(tab);
            if (sessions.Count == 0)
            {
                ShowDirectory();
                AppStatus.Text = Ui.T("已关闭会话。");
            }
            else if (wasActive)
            {
                var parent = tab.Detail is null ? null : sessions.FirstOrDefault(t => t.Pane == tab.Pane && t.Detail is null);
                var next = parent ?? sessions[Math.Min(index, sessions.Count - 1)];
                SessionTabs.SelectedItem = next;
                if (next.Detail == null && IsActive && manager == null) next.Pane.FocusTerminal();
            }
            else LayoutSessions(SessionTabs.SelectedItem as SessionTab);
        }
        if (tab.Detail is null && sidebars.Remove(tab.Pane, out var old))
        {
            if (lastSidebar == old) lastSidebar = null;
            SidebarHost.Children.Remove(old);
        }
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (group.ImportOwner == this)
        {
            e.Cancel = true;
            ImportBusy();
            return;
        }
        if (!exitFromTray && group.Windows.Count == 1 && tools.Preferences.CloseToTray)
        {
            e.Cancel = true;
            try { MinimizeToTray(); }
            catch (Exception ex) when (ex is Win32Exception or IOException or ArgumentException or InvalidOperationException)
            { ShowError(Ui.T("托盘暂不可用，窗口已保留"), ex); }
            return;
        }
        bool closesDesktops = group.Windows.Count == 1 && RemoteDesktop.HasActiveTunnels;
        if ((closesDesktops || tools.Preferences.ConfirmClose || sessions.Concat(detached).Any(x => x.Pane.HasPendingTransfers)) &&
            MessageBox.Show(DialogOwner, closesDesktops
                ? Ui.T("退出会断开通过 VLESS 连接的远程桌面，并关闭当前 SSH 会话和文件传输。")
                : Ui.T("退出会关闭当前 SSH 会话和文件传输。"), Ui.T("退出 ApexShell"),
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            e.Cancel = true;
            return;
        }
        SaveWorkSessionOnExit();
        SavePlacement();
        exiting = true;
        pendingDesktops.Cancel();
        pendingDesktops.Dispose();
        ToolsPopup.IsOpen = false;
        managerWindow?.Close();
        tools.AppearanceChanged -= RefreshShortcutHints;
        Ui.Changed -= LanguageChanged;
        DisposeTray();
        ShowSidebar(null);
        foreach (var tab in sessions.Concat(detached).ToArray())
            if (tab.Detail is { } detail) detail.Dispose(); else tab.Pane.Close();
        foreach (var tab in detached.ToArray()) Window.GetWindow(tab.View)?.Close();
    }

    public sealed class SessionTab : INotifyPropertyChanged
    {
        private int index;
        public int Index
        {
            get => index;
            set { index = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Index))); }
        }
        public string Name { get; private set; }
        internal void RefreshTitle()
        {
            if (Detail == null) return;
            Name = (Detail.ProcessesOnly ? Ui.T("进程-") : Ui.T("系统信息-")) + Pane.Profile.Name;
            PropertyChanged?.Invoke(this, new(nameof(Name)));
        }
        public SessionPane Pane { get; }
        internal MonitorPanel? Detail { get; }
        internal FrameworkElement View => (FrameworkElement?)Detail ?? Pane;
        public Visibility DotVisibility => Detail is null ? Visibility.Visible : Visibility.Collapsed;
        public Brush StatusBrush => Pane.TabIndicator;
        public event PropertyChangedEventHandler? PropertyChanged;

        internal SessionTab(string name, SessionPane pane, MonitorPanel? detail = null)
        {
            Name = name;
            Pane = pane;
            Detail = detail;
            if (detail is null) Pane.StatusChanged += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusBrush)));
        }
    }
}
