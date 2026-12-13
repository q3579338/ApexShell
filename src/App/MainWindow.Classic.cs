using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private Window? manager;
    private Window? managerWindow;
    private Window DialogOwner => manager ?? this;

    private void RecordVisit(ServerProfile profile)
    {
        try { tools.RecordVisit(profile.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { AppStatus.Text = Ui.T("访问时间未保存。") + ex.Message; }
    }

    private void SortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ConnectionGrid is not null) UpdateDirectory();
    }

    private void ClassicMenuClicked(object sender, RoutedEventArgs e)
    {
        var anchor = (Button)sender;
        anchor.ContextMenu.PlacementTarget = anchor;
        anchor.ContextMenu.Placement = PlacementMode.Bottom;
        anchor.ContextMenu.IsOpen = true;
    }

    private void LibraryClicked(object sender, RoutedEventArgs e)
    {
        if (SessionTabs.SelectedItem is SessionTab tab)
        {
            if (tab.Detail is not null)
            {
                if (Window.GetWindow(tab.Pane) is DetachedTabWindow window) window.Activate();
                else SessionTabs.SelectedItem = sessions.First(t => t.Pane == tab.Pane && t.Detail is null);
            }
            tab.Pane.ShowCommands();
            return;
        }
        var panel = new CommandPanel();
        panel.Bind(tools);
        var dialog = new Window
        {
            Title = Ui.T("快捷命令"), Icon = Icon, Background = Brushes.White, Owner = this, Width = 850, Height = 480,
            MinWidth = 565, MinHeight = 310, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel
        };
        dialog.Closed += (_, _) => panel.Unbind();
        dialog.ShowDialog();
    }

    private void OpenManagerClicked(object sender, RoutedEventArgs e)
    {
        if (manager is not null) { manager.Activate(); ManagerSearch.Focus(); return; }
        var popup = managerWindow ??= CreateManagerWindow();
        PositionManager(popup);
        ManagerSearch.Clear();
        ShowDeleted.IsChecked = false;
        ProtocolFilter.SelectedIndex = 0;
        CloseOnConnect.IsChecked = tools.Preferences.CloseOnConnect;
        ManagerStatus.Text = "";
        manager = popup;
        ResetMarks();
        if (ServerTree.SelectedItem is ServerTreeNode selected && FindRow(ServerTree, selected) is { } row) row.IsSelected = false;
        UpdateTree();
        if (directory != null) SetGroupsExpanded(directory.Roots, false);
        popup.Show();
        ManagerSearch.Focus();
    }

    private bool managerPositionPending;
    private Point managerOffset;

    private void QueueManagerPosition(object? sender, EventArgs args)
    {
        if (manager == null || managerPositionPending || WindowState == WindowState.Minimized) return;
        managerPositionPending = true;
        Dispatcher.InvokeAsync(() =>
        {
            managerPositionPending = false;
            if (!exiting && IsVisible && WindowState != WindowState.Minimized &&
                manager is { IsVisible: true } popup && FolderManager.IsVisible)
                PositionManager(popup);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ManagerLayoutChanged(object? sender, EventArgs args)
    {
        if (manager != null && FolderManager.IsVisible &&
            FolderManager.TranslatePoint(new Point(3, FolderManager.ActualHeight + 3), this) != managerOffset)
            QueueManagerPosition(sender, args);
    }

    private void PositionManager(Window popup)
    {
        managerOffset = FolderManager.TranslatePoint(new Point(3, FolderManager.ActualHeight + 3), this);
        var anchor = FolderManager.PointToScreen(new Point(3, FolderManager.ActualHeight + 3));
        var work = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)anchor.X, (int)anchor.Y)).WorkingArea;
        var fromPixels = PresentationSource.FromVisual(this)!.CompositionTarget!.TransformFromDevice;
        Point tl = fromPixels.Transform(new Point(work.Left, work.Top));
        Point br = fromPixels.Transform(new Point(work.Right, work.Bottom));
        Point at = fromPixels.Transform(anchor);
        popup.Width = Math.Min(668, br.X - tl.X);
        popup.Height = Math.Min(604, br.Y - tl.Y);
        popup.Left = Math.Clamp(at.X, tl.X, Math.Max(tl.X, br.X - popup.Width));
        popup.Top = Math.Clamp(at.Y, tl.Y, Math.Max(tl.Y, br.Y - popup.Height));
    }

    private Window CreateManagerWindow()
    {
        DirectoryBody.Children.Remove(ConnectionTreePanel);
        ConnectionTreePanel.Visibility = Visibility.Visible;
        var popup = new Window
        {
            Title = Ui.T("连接管理器"), Owner = this, Icon = Icon, MinWidth = 500, MinHeight = 300,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.Manual,
            Background = Brushes.White, ShowInTaskbar = false, Content = ConnectionTreePanel
        };
        LocationChanged += QueueManagerPosition;
        StateChanged += QueueManagerPosition;
        SizeChanged += QueueManagerPosition;
        DpiChanged += QueueManagerPosition;
        popup.IsVisibleChanged += (_, _) =>
        {
            FolderManager.LayoutUpdated -= ManagerLayoutChanged;
            if (!popup.IsVisible) return;
            FolderManager.LayoutUpdated += ManagerLayoutChanged;
            QueueManagerPosition(this, EventArgs.Empty);
        };
        popup.PreviewKeyDown += WindowKeyDown;
        popup.Closing += (_, args) =>
        {
            if (exiting) return;
            args.Cancel = true;
            manager = null;
            popup.Hide();
            UpdateTree();
        };
        return popup;
    }

    private void ManagerFilterChanged(object sender, RoutedEventArgs e)
    {
        if (manager is null) return;
        ManagerStatus.Text = "";
        UpdateTree();
    }

    private async void ManagerSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || directory is null || string.IsNullOrWhiteSpace(ManagerSearch.Text)) return;
        e.Handled = true;
        var rows = directory.Rows(null).Take(2).ToArray();
        if (rows.Length == 1) await OpenServerAsync(rows[0].Server);
        else if (rows.Length > 1) { ServerTree.Focus(); ManagerStatus.Text = Ui.T("请选择要打开的连接。"); }
    }

    private void CloseOnConnectChanged(object sender, RoutedEventArgs e)
    {
        try
        {
            tools.SetPreferences(tools.Preferences with { CloseOnConnect = CloseOnConnect.IsChecked == true });
            foreach (var peer in group.Windows) peer.CloseOnConnect.IsChecked = tools.Preferences.CloseOnConnect;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            CloseOnConnect.IsChecked = tools.Preferences.CloseOnConnect;
            ShowError(Ui.T("无法保存连接管理器选项"), ex);
        }
    }

    private void RestoreClicked(object sender, RoutedEventArgs e)
    {
        if (importing || markedNodes.Count == 0 || markedNodes.Any(n => !n.IsDeleted)) return;
        var next = workspace.Copy();
        int selected = markedNodes.Count;
        int restored = next.RestoreDeleted(
            markedNodes.Select(n => n.Server).OfType<ServerProfile>().Select(s => s.Id).ToHashSet(),
            markedNodes.Select(n => n.Group).OfType<ServerGroup>().Select(g => g.Id).ToHashSet());
        if (restored == 0) { ManagerStatus.Text = Ui.T("该连接或同名分组已经存在。"); return; }
        var result = Ui.F($"已恢复 {restored} 项。");
        if (restored != selected) result += Ui.F($"已有同名或重复记录，跳过 {selected - restored} 项。");
        Commit(next, result);
    }
}
