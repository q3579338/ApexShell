using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var currentDesktop = DesktopName();
        var clipboardOnly = args.Length == 4 && args[3].StartsWith("--clipboard=", StringComparison.Ordinal);
        var safeDesktop = (args.Length == 3 || clipboardOnly) && args[1] == "--desktop" &&
            System.Text.RegularExpressions.Regex.IsMatch(args[2], "^SshWorkbenchTest-[0-9a-f]{12}$") &&
            currentDesktop.Equals(args[2], StringComparison.Ordinal);
        if (args.Length == 0 || (!safeDesktop && !(args.Length == 1 && currentDesktop.StartsWith("CodexSandboxDesktop-", StringComparison.Ordinal))))
        {
            Console.Error.WriteLine("Skipped visual check: the isolated test desktop was not verified.");
            return 3;
        }
        if (safeDesktop && args[0] == "--second-instance")
        {
            using var attempt = new WorkbenchInstance(TestInstanceName(currentDesktop));
            return attempt.IsPrimary ? 11 : 0;
        }
        if (safeDesktop && args[0] == "--copied-login") return CopiedLoginInFreshProcess().GetAwaiter().GetResult();
        var destination = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(destination);
        using var report = new StreamWriter(Path.Combine(destination, clipboardOnly ? "clipboard-check.log" : "ui-check.log"), append: false, Encoding.UTF8) { AutoFlush = true };
        if (safeDesktop)
        {
            Console.SetOut(report);
            Console.SetError(report);
        }
        try
        {
            if (!clipboardOnly && Environment.GetEnvironmentVariable("APEXSHELL_TREE_CHECK") == "1") return CheckDirectoryTreeOnly();
            if (!clipboardOnly && Environment.GetEnvironmentVariable("APEXSHELL_LATENCY_CHECK") == "1") return CheckReleaseLatency(destination);
            if (!clipboardOnly) return RunChecks(destination);
            var station = ObjectName(GetProcessWindowStation());
            if (station.Length == 0 || station.Equals("WinSta0", StringComparison.OrdinalIgnoreCase) || args[3] != "--clipboard=" + station)
                throw new InvalidOperationException("Private clipboard station required.");
            CheckWindowsClipboard();
            return 0;
        }
        catch (Exception error)
        {
            report.WriteLine("Startup or dispatcher failure: " + error);
            return 1;
        }
    }

    private static int RunChecks(string destination)
    {
        CheckInputQueue();
        var data = Directory.CreateTempSubdirectory("ssh-workbench-ui-").FullName;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/ApexShell;component/Theme.xaml")
        });
        var store = new WorkspaceStore(data);
        var fixtureCredentials = new WindowsCredentials("SshWorkbench-UiCheck-" + Guid.NewGuid().ToString("N"));
        var firstRun = new MainWindow(store, fixtureCredentials) { ShowActivated = false, ShowInTaskbar = false, Width = 1120, Height = 720 };
        var group = new ServerGroup(Guid.NewGuid(), "生产环境");
        var lab = new ServerGroup(Guid.NewGuid(), "测试环境");
        var host = new ServerProfile(Guid.NewGuid(), "APP-SG01", "192.0.2.12", 22, "ubuntu", group.Id);
        store.Save(new Workspace
        {
            Groups = [group, lab, new ServerGroup(Guid.NewGuid(), "云主机"), new ServerGroup(Guid.NewGuid(), "存档")],
            DeletedServers = [new(Guid.NewGuid(), "旧主机", "192.0.2.220", 22, "demo")],
            Servers =
            [
                host,
                new(Guid.NewGuid(), "构建节点", "192.0.2.20", 2222, "build", lab.Id),
                new(Guid.NewGuid(), "应用网关", "192.0.2.15", 22, "admin", group.Id),
                new(Guid.NewGuid(), "数据库备份", "192.0.2.16", 22, "backup", group.Id),
                new(Guid.NewGuid(), "Windows 桌面", "192.0.2.24", 3397, "deploy", lab.Id, Protocol: ProtocolKind.Rdp),
                .. Enumerable.Range(1, 20).Select(i => new ServerProfile(Guid.NewGuid(),
                    i <= 5 ? $"RDP-{i:00}" : i == 6 ? "DEMOHOST01" : i == 7 ? "EDGE-备用节点" : $"WEB-{i - 5:00}", $"192.0.2.{i + 50}", i <= 5 ? 3389 : 22,
                    i <= 5 ? "administrator" : "demo", Protocol: i <= 5 ? ProtocolKind.Rdp : ProtocolKind.Ssh))
            ]
        });
        var window = new MainWindow(store, fixtureCredentials) { ShowActivated = false, ShowInTaskbar = false, Width = 1240, Height = 790 };
        app.Dispatcher.InvokeAsync(async () =>
        {
            SessionPane? pane = null;
            SessionPane? secondPane = null;
            try
            {
                firstRun.Show();
                if (Environment.GetEnvironmentVariable("APEXSHELL_VLESS_CHECK") == "1")
                {
                    await CheckServerEditor(data, destination);
                    await CheckVlessLibrary(data);
                    await CheckVlessDetails(data, destination);
                    firstRun.Close();
                    app.Shutdown(0);
                    return;
                }
                await Task.Delay(140);
                VerifyHeading(firstRun, "连接第一台服务器");
                Capture(firstRun, Path.Combine(destination, "first-run.png"));
                await CheckRelaunch(firstRun);
                await CheckLanguages(data, destination);
                firstRun.Close();
                window.Show();
                await Task.Delay(180);
                VerifyHeading(window, "快速连接");
                await Task.Run(CheckZModemAsync);
                await CheckWorkspaceMenu(window, destination);
                CheckAbout(window, destination);
                await CheckPingAsync(window, destination);
                CheckCommandParameters(window, destination);
                if (!window.Sidebar.IsVisible) throw new Exception("Monitor is not docked.");
                var grid = (DataGrid)window.FindName("ConnectionGrid");
                var search = (TextBox)window.FindName("SearchBox");
                if (grid.Items.Count != 0 || grid.IsVisible) throw new InvalidOperationException("Home exposed the full connection directory.");
                search.Text = "ubuntu";
                if (grid.Items.Count != 1) throw new InvalidOperationException("User search did not filter both views.");
                await Task.Delay(100);
                Capture(window, Path.Combine(destination, "search.png"));
                try
                {
                    Ui.SetLanguage("en");
                    window.UpdateLayout();
                    Capture(window, Path.Combine(destination, "search-en.png"));
                    var preferred = window.SidebarColumn.Width;
                    var normalWidth = window.Width;
                    window.SidebarColumn.Width = new GridLength(420);
                    window.Width = window.MinWidth;
                    await Task.Delay(80);
                    window.UpdateLayout();
                    var client = (Grid)window.Content;
                    if (client.ActualWidth > window.ActualWidth ||
                        window.ToolsButton.TranslatePoint(new Point(window.ToolsButton.ActualWidth, 0), client).X > client.ActualWidth - 25 ||
                        window.SearchBox.ActualWidth < 110 || window.SidebarColumn.ActualWidth > 220)
                        throw new Exception("Expanded monitor column clipped the toolbar or Quick Connect.");
                    Capture(window, Path.Combine(destination, "search-compact-en.png"));
                    window.Width = normalWidth;
                    await Task.Delay(80);
                    window.UpdateLayout();
                    if (Math.Abs(window.SidebarColumn.ActualWidth - 420) > 1)
                        throw new Exception("Resizing lost the preferred monitor width.");
                    window.SidebarColumn.Width = preferred;
                    Console.WriteLine("PASS minimum window keeps menu and quick search visible and restores wide sidebar.");
                }
                finally { Ui.SetLanguage("zh-CN"); }
                var systemDesktop = window.OpenSystemDesktop;
                var opened = new List<Guid>();
                window.OpenSystemDesktop = (server, _) => opened.Add(server.Id);
                try
                {
                    void KeyAt(UIElement control, Key key) =>
                        control.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(control)!, Environment.TickCount, key)
                            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    search.Text = "RDP-";
                    window.UpdateLayout();
                    search.Focus();
                    KeyAt(search, Key.Enter);
                    window.UpdateLayout();
                    if (opened.Count != 0 || grid.SelectedIndex != 0 || grid.Items.Count < 2)
                        throw new Exception("Ambiguous search opened a server or did not select the first row.");
                    var resultRow = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
                    var editButton = Visuals<Button>(resultRow).Single(b => Equals(b.ToolTip, Ui.T("编辑连接")));
                    KeyAt(editButton, Key.Enter);
                    if (opened.Count != 0) throw new Exception("Quick Connect intercepted Enter on an edit button.");
                    if (FocusManager.GetFocusedElement(window) is not DataGridCell cell || !resultRow.IsAncestorOf(cell))
                        throw new Exception($"Quick Connect did not focus the first cell: {FocusManager.GetFocusedElement(window)?.GetType().Name}.");
                    KeyAt(cell, Key.Enter);
                    if (opened.Count != 1 || opened[0] != ((ConnectionRow)grid.SelectedItem).Server.Id)
                        throw new Exception("Quick Connect did not open the selected result exactly once.");
                    KeyAt(grid, Key.Escape);
                    if (search.SelectedText != "RDP-") throw new Exception("Escape did not return to the search field.");
                    search.Text = "RDP-04";
                    KeyAt(search, Key.Down);
                    if (opened.Count != 1 || grid.SelectedIndex != 0) throw new Exception("Down auto-connected.");
                    KeyAt(search, Key.Enter);
                    if (opened.Count != 2 || opened[1] != ((ConnectionRow)grid.Items[0]).Server.Id)
                        throw new Exception("Single-result Enter failed.");
                    Console.WriteLine("PASS Quick Connect disambiguation, Down, Enter, Escape and edit-button routing with a fake RDP client.");
                }
                finally { window.OpenSystemDesktop = systemDesktop; }
                search.Text = "测试环境";
                if (grid.Items.Count != 2) throw new InvalidOperationException("Group search did not find descendants.");
                search.Clear();
                window.UpdateLayout();
                var tree = (TreeView)window.FindName("ServerTree");
                var manage = app.Dispatcher.InvokeAsync(async () =>
                {
                    var dialog = app.Windows.OfType<Window>().Single(w => w.Owner == window && w.IsVisible);
                    try
                    {
                        dialog.UpdateLayout();
                        if (!tree.IsVisible) throw new Exception("Connection manager did not open.");
                        if (tree.Items.OfType<ServerTreeNode>().Any(t => t.IsExpanded) || grid.Items.Count > 0 || grid.IsVisible)
                            throw new Exception("Manager should start collapsed with an empty right side.");
                        var left = window.Left;
                        var top = window.Top;
                        async Task AssertFollows()
                        {
                            await Task.Delay(140);
                            var point = window.FolderManager.PointToScreen(new Point(3, window.FolderManager.ActualHeight+3));
                            var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)point.X,(int)point.Y)).WorkingArea;
                            var scale = System.Windows.Media.VisualTreeHelper.GetDpi(window);
                            var x = Math.Clamp(point.X,area.Left,Math.Max(area.Left, area.Right-dialog.Width*scale.DpiScaleX));
                            var y = Math.Clamp(point.Y,area.Top,Math.Max(area.Top,area.Bottom-dialog.Height*scale.DpiScaleY));
                            if (Math.Abs(dialog.Left*scale.DpiScaleX-x)>2 || Math.Abs(dialog.Top*scale.DpiScaleY-y)>2 || !dialog.IsVisible)
                                throw new Exception($"Manager did not follow {window.WindowState} {dialog.Left},{dialog.Top} expected {x},{y}");
                        }
                        window.WindowState = WindowState.Maximized;
                        await AssertFollows();
                        window.WindowState = WindowState.Normal;
                        await AssertFollows();
                        window.Left = left + 72; window.Top = top + 40;
                        await AssertFollows();
                        window.Left = left; window.Top = top;
                        await AssertFollows();
                        Console.WriteLine("PASS manager follows maximize, restore, owner movement and return.");
                        var demo = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromIndex(9);
                        demo.IsSelected = true;
                        dialog.UpdateLayout();
                        void VerifyTreeText()
                        {
                            var names = Visuals<TextBlock>(tree).Where(t => t.IsVisible && t.Name == "RowName").ToList();
                            foreach (var value in new[] { "DEMOHOST01", "EDGE-备用节点", "测试环境" })
                            {
                                var name = names.Single(t => t.Text == value);
                                var probe = new TextBlock { Text = value, FontSize = name.FontSize, FontFamily = name.FontFamily };
                                probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                                if (name.FontWeight != FontWeights.Normal || name.ActualWidth + 1 < probe.DesiredSize.Width)
                                    throw new Exception($"Tree name clipped or bold: {value}, {name.ActualWidth} for {probe.DesiredSize.Width}.");
                            }
                        }
                        VerifyTreeText();
                        foreach (var text in Visuals<TextBlock>(tree).Where(t => t.IsVisible && t.Name is "RowName" or "HostCell"))
                        {
                            if (text.Foreground is not SolidColorBrush ink || ink.Color.R != ink.Color.G ||
                                ink.Color.G != ink.Color.B || ink.Color.R > 100)
                                throw new Exception("Connection tree should use legible neutral text for groups, names and hosts.");
                        }
                        Console.WriteLine("PASS neutral text in the connection list, including folders, hosts and selected items.");
                        var sshTiles = Visuals<System.Windows.Controls.Image>(tree)
                            .Where(icon => icon.Name == "SshDevice" && icon.IsVisible).ToList();
                        if (sshTiles.Count == 0 || sshTiles.Any(icon => icon.Source is not DrawingImage ||
                            icon.DataContext is not ServerTreeNode { IsDesktop: false, IsGroup: false }) ||
                            !Visuals<Grid>(tree).Any(g => g.Name == "DesktopDevice" && g.IsVisible &&
                                g.DataContext is ServerTreeNode { IsDesktop: true }))
                            throw new Exception("Unexpected connection type icon in the manager.");
                        Console.WriteLine("PASS distinct SSH and remote desktop icons in the connection manager.");
                        Capture(dialog, Path.Combine(destination, "connection-manager.png"));
                        Capture(dialog, Path.Combine(destination, "connection-manager-125.png"));
                        CaptureWorkspaceManager(window, dialog, destination);
                        void VerifyHostColumn()
                        {
                            dialog.UpdateLayout();
                            double right = window.ManagerColumns.TranslatePoint(new Point(window.ManagerColumns.ActualWidth, 0), tree).X;
                            if (Math.Abs(right - window.ColumnOptions.TranslatePoint(new Point(), tree).X) > 2)
                                throw new Exception("Connection columns clipped or extending into column settings.");
                            var heading = window.HostHeading.TranslatePoint(new Point(), tree).X;
                            var cells = Visuals<TextBlock>(tree).Where(t => t.IsVisible && t.Name == "HostCell" && t.Text.Length > 0).ToArray();
                            if (cells.Length == 0 || cells.Any(cell => Math.Abs(cell.TranslatePoint(new Point(), tree).X - heading) > 2))
                                throw new Exception("Connection manager host column shifted with tree depth or window width.");
                        }
                        VerifyHostColumn();
                        CheckManagerColumns(window, dialog, store, destination, VerifyHostColumn);
                        var normalWidth = dialog.Width;
                        try
                        {
                            Ui.SetLanguage("en");
                            dialog.Width = dialog.MinWidth;
                            await Task.Delay(60);
                            dialog.UpdateLayout();
                            VerifyHostColumn();
                            Capture(dialog, Path.Combine(destination, "manager-compact-en.png"));
                        }
                        finally
                        {
                            dialog.Width = normalWidth;
                            Ui.SetLanguage("zh-CN");
                            dialog.UpdateLayout();
                        }
                        VerifyTreeText();
                        Console.WriteLine("PASS regular-weight Latin and CJK tree names fit on open and after resize.");
                        var keyButton = (Button)window.FindName("KeyManager");
                        if (keyButton.Content is not System.Windows.Controls.Image { Source: DrawingImage } || !keyButton.IsVisible)
                            throw new Exception("Key manager artwork missing.");
                        CaptureElement((FrameworkElement)keyButton.Parent, Path.Combine(destination, "key-125.png"));
                        Console.WriteLine("PASS key manager vector button present in the connection toolbar.");
                        Click(window, "ExpandButton");
                        dialog.UpdateLayout();
                        if (tree.Items.OfType<ServerTreeNode>().Any(t => t.IsGroup && !t.IsExpanded)) throw new Exception("Expand all failed.");
                        VerifyHostColumn();
                        Capture(dialog, Path.Combine(destination, "manager-expanded.png"));
                        Click(window, "CollapseButton");
                        window.ManagerSearch.Text = "ubuntu";
                        dialog.UpdateLayout();
                        if (window.ClearSearch.Visibility != Visibility.Collapsed || window.SearchHint.Visibility != Visibility.Visible)
                            throw new Exception("Manager filter leaked into the Quick Connect search controls.");
                        Console.WriteLine("PASS manager header alignment in nested and compact views, independent search controls.");
                        int VisibleCount() => tree.Items.Cast<ServerTreeNode>().Sum(x => x.Count);
                        if (!tree.Items.OfType<ServerTreeNode>().Any(t => t.IsExpanded) || VisibleCount() != 1 || grid.IsVisible)
                            throw new Exception("Search did not expand the single matching folder.");
                        window.ManagerSearch.Clear();
                        dialog.UpdateLayout();
                        if (tree.Items.OfType<ServerTreeNode>().Any(t => t.IsExpanded)) throw new Exception("Search did not collapse folders on clearing.");
                        var folder = tree.Items.Cast<ServerTreeNode>().First(t => t.IsGroup && t.Count > 0);
                        var parent = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(folder);
                        parent.IsSelected = true;
                        if (tree.SelectedItem is not ServerTreeNode { IsGroup: true } || grid.IsVisible) throw new Exception("Group selection changed the home view.");
                        parent.IsExpanded = true;
                        dialog.UpdateLayout();
                        ((TreeViewItem)parent.ItemContainerGenerator.ContainerFromIndex(0)).IsSelected = true;
                        if (tree.SelectedItem is not ServerTreeNode { Server: not null } || grid.IsVisible) throw new Exception("Failed to select a host.");
                        window.ProtocolFilter.SelectedIndex = 2;
                        if (VisibleCount() != 6) throw new Exception("RDP filter failed.");
                        window.SelectAllVisible();
                        if (tree.Items.Cast<ServerTreeNode>().Any(n => n.IsGroup && n.IsMarked) ||
                            !Equals(window.MenuRemove.Header, Ui.F($"删除选中的 {6} 项…")) ||
                            !Equals(window.MenuConnect.Header, Ui.F($"打开选中的 {6} 条连接")))
                            throw new Exception("Filtered selection includes groups or misses matched desktops.");
                        Console.WriteLine("PASS filtered select-all excludes ancestor groups and hidden servers.");
                        window.ProtocolFilter.SelectedIndex = 1;
                        if (VisibleCount() != 19) throw new Exception("SSH filter failed.");
                        window.ShowDeleted.IsChecked = true;
                        window.ShowDeleted.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent, window.ShowDeleted));
                        if (VisibleCount() != 20 || !tree.Items.Cast<ServerTreeNode>().Last().IsDeleted) throw new Exception("Missing deleted host.");
                        dialog.UpdateLayout();
                        ((TreeViewItem)tree.ItemContainerGenerator.ContainerFromIndex(tree.Items.Count - 1)).IsSelected = true;
                        if (!window.MenuRestore.IsEnabled || window.MenuConnect.IsEnabled) throw new Exception("Removed host actions invalid.");
                        window.MenuRestore.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, window.MenuRestore));
                        if (store.Load().DeletedServers.Count != 0 || store.Load().Servers.Count != 26) throw new Exception("Restore failed.");
                        window.CloseOnConnect.IsChecked = false;
                        window.CloseOnConnect.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent, window.CloseOnConnect));
                        Click(window, "AllServers");
                        if (grid.Items.Count != 0 || grid.IsVisible || VisibleCount() != 26) throw new Exception("Reset leaked hosts into the home list.");
                        CheckRangeRemoval(window, tree, store);
                        Click(window, "ExpandButton");
                    }
                    finally { dialog.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Click(window, "FolderManager");
                await (await manage);
                var reopened = app.Dispatcher.InvokeAsync(() =>
                {
                    var dialog = app.Windows.OfType<Window>().Single(w => w.Owner == window && w.IsVisible);
                    try
                    {
                        if (tree.Items.OfType<ServerTreeNode>().Any(n => n.IsExpanded) || grid.IsVisible || window.CloseOnConnect.IsChecked != false)
                            throw new Exception("Reopened manager did not reset.");
                    }
                    finally { dialog.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Click(window, "FolderManager");
                await reopened;
                void ToggleSidebar() => typeof(MainWindow).GetMethod("ToggleSidebar", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
                ToggleSidebar();
                if (window.Sidebar.IsVisible) throw new InvalidOperationException("Sidebar did not collapse.");
                ToggleSidebar();
                await Task.Delay(120);
                if (grid.Items.Count != 0 || grid.IsVisible) throw new InvalidOperationException("Home displayed saved connections.");
                Console.WriteLine("PASS folded groups, single tree, protocol filters, restore deleted host, saved close behavior, search/clear and sidebar toggle.");
                Capture(window, Path.Combine(destination, "workspace.png"));
                Click(window, "ToolsButton");
                await Task.Delay(140);
                if (!window.ToolsPopup.IsOpen || !window.ToolSurface.IsVisible || window.ToolSessions.Items.Count != 0)
                    throw new Exception("Tools popup was not visible over the workspace.");
                CaptureElement(window.ToolSurface, Path.Combine(destination, "toolbox-125.png"));
                window.ToolsPopup.IsOpen = false;
                await CheckImportCenter(window, data, destination);
                var dialogCheck = app.Dispatcher.InvokeAsync(() =>
                {
                    var editor = app.Windows.OfType<Window>().Single(candidate => candidate.Owner == window && candidate.IsVisible);
                    try
                    {
                        Capture(editor, Path.Combine(destination, "connection-editor.png"));
                        var form = (ServerEditor)editor;
                        if (form.Group.Items.Count != 5 || !form.Password.IsVisible || form.KeyRow.IsEnabled || form.Exec.IsChecked != true)
                            throw new InvalidOperationException("SSH general controls incomplete.");
                        form.Protocol.SelectedIndex = 1;
                        editor.UpdateLayout();
                        if (form.Auth.IsVisible || form.Password.IsVisible || form.Port.Text != "3389") throw new InvalidOperationException("RDP toggle failed.");
                        Capture(editor, Path.Combine(destination, "rdp.png"));
                        form.Protocol.SelectedIndex = 0;
                        if (form.Port.Text != "22") throw new InvalidOperationException("SSH port failed to reset.");
                        form.Auth.SelectedIndex = 1;
                        editor.UpdateLayout();
                        if (!form.Browse.IsVisible || !form.Browse.IsEnabled || form.Password.IsVisible)
                            throw new InvalidOperationException("Private key selection was not displayed.");
                        form.Categories.SelectedIndex = 1;
                        editor.UpdateLayout();
                        if (!form.EncodingName.IsVisible) throw new Exception($"Terminal page failed. index={form.Categories.SelectedIndex}, page={form.Terminal.Visibility}");
                        form.Categories.SelectedIndex = 2;
                        form.ProxyFields.Children.OfType<ComboBox>().Single().SelectedIndex = (int)RouteKind.Vless;
                        editor.UpdateLayout();
                        if (!Visuals<PasswordBox>(form.ProxyFields).Any(x => x.IsVisible)) throw new Exception("VLESS input missing.");
                        Capture(editor, Path.Combine(destination, "connection-proxy.png"));
                        form.Categories.SelectedIndex = 3;
                        editor.UpdateLayout();
                        if (!form.TunnelFields.IsVisible || !form.TunnelFields.Children.OfType<ListBox>().Any()) throw new Exception("Tunnel page missing.");
                    }
                    finally { editor.DialogResult = false; }
                }, DispatcherPriority.ApplicationIdle);
                Click(window, "NewConnection");
                await dialogCheck;
                if (grid.Items.Count != 0 || store.Load().Servers.Count != 26) throw new InvalidOperationException("Cancelling the editor changed saved connections.");
                Console.WriteLine("PASS opening and cancelling the connection editor.");
                window.Width = 850;
                window.Height = 605;
                await Task.Delay(120);
                Capture(window, Path.Combine(destination, "workspace-compact.png"));
                Console.WriteLine("PASS isolated workspace layout at both sizes.");

                var welcome = (Grid)window.FindName("WelcomePanel");
                var create = typeof(MainWindow).GetMethod("CreateSession", BindingFlags.Instance | BindingFlags.NonPublic)!;
                ToggleSidebar();
                pane = (SessionPane)create.Invoke(window, [host])!;
                window.UpdateLayout();
                var createFolder = new ShortcutChord(0x4E, ModifierKeys.Control | ModifierKeys.Shift);
                if (!MainWindow.IsFileShortcut(createFolder, pane.FileGrid) || MainWindow.IsFileShortcut(createFolder, pane.TerminalWeb) ||
                    !MainWindow.IsFileShortcut(new ShortcutChord(0x46, ModifierKeys.Control), pane.RemoteLocation))
                    throw new Exception("Incorrect file view shortcut scope.");
                Console.WriteLine("PASS Ctrl+Shift+N reserved for the file grid only, Ctrl+F scoped to the SFTP area.");
                if (!window.Sidebar.IsVisible || window.ManagerTab.IsVisible || window.HomeFooter.IsVisible)
                    throw new Exception("Session view did not open the full-height sidebar or clear the home chrome.");
                secondPane = (SessionPane)create.Invoke(window, [store.Load().Servers[1]])!;
                var tabList = (ListBox)window.FindName("SessionTabs");
                tabList.SelectedIndex = 1;
                if (pane.Visibility != Visibility.Hidden || !secondPane.IsVisible)
                    throw new InvalidOperationException("The second tab was not selected independently.");
                tabList.SelectedIndex = 0;
                if (!pane.IsVisible || secondPane.Visibility != Visibility.Hidden)
                    throw new InvalidOperationException("The first tab was not restored.");
                Click(window, "ManagerTab");
                if (!welcome.IsVisible || pane.IsVisible || secondPane.IsVisible) throw new InvalidOperationException("Manager tab did not preserve sessions.");
                tabList.SelectedIndex = 0;
                await Task.Delay(110);
                if (!pane.IsVisible || welcome.IsVisible) throw new InvalidOperationException("Restoring the tab after the manager failed.");
                Click(pane, "ToggleFileButton");
                await Task.Delay(80);
                if (((Grid)pane.FindName("FileArea")).IsVisible) throw new InvalidOperationException("Files pane did not collapse.");
                Click(pane, "ToggleFileButton");
                await Task.Delay(90);
                var filesPanel = (Grid)pane.FindName("FileArea");
                if (!filesPanel.IsVisible || filesPanel.ActualHeight < 115)
                    throw new InvalidOperationException($"Files pane did not reopen. Visibility={filesPanel.Visibility}, height={filesPanel.ActualHeight}, tab={tabList.SelectedIndex}.");
                Console.WriteLine("PASS independent tab switching, manager navigation and SFTP pane resizing.");
                window.Width = 1240;
                window.Height = 790;
                await Task.Delay(100);
                var initialize = typeof(SessionPane).GetMethod("InitializeTerminalAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                await ((Task)initialize.Invoke(pane, null)!).WaitAsync(TimeSpan.FromSeconds(22));
                var view = (WebView2)pane.FindName("TerminalWeb");
                view.Visibility = Visibility.Visible;
                ((TextBlock)pane.FindName("TerminalMessage")).Visibility = Visibility.Collapsed;
                await Task.Delay(100);
                var before = await view.ExecuteScriptAsync("document.querySelector('.xterm') !== null");
                if (before != "true") throw new InvalidOperationException("Local terminal is missing.");
                var display = "\u001b[1;32mubuntu@app-sg\u001b[0m:\u001b[1;34m~\u001b[0m$ pwd\r\n/home/ubuntu\r\n" +
                    "\u001b[1;32mubuntu@app-sg\u001b[0m:\u001b[1;34m~\u001b[0m$ ls -1\r\n" +
                    "\u001b[1;34mdeploy\u001b[0m\r\nnginx.conf\r\n备份说明.txt\r\n\r\n" +
                    "\u001b[1;32mubuntu@app-sg\u001b[0m:\u001b[1;34m~\u001b[0m$ ";
                var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(display));
                view.CoreWebView2.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(new { type = "output", data = payload }));
                await Task.Delay(180);
                var seen = await view.ExecuteScriptAsync("Array.from({length: terminal.buffer.active.length}, (_, i) => terminal.buffer.active.getLine(i)?.translateToString(true) ?? '').some(line => line === '备份说明.txt')");
                if (seen != "true") throw new InvalidOperationException("Terminal data did not render.");
                if (await view.ExecuteScriptAsync("""
                    (() => {
                        const palette = terminal.options.theme;
                        const keys = ['background','foreground','cursor','selectionBackground',
                            'black','red','green','yellow','blue','magenta','cyan','white',
                            'brightBlack','brightRed','brightGreen','brightYellow','brightBlue','brightMagenta','brightCyan','brightWhite'];
                        const expected = ['#0e1011','#7c8fa4','#708284','#163c61',
                            '#002831','#e63853','#5eb83c','#a57706','#359ddf','#d75cff','#4b73a2','#dcdcdc',
                            '#001e27','#e1003f','#1d9000','#cd9409','#006fc0','#a200da','#005794','#e2e2e2'];
                        return getComputedStyle(document.body).backgroundColor === 'rgb(14, 16, 17)'
                            && terminal.options.minimumContrastRatio === 1 && keys.every((k,i) => palette[k] === expected[i]);
                    })()
                    """) != "true")
                    throw new InvalidOperationException("Classic terminal palette does not match the FirefoxDev reference.");
                Console.WriteLine("PASS classic terminal background, text, cursor, selection and 16 ANSI colors in WebView2.");
                var setState = typeof(SessionPane).GetMethod("SetState", BindingFlags.Instance | BindingFlags.NonPublic)!;
                setState.Invoke(pane, ["已连接", true]);
                if (!((TextBlock)window.FindName("AppStatus")).Text.EndsWith("已连接", StringComparison.Ordinal))
                    throw new InvalidOperationException("The footer does not reflect the selected session.");
                ((Panel)pane.FindName("FileToolbar")).IsEnabled = true;
                ((TextBox)pane.FindName("RemoteLocation")).Text = "/home/ubuntu";
                ((DataGrid)pane.FindName("FileGrid")).ItemsSource = new[]
                {
                    new SessionPane.FileRow(new RemoteEntry("deploy", "/home/ubuntu/deploy", true, false, 0, DateTime.UtcNow, "drwxr-xr-x", "1000 / 1000")),
                    new SessionPane.FileRow(new RemoteEntry("备份说明.txt", "/home/ubuntu/备份说明.txt", false, false, 1852, DateTime.UtcNow, "-rw-r--r--", "1000 / 1000")),
                    new SessionPane.FileRow(new RemoteEntry("nginx.conf", "/home/ubuntu/nginx.conf", false, false, 4200, DateTime.UtcNow, "-rw-r--r--", "1000 / 1000"))
                };
                typeof(SessionPane).GetMethod("SyncDirectoryTree",BindingFlags.Instance|BindingFlags.NonPublic)!
                    .Invoke(pane, ["/home/ubuntu", pane.FileGrid.Items.Cast<SessionPane.FileRow>().Select(x=>x.Entry).ToArray()]);
                ((TextBlock)pane.FindName("FileStatus")).Text = "3 个项目";
                await Task.Delay(120);
                if (!pane.FileToolbar.IsVisible || !pane.RemoteLocation.IsVisible || !pane.RemoteTree.IsVisible) throw new Exception("SFTP toolbar or directory tree is missing.");
                var overview = window.Sidebar;
                void SampleSidebar()
                {
                    overview.More.IsEnabled = overview.ProcessButton.IsEnabled = true;
                    for (var j = 0; j < 97; j++)
                    {
                        overview.RenderSnapshot(new SystemSnapshot(DateTime.UtcNow.AddSeconds(j*3), 5000 + 100*j, 2500 + 78*j, 17179869184,
                            10307921510, 214748364800, 70752706560, (long)(5000000L + 792481L*j + 280000 * Math.Sin(j * 1.2) + 345600*Math.Cos(j*.59)),
                            (long)(500000L + 208870L*j + 69917*Math.Cos(j)), [
                                new(36, 135.2, 11.6, "", "nginx"), new(49, 45.6, 7.1, "", "postgres"), new(42, 20.5, 1.7, "", "redis-server"),
                                new(112, 11.5, 0.3, "", "sshd"), new(129, .3, 1.2, "", "systemd"), new(232, .1, .1, "", "bash")],
                            497666, "0.32  0.23  0.18", 2147483648, 2147483648,
                            [new("/run", 3271557120, 3085221888), new("/sys/firmware/efi/efivars", 524288, 375808),
                             new("/", 214748364800, 144004583424),new("/dev/shm", 8589934592, 8589934592),new("/run/lock",5242880,5242880),
                             new("/boot", 1073741824, 750780416),new("/boot/efi",535822336,529530880),new("/run/user/1000",3271557120,3271557120),
                             new("/srv/data", 536870912000, 328907436032),new("/srv/backup", 1099511627776, 782336773120)],
                            [new("ens3", (long)(5500000L + 780120L*j + 270000*Math.Sin(j*2.21) + (j % 13 == 3 ? 1800000 : 0)),
                            (long)(800000L + 80480L*j + 39800*Math.Cos(j*.7)))]), 92 + Math.Sin(j*2.67)*9 + Math.Cos(j*.27)*5);
                    }
                }
                SampleSidebar();
                await Task.Delay(80);
                await CaptureSession(window, view, Path.Combine(destination, "session-workspace.png"));
                await CaptureSession(window, view, Path.Combine(destination, "session-workspace-125.png"));
                window.Width = 850;
                window.Height = 605;
                await Task.Delay(220);
                await CaptureSession(window, view, Path.Combine(destination, "session-compact.png"));
                window.Width = 1370;
                window.Height = 838;
                await Task.Delay(80);
                var binding = BindingFlags.Instance | BindingFlags.NonPublic;
                var local = (LocalTools)typeof(MainWindow).GetField("tools", binding)!.GetValue(window)!;
                await CheckOptions(window, local, data, destination, view);
                local.Remember("ls -l /var/log");
                local.Remember(" hidden");
                local.SetSnippet(new SavedCommand("磁盘空间", "df -h"));
                local.SetAppearance(new TerminalAppearance(Size: 17, Theme: 1));
                await Task.Delay(140);
                if (await view.ExecuteScriptAsync("terminal.options.theme.background === '#faf6eb' && terminal.options.fontSize===17") != "true")
                    throw new Exception("Appearance did not refresh.");
                var reloaded = new LocalTools(data);
                if (reloaded.Snippets.Count != 1 || reloaded.History.Count != 1 || reloaded.Appearance.Size != 17 ||
                    Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(data, "local-tools.dpapi"))).Contains("ls -l"))
                    throw new Exception("Local encrypted preferences failed to persist.");
                if (!pane.CommandBar.IsVisible) throw new Exception("Floating input was not visible.");
                Click(pane, "CommandToggle");
                if (pane.CommandBar.IsVisible) throw new Exception("Input did not hide.");
                Click(pane, "CommandToggle");
                var command = (TextBox)pane.FindName("CommandInput");
                command.Text = "ls -l /va";
                typeof(SessionPane).GetMethod("CompleteCommand", binding)!.Invoke(pane, null);
                if (command.Text != "ls -l /var/log") throw new InvalidOperationException("Tab completion failed.");
                command.Text = "unsent command";
                pane.BrowseHistory(false);
                if (command.Text != "unsent command") throw new Exception("Down erased a draft.");
                pane.BrowseHistory(true);
                if (command.Text != reloaded.History[0]) throw new Exception("Up did not load history.");
                pane.BrowseHistory(false);
                if (command.Text != "unsent command") throw new Exception("Down did not restore draft.");
                pane.BrowseHistory(true);
                command.Text = "edited history";
                pane.BrowseHistory(false);
                if (command.Text != "edited history") throw new Exception("Down erased an edit.");
                bool RouteCommandKey(Key key, RoutedEvent route, bool handled = false)
                {
                    var stroke = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(command)!, Environment.TickCount, key)
                        { RoutedEvent = route, Handled = handled };
                    command.RaiseEvent(stroke);
                    return stroke.Handled;
                }
                // Mouse capture is not guaranteed on an isolated desktop. Observe the menu's own WPF event.
                var openedMenu = new WeakReference<ContextMenu>(null!);
                EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(
                    (source, _) => openedMenu.SetTarget((ContextMenu)source)), true);
                command.Focus();
                if (!RouteCommandKey(Key.LeftAlt, Keyboard.PreviewKeyDownEvent)) throw new Exception("Alt tap not armed.");
                RouteCommandKey(Key.Enter, Keyboard.PreviewKeyDownEvent, handled: true);
                if (RouteCommandKey(Key.LeftAlt, Keyboard.PreviewKeyUpEvent)) throw new Exception("Alt chord opened history.");
                RouteCommandKey(Key.LeftAlt, Keyboard.PreviewKeyDownEvent);
                if (!RouteCommandKey(Key.LeftAlt, Keyboard.PreviewKeyUpEvent)) throw new Exception("Standalone Alt did not open history.");
                await Task.Delay(80);
                if (!openedMenu.TryGetTarget(out var historyMenu) || historyMenu.PlacementTarget != pane.HistoryButton)
                    throw new Exception("History menu not displayed.");
                historyMenu.IsOpen = false;
                Console.WriteLine("PASS command input Alt release opens history only on a standalone tap, not after a parent shortcut.");
                Console.WriteLine("PASS command history preserves unsent drafts, Down outside history, and edits to recalled commands.");
                local.SetAppearance(new TerminalAppearance(Image: Path.Combine(destination, "first-run.png")));
                await Task.Delay(180);
                if (await view.ExecuteScriptAsync("document.body.style.backgroundImage.startsWith('url(') && terminal.options.theme.background === '#00000000'") != "true")
                    throw new Exception("Local background is not rendering.");
                local.SetAppearance(new TerminalAppearance());
                var follow = (MenuItem)typeof(SessionPane).GetField("FollowPath", binding | BindingFlags.Public)!.GetValue(pane)!;
                follow.IsChecked = true;
                var osc = Convert.ToBase64String(Encoding.UTF8.GetBytes("\u001b]7;file://ssh-workbench.local/home/ubuntu/My Files\u0007"));
                view.CoreWebView2.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(new { type = "output", data = osc }));
                await Task.Delay(250);
                if ((string?)typeof(SessionPane).GetField("pendingDirectory", binding)!.GetValue(pane) != "/home/ubuntu/My Files")
                    throw new Exception("OSC 7 path did not reach the file pane.");
                follow.IsChecked = false;
                Console.WriteLine("PASS encrypted history, favorite commands, Tab completion, live theme and OSC 7 path events.");
                void SwitchLayout(string mode) => typeof(MainWindow).GetMethod("LayoutClicked", binding)!.Invoke(window, [new MenuItem { Tag = mode }, new RoutedEventArgs()]);
                int count = 0;
                var imported = new LegacyCommandSet([new("fs:1", "常用运维", [
                    new("1", "查看磁盘", "df -h\nlsblk", true), new("2", "内存状态", "free -h", true), new("3", "系统负载", "uptime", true),
                    new("4", "服务状态", "systemctl status nginx", true), new("5", "查看日志", "journalctl -n 20", true),
                    new("6", "系统信息", "uname -a", true),new("7", "当前目录", "pwd", false),new("8", "系统信息", "uname -r", true)])],
                    "fs:1", 257, 328, 0, true);
                foreach (var label in new[] { "服务管理", "日志", "备份", "主机信息", "网站", "应用", "容器", "监控", "缓存", "计划任务", "文件", "Nginx", "Docker", "Redis", "Python", "Node", "构建", "网络", "测试环境", "生产环境", "消息队列", "镜像", "数据库", "开发工具", "存储", "磁盘", "负载", "系统时间", "依赖管理", "Ubuntu", "Debian", "Rocky", "网站状态", "发布检查", "远程目录", "证书", "云主机", "自定义", "进程管理", "扩展", "归档" })
                    imported.Groups.Add(new("fs:sample" + imported.Groups.Count, label, []));
                foreach (var label in new[] { "内核版本", "平台架构", "时间与时区", "磁盘挂载点", "查看 CPU", "文件大小", "工作目录", "查看日期", "发行版本", "系统启动时间", "服务日志", "运行用户", "目录详情", "构建信息" })
                    imported.Groups[0].Items.Add(new("test-" + label, label, "echo " + label, true));
                var merged = local.Merge(imported);
                if (merged.Added != imported.Count || local.Merge(imported).Added != 0 || new LocalTools(data).Snippets.Count != imported.Count+1) throw new Exception("Grouped command merge failed.");
                Click(pane, "MainCommands");
                await Task.Delay(150);
                var commands = (CommandPanel)pane.FindName("QuickCommands");
                if (!commands.IsVisible || commands.Entries.Items.Count != imported.Count || commands.Groups.Items.Count != 43) throw new Exception("Command groups not displayed.");
                CheckCommandMenu(window, data, destination);
                commands.Search.Text = "系统信息";
                if (commands.Entries.Items.Count != 2) throw new Exception("Same-name shortcuts must coexist.");
                commands.Search.Clear();
                commands.Entries.SelectedIndex = 0;
                commands.Insert.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, commands.Insert));
                if (command.Text.ReplaceLineEndings("\n") != "df -h\nlsblk") throw new Exception("Multiline insertion failed.");
                await Task.Delay(150);
                if (commands.LeftTarget.SelectedIndex != 0 || commands.RightTarget.SelectedIndex != 0) throw new Exception("Send scope is not local by default.");
                command.Clear();
                commands.Entries.SelectedIndex = -1;
                window.Width = 2056;
                window.Height = 1119;
                var extras = new List<SessionPane>();
                foreach (var name in new[] { "APP-SG01", "DB-TEST", "WEB-01", "BUILD-02" })
                    extras.Add((SessionPane)create.Invoke(window, [host with { Name = name }])!);
                void Detail(bool processes) => window.OpenDetails(pane, processes, () =>
                    new MonitorPanel("演示主机", ReadSample, (_, _) => throw new Exception("Unexpected process action."), CancellationToken.None) { ProcessesOnly = processes });
                Detail(true);
                Detail(false);
                Detail(false);
                if (tabList.Items.Count != 8 || pane.IsVisible) throw new Exception("Monitor tabs not deduplicated.");
                tabList.SelectedIndex = 0;
                SampleSidebar();
                view.CoreWebView2.PostWebMessageAsJson("{\"type\":\"reset\"}");
                var prompt = Convert.ToBase64String(Encoding.UTF8.GetBytes("连接主机...\r\n连接主机成功\r\nubuntu@app-sg01:~$ "));
                view.CoreWebView2.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(new { type = "output", data = prompt }));
                await Task.Delay(320);
                if (Math.Abs(pane.FilePaneRow.ActualHeight - 328) > 2) throw new Exception("Dock lost its configured height after a constrained resize.");
                if (commands.Groups.ActualHeight < 45 || !commands.Editor.IsVisible) throw new Exception("Command layout did not wrap or editor was lost.");
                await CaptureSession(window, view, Path.Combine(destination, "commands.png"));
                await CaptureSession(window, view, Path.Combine(destination, "commands-125.png"));
                while (tabList.Items.Count > 2)
                {
                    var close = new Button { Tag = tabList.Items[tabList.Items.Count - 1] };
                    typeof(MainWindow).GetMethod("CloseSessionClicked", binding)!.Invoke(window, [close, new RoutedEventArgs()]);
                }
                window.Width = 1370;
                window.Height = 838;
                await Task.Delay(180);
                await CaptureSession(window, view, Path.Combine(destination, "commands-laptop.png"));
                Console.WriteLine("PASS 43 wrapped command groups, split editor, eight numbered tabs, deduplicated process/system tabs and session restoration.");
                commands.Entries.SelectedIndex = 6;
                commands.Insert.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, commands.Insert));
                if (((CheckBox)pane.FindName("AppendCr")).IsChecked != false) throw new Exception("Missing append_cr.");
                Click(pane, "FilesMode");
                Console.WriteLine("PASS grouped commands, same-name entries, multi-line manual insert, no execution on selection or import, append_cr and duplicate import.");
                SwitchLayout("columns");
                await Task.Delay(150);
                if (!secondPane.IsVisible || Math.Abs(secondPane.ActualWidth - pane.ActualWidth) > 3) throw new Exception("Column split failed.");
                await ((Task)initialize.Invoke(secondPane, null)!).WaitAsync(TimeSpan.FromSeconds(15));
                var secondView = (WebView2)secondPane.FindName("TerminalWeb");
                secondView.Visibility = Visibility.Visible;
                ((TextBlock)secondPane.FindName("TerminalMessage")).Visibility = Visibility.Collapsed;
                setState.Invoke(secondPane, ["已连接", true]);
                secondView.CoreWebView2.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(new { type = "output",
                    data = Convert.ToBase64String(Encoding.UTF8.GetBytes("\u001b[1;32mbuild@node\u001b[0m:~$ pwd\r\n/home/build\r\n\u001b[1;32mbuild@node\u001b[0m:~$ ")) }));
                ((TextBox)secondPane.FindName("RemoteLocation")).Text = "/home/build";
                ((TextBlock)secondPane.FindName("FileStatus")).Text = "0 个项目";
                await Task.Delay(240);
                await CaptureSession(window, view, Path.Combine(destination, "split.png"), secondView);
                SwitchLayout("rows");
                await Task.Delay(160);
                if (Math.Abs(secondPane.ActualHeight - pane.ActualHeight) > 3) throw new Exception("Row split failed.");
                window.Height = 545;
                await Task.Delay(100);
                if (filesPanel.IsVisible) throw new Exception("Compact split did not reclaim vertical space.");
                window.Height = 838;
                await Task.Delay(120);
                if (!filesPanel.IsVisible) throw new Exception("File area did not return after compact split.");
                SwitchLayout("single");
                SwitchLayout("detach");
                await Task.Delay(180);
                var detached = app.Windows.OfType<Window>().Single(x => x.Content == pane);
                if (tabList.Items.Count != 1) throw new Exception("Detach failed.");
                detached.Close();
                await Task.Delay(210);
                if (tabList.Items.Count != 2 || !pane.IsVisible || await view.ExecuteScriptAsync("!!terminal.element") != "true")
                    throw new Exception("Reattach failed.");
                Console.WriteLine("PASS left/right, top/bottom, detached window, WebView2 and reattached session.");
                Click(pane, "QueueButton");
                await Task.Delay(140);
                var transferWindow = app.Windows.OfType<TransferQueueWindow>().Single();
                var jobs = (TransferQueue)typeof(SessionPane).GetField("transfers", binding)!.GetValue(pane)!;
                var plan = new TransferPlan(Guid.NewGuid(), true, @"D:\Example\app-config.yml", "/home/ubuntu/app-config.yml", false, 524288, 1234, null, null);
                string journalPath;
                using (var first = new TransferJournal(data, host))
                {
                    var saved = first.Save(plan);
                    journalPath = saved.Journal;
                    using var second = new TransferJournal(data, host);
                    if (second.Restore(out int errors).Count != 0 || errors != 0 || Encoding.UTF8.GetString(File.ReadAllBytes(saved.Journal)).Contains("app-config.yml"))
                        throw new Exception("Queue lease or encryption failed.");
                }
                using (var journal = new TransferJournal(data, host))
                {
                    var recovered = journal.Restore(out int errors).Single();
                    if (errors != 0 || recovered.State != TransferState.Paused || recovered.Plan != plan)
                        throw new Exception("Restart recovery failed.");
                    jobs.Rows.Add(recovered);
                    var next = new TransferItem(plan with { Id = Guid.NewGuid(), Upload = false, Local = @"D:\Example\backup.tar.gz", Remote = "/home/ubuntu/backup.tar.gz", Size = 87990272 }, "", 2);
                    next.Update(TransferState.Running);
                    next.Report(53024000);
                    jobs.Rows.Add(next);
                    ((DataGrid)transferWindow.FindName("Rows")).SelectedIndex = 0;
                    transferWindow.UpdateLayout();
                    journal.Forget(recovered);
                }
                if (File.Exists(journalPath)) throw new Exception("Completed journal is still present.");
                Console.WriteLine("PASS local encrypted transfer recovery, per-tab lease and completed job cleanup.");
                await Task.Delay(120);
                Capture(transferWindow, Path.Combine(destination, "queue.png"));
                transferWindow.Close();
                var settings = RemoteDesktop.Configuration(host with { Protocol = ProtocolKind.Rdp, Port = 3397 });
                if (!settings.Contains("full address:s:192.0.2.12:3397") || !settings.Contains("server port:i:3397") ||
                    !settings.Contains("prompt for credentials:i:0") || !settings.Contains("authentication level:i:2") ||
                    !settings.Contains("username:s:ubuntu") || settings.Contains("password", StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Custom RDP configuration failed.");
                var rdpLaunch = RemoteDesktop.LaunchConfiguration("fixture path.rdp");
                if (!rdpLaunch.ArgumentList.SequenceEqual(new[] { "fixture path.rdp" }) ||
                    !rdpLaunch.FileName.Equals(Path.Combine(Environment.SystemDirectory, "mstsc.exe"), StringComparison.OrdinalIgnoreCase))
                    throw new Exception("RDP command line overrides saved credentials.");
                Task<SystemSnapshot> ReadSample(CancellationToken token)
                {
                    count++;
                    return Task.FromResult(new SystemSnapshot(new DateTime(2026, 12, 11, 10, 26, count * 3, DateTimeKind.Utc),
                        3000 + count*100, 1400 + count*84, 16777216L*1024, 10695475200, 214748364800, 62884901888, 40000000+count*567834L, 14000000+count*287341L,
                        [new(230, 7.6, 10.2, "Fri Dec 11 03:20:01 2026", "sample service"), new(841, 2.4, 0.9, "Fri Dec 11 02:15:01 2026", "nginx"),
                        new(512, 1.8, 4.5, "Wed Dec 9 05:02:01 2026", "postgres"), new(1, 0, 0.1, "Wed Dec 9 05:02:01 2026", "init")]));
                }
                var monitor = new MonitorPanel("演示主机", ReadSample, (_, _) => throw new Exception("Unexpected process action."), CancellationToken.None);
                var hostWindow = new Window { Content = monitor, Width = 860, Height = 570, Owner = window };
                hostWindow.Show();
                await Task.Delay(90);
                await (Task)typeof(MonitorPanel).GetMethod("RefreshAsync", binding)!.Invoke(monitor, null)!;
                var ps = (DataGrid)monitor.FindName("Processes");
                ps.SelectedIndex = 1;
                await Task.Delay(100);
                if (ps.Items.Count != 4 || ((TextBlock)monitor.FindName("Cpu")).Text != "16%") throw new Exception("CPU delta error.");
                Capture(hostWindow, Path.Combine(destination, "monitor.png"));
                ((TextBox)monitor.FindName("Filter")).Text = "init";
                ps.SelectedIndex = 0;
                if (ps.Items.Count != 1 || ((Button)monitor.FindName("Terminate")).IsEnabled) throw new Exception("Process filter or system process guard failed.");
                hostWindow.Close();
                monitor.Dispose();
                var template = new RemoteDocument("/home/ubuntu/app-config.yml", "server:\n  name: stage\n  port: 8080\n", "", new UTF8Encoding(false), 0, "\n");
                var edit = new RemoteEditorWindow("演示主机", (doc, value, _) => Task.FromResult(doc with { Text = value }), template, CancellationToken.None) { Owner = window };
                edit.Show();
                await Task.Delay(80);
                if (edit.Editor.SyntaxHighlighting == null || !edit.Editor.ShowLineNumbers) throw new Exception("Missing YAML syntax or line numbers.");
                edit.Editor.AppendText("  locale: zh-CN\n");
                Click(edit, "OpenFind");
                edit.Needle.Text = "STAGE";
                Click(edit, "NextMatchButton");
                if (edit.Editor.SelectedText != "stage") throw new Exception("Editor search did not select the matched text.");
                Click(edit, "ShowReplace");
                edit.Needle.Text = "stage";
                edit.Replacement.Text = "production";
                Click(edit, "ReplaceOne");
                edit.Needle.Text = "  ";
                edit.Replacement.Text = "    ";
                Click(edit, "ReplaceEvery");
                if (!edit.Editor.Text.Contains("    name: production") || !edit.FindFeedback.Text.Contains("3 处"))
                    throw new Exception("Editor single or bulk replacement failed.");
                edit.Editor.Undo();
                if (!edit.Editor.Text.Contains("  name: production") || edit.Editor.Text.Contains("    name: production"))
                    throw new Exception("Bulk replace could not be undone.");
                Console.WriteLine("PASS editor find, case-insensitive selection, replace, replace all and undo before upload.");
                Click(edit, "Save");
                await Task.Delay(110);
                if (!edit.Uploaded) throw new Exception("Editor did not invoke the save action.");
                Capture(edit, Path.Combine(destination, "editor.png"));
                edit.Close();
                Console.WriteLine("PASS RDP custom port and native saved-credential configuration, CPU/traffic deltas, process filter, PID guard and remote editor UI.");
                CheckPortableFiles(data);
                CheckMasterDialog(data);
                CheckBackupDialog(window, data, destination);
                await CheckServerEditor(data, destination);
                CheckDesktopControl();
                await CheckVlessLibrary(data);
                await CheckVlessDetails(data, destination);
                await CheckOptionalMaster(window, data);
                if (Environment.GetEnvironmentVariable("WORKBENCH_CHECK_SSH") == "1")
                    await CheckConnectedView(window, data, destination, create, fixtureCredentials);
                setState.Invoke(secondPane, ["未连接", false]);
                setState.Invoke(pane, ["未连接", false]);
                Console.WriteLine("PASS isolated WPF layout at 1240x790 and 850x605; local WebView2 terminal rendered SSH byte output.");
                pane.Close();
                secondPane.Close();
                window.Close();
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Visual verification: {error.GetType().Name}: {error.Message}");
                Console.Error.WriteLine(error.StackTrace);
                if (pane is not null)
                    Console.Error.WriteLine($"Terminal stage: {typeof(SessionPane).GetField("terminalStage", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(pane)}");
                pane?.Close();
                secondPane?.Close();
                window.Close();
                app.Shutdown(1);
            }
        }, DispatcherPriority.ApplicationIdle);
        return app.Run();
    }

    private static async Task CheckWorkspaceMenu(MainWindow window, string destination)
    {
        static void Expect(ItemsControl control, params string[] items)
        {
            var labels = control.Items.OfType<MenuItem>().Select(m => m.Header as string);
            if (!labels.SequenceEqual(items)) throw new Exception("Unexpected main menu hierarchy.");
        }

        var menu = window.MainMenuButton.ContextMenu;
        Click(window, "MainMenuButton");
        try
        {
            await Task.Delay(100);
            if (!menu.IsOpen || menu.PlacementTarget != window.MainMenuButton)
                throw new Exception("Main menu did not open at its toolbar button.");
            Expect(menu, "连接管理器", "新建连接…", "密钥管理器…", "快捷命令…", "工作区", "会话工具", "视图", "选项…", "关于 ApexShell");
            Expect(window.SessionActions, "搜索全部终端…", "对比群发回显…", "多机文件同步…", "休眠空闲后台终端");
            Expect(window.WorkspaceActions, "保存当前工作现场", "恢复已保存的现场…", "恢复上次退出的现场…", "导入中心…", "导出配置…", "切换工作区…", "清空快速连接记录…");
            Expect(window.ViewActions, "新建窗口", "显示或隐藏侧栏", "终端外观…", "左右分屏", "上下分屏", "恢复单屏", "移到独立窗口");
            CaptureElement(menu, Path.Combine(destination, "main-menu-125.png"));
            foreach (var group in new[] { window.WorkspaceActions, window.SessionActions, window.ViewActions })
            {
                group.IsSubmenuOpen = true;
                await Task.Delay(100);
                if (!group.IsSubmenuOpen || group.Items.OfType<MenuItem>().Any(m => !m.IsVisible))
                    throw new Exception($"Submenu did not open: {group.Header}");
                group.IsSubmenuOpen = false;
            }
        }
        finally { menu.IsOpen = false; }
        Console.WriteLine("PASS main menu, nine top-level entries and all 24 actions reachable in at most two levels.");
    }

    private static void VerifyHeading(FrameworkElement root, string text)
    {
        var heading = FindHeading(root, text);
        var expected = (SolidColorBrush)root.FindResource("ForegroundBrush");
        if (heading?.Foreground is not SolidColorBrush actual || actual.Color != expected.Color)
            throw new InvalidOperationException($"The heading '{text}' has the wrong foreground.");
    }

    private static TextBlock? FindHeading(DependencyObject root, string text)
    {
        if (root is TextBlock { IsVisible: true } heading && heading.Text == text) return heading;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = FindHeading(VisualTreeHelper.GetChild(root, index), text);
            if (child is not null) return child;
        }
        return null;
    }

    private static void Click(FrameworkElement root, string name)
    {
        var button = (Button)root.FindName(name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }

    private static async Task CaptureSession(Window window, WebView2 browser, string path, WebView2? other = null)
    {
        // WebView2 is a separate native surface. Capture it at the bounds WPF allocated.
        using var pixels = new MemoryStream();
        await browser.CoreWebView2.CapturePreviewAsync(
            Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, pixels).WaitAsync(TimeSpan.FromSeconds(5));
        if (Path.GetFileName(path) == "session-workspace-125.png")
            File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(path)!, "terminal-preview.png"), pixels.ToArray());
        pixels.Position = 0;
        // Preserve the browser's sRGB samples when composing the WPF preview.
        var frame = BitmapFrame.Create(pixels, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var position = browser.TranslatePoint(new Point(), (FrameworkElement)window.Content);
        var layer = new DrawingVisual();
        using (var drawing = layer.RenderOpen())
            drawing.DrawImage(frame, new Rect(position, browser.RenderSize));
        if (other is not null)
        {
            using var image = new MemoryStream();
            await other.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, image);
            image.Position = 0;
            var next = BitmapFrame.Create(image, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            var pos = other.TranslatePoint(new Point(), (FrameworkElement)window.Content);
            using var draw = layer.RenderOpen();
            draw.DrawImage(frame, new Rect(position, browser.RenderSize));
            draw.DrawImage(next, new Rect(pos, other.RenderSize));
        }
        Capture(window, path, layer);
    }

    private static void Capture(Window window, string path, DrawingVisual? browser = null)
        => CaptureElement((FrameworkElement)window.Content, path, browser);

    private static void CaptureElement(FrameworkElement visual, string path, DrawingVisual? browser = null)
    {
        visual.UpdateLayout();
        SaveCapture(visual, visual.RenderSize, path, browser);
    }

    private static void CaptureWorkspaceManager(Window owner, Window dialog, string destination)
    {
        // Use the two WPF client origins, excluding native chrome and any other desktop content.
        var workspace = (FrameworkElement)owner.Content;
        var manager = (FrameworkElement)dialog.Content;
        var mainRect = new Rect(new Point(), workspace.RenderSize);
        var managerRect = new Rect(workspace.PointFromScreen(manager.PointToScreen(new Point())), manager.RenderSize);
        var outline = Rect.Inflate(managerRect, 1, 1);
        var bounds = Rect.Union(mainRect, outline);
        var composite = new DrawingVisual();
        using (var drawing = composite.RenderOpen())
        {
            drawing.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
            drawing.DrawRectangle(owner.Background, null, mainRect);
            drawing.DrawRectangle(ContentBrush(workspace), null, mainRect);
            drawing.DrawRectangle(new SolidColorBrush(Color.FromArgb(72, 0, 0, 0)), null, outline);
            drawing.DrawRectangle(dialog.Background, null, managerRect);
            drawing.DrawRectangle(ContentBrush(manager), null, managerRect);
            drawing.Pop();
        }
        SaveCapture(composite, bounds.Size, Path.Combine(destination, "workspace-manager.png"));
        SaveCapture(composite, bounds.Size, Path.Combine(destination, "workspace-manager-125.png"));

        static VisualBrush ContentBrush(FrameworkElement element) => new()
        {
            AutoLayoutContent = false,
            Visual = element,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(new Point(), element.RenderSize)
        };
    }

    private static void SaveCapture(Visual visual, Size size, string path, DrawingVisual? browser = null)
    {
        double scale = path.EndsWith("-125.png") ? 1.25 : 1;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        if (browser is not null) bitmap.Render(browser);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        png.Save(stream);
    }

    private static string DesktopName() => ObjectName(GetThreadDesktop(GetCurrentThreadId()));
    private static string ObjectName(IntPtr handle)
    {
        var buffer = new StringBuilder(256);
        return GetUserObjectInformation(handle, 2, buffer, buffer.Capacity * 2, out _)
            ? buffer.ToString() : "";
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDesktop(uint thread);

    [DllImport("user32.dll")]
    private static extern IntPtr GetProcessWindowStation();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder info, int length, out int needed);
}
