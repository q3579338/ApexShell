using System.Windows;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private Dictionary<int, string> shortcutMap = [];
    private readonly Dictionary<Window, (WindowStyle Style, ResizeMode Resize, WindowState State)> fullscreen = [];

    private void RefreshShortcutHints()
    {
        shortcutMap = ShortcutBindings.Map(tools.Preferences);
        string Hint(string id) => ShortcutBindings.Get(ShortcutBindings.All.First(a => a.Id == id), tools.Preferences.Shortcuts) is { VirtualKey: not 0 } key ? key.Label : "";
        NewWindowMenu.InputGestureText = shortcutMap.GetValueOrDefault(ShortcutBindings.Get(
            ShortcutBindings.All.First(a => a.Id == "newWindow"), tools.Preferences.Shortcuts).Code) == "newWindow" ? Hint("newWindow") : "";
        var managerKey = Hint("manager");
        ManagerMenuItem.InputGestureText = managerKey;
        FolderManager.ToolTip = managerKey.Length == 0 ? Ui.T("连接管理器") : Ui.F($"连接管理器 ({managerKey})");
        OpenDirectory.Content = managerKey.Length == 0 ? Ui.T("打开连接管理器") : Ui.F($"打开连接管理器  ({managerKey})");
        var quickKey = Hint("quick");
        SearchHint.Text = quickKey;
        ManagerTab.ToolTip = quickKey.Length == 0 ? Ui.T("快速连接") : Ui.F($"快速连接 ({quickKey})");
    }

    internal bool RunWindowShortcut(string action, SessionPane? origin = null, Window? sourceWindow = null)
    {
        var host = sourceWindow ?? (origin is null ? this : Window.GetWindow(origin) ?? this);
        var tab = host is DetachedTabWindow ? detached.FirstOrDefault(t => t.View == host.Content) :
            origin is null ? SessionTabs.SelectedItem as SessionTab :
            sessions.Concat(detached).FirstOrDefault(t => t.Pane == origin && t.Detail is null);
        switch (action)
        {
            case "newWindow":
                OpenWorkspaceWindow();
                return true;
            case "manager":
                OpenManagerClicked(this, new RoutedEventArgs());
                return true;
            case "quick":
                if (host != this) Activate();
                FocusSearch();
                return true;
            case "fullscreen":
                if (fullscreen.Remove(host, out var saved))
                {
                    host.WindowState = WindowState.Normal;
                    host.WindowStyle = saved.Style;
                    host.ResizeMode = saved.Resize;
                    host.WindowState = saved.State;
                }
                else
                {
                    fullscreen[host] = (host.WindowStyle, host.ResizeMode, host.WindowState);
                    host.WindowState = WindowState.Normal;
                    host.WindowStyle = WindowStyle.None;
                    host.ResizeMode = ResizeMode.NoResize;
                    host.WindowState = WindowState.Maximized;
                }
                return true;
            case "close":
                if (tab is null) return false;
                CloseTab(tab);
                return true;
            case "previous":
            case "next":
                if (sessions.Count == 0) return false;
                int index = tab is null ? -1 : sessions.IndexOf(tab);
                SessionTabs.SelectedIndex = action == "next" ? (index + 1) % sessions.Count :
                    index <= 0 ? sessions.Count - 1 : index - 1;
                break;
            default:
                if (action.Length != 4 || !action.StartsWith("tab", StringComparison.Ordinal) || action[3] is < '1' or > '9') return false;
                int number = action[3] - '1';
                if (number >= sessions.Count) return false;
                SessionTabs.SelectedIndex = number;
                break;
        }
        if (host != this) Activate();
        if (SessionTabs.SelectedItem is SessionTab { Detail: null } selected && selected.Pane.TerminalWeb.IsVisible)
            selected.Pane.FocusTerminal();
        return true;
    }
}
