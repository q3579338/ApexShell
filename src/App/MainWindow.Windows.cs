using System.Windows;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    // One UI dispatcher and one set of workspace writers. Each window owns its tabs,
    // selections, file operations, command targets and connection manager.
    private sealed class WindowGroup
    {
        internal readonly List<MainWindow> Windows = [];
        internal MainWindow? ImportOwner;
        internal readonly SemaphoreSlim BatchStarts = new(MaxBatchStarts, MaxBatchStarts);
        internal bool Restoring;
        internal readonly List<(long Order, WorkWindow Window)> ClosingWindows = [];
        internal long LastWindowClose;
    }

    internal readonly record struct CommandTarget(SessionPane Pane, int WindowNumber, int Tab, bool Other);

    internal IEnumerable<CommandTarget> CommandSessions()
    {
        for (int number = 1; number <= group.Windows.Count; number++)
        {
            var window = group.Windows[number - 1];
            if (window.exiting) continue;
            foreach (var tab in window.sessions)
                if (tab.Detail is null) yield return new(tab.Pane, number, tab.Index, window != this);
            for (int i = 0; i < window.detached.Count; i++)
                if (window.detached[i].Detail is null) yield return new(window.detached[i].Pane, number, -(i + 1), window != this);
        }
    }

    private bool importing => group.ImportOwner != null;

    private bool ImportBusy()
    {
        if (!importing) return false;
        ManagerStatus.Text = AppStatus.Text = Ui.T("正在导入连接，请稍候。");
        return true;
    }

    private void RefreshSharedKeys()
    {
        foreach (var peer in group.Windows) peer.directory?.RefreshKeys(keyLibrary?.Entries);
    }

    private void NewWindowClicked(object sender, RoutedEventArgs e) => OpenWorkspaceWindow();

    internal MainWindow OpenWorkspaceWindow()
    {
        group.ClosingWindows.Clear();
        var next = new MainWindow(store, credentials, this)
        {
            ShowActivated = ShowActivated,
            ShowInTaskbar = ShowInTaskbar,
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowState = WindowState.Normal,
            Width = ActualWidth, Height = ActualHeight
        };
        var bounds = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle).WorkingArea;
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        next.Left = Math.Clamp(Left + 28, bounds.Left / scale.DpiScaleX,
            Math.Max(bounds.Left / scale.DpiScaleX, bounds.Right / scale.DpiScaleX - next.Width));
        next.Top = Math.Clamp(Top + 28, bounds.Top / scale.DpiScaleY,
            Math.Max(bounds.Top / scale.DpiScaleY, bounds.Bottom / scale.DpiScaleY - next.Height));
        if (WindowState == WindowState.Maximized) next.WindowState = WindowState.Maximized;
        next.ConnectionColumns.Restore(ConnectionColumns.Shares, ConnectionColumns.Hidden);
        next.Show();
        return next;
    }

    private void WorkspaceWindowClosed(object? sender, EventArgs args)
    {
        group.Windows.Remove(this);
        if (Application.Current is App app && ReferenceEquals(app.MainWindow, this))
            app.MainWindow = group.Windows.LastOrDefault();
    }
}
