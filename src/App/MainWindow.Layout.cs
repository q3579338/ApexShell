using System.Windows;
using System.Windows.Controls;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private string layout = "single";
    private string appliedLayout = "single";
    private SessionTab? partner;
    private SessionTab? previous;
    private SessionTab? active;
    private readonly List<SessionTab> detached = [];
    private bool exiting;
    private readonly GridSplitter divider = new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };

    private void LayoutClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string action }) return;
        if (action == "appearance") { Dialogs.Appearance(this, tools); return; }
        if (SessionTabs.SelectedItem is SessionTab chosen && action == "detach") { Detach(chosen); return; }
        if (SessionTabs.SelectedItem is not SessionTab { Detail: null } tab)
        { AppStatus.Text = Ui.T("请先选中一个 SSH 标签。"); return; }
        if (action != "single" && sessions.Count(t => t.Detail is null) < 2)
        { AppStatus.Text = Ui.T("请打开两个 SSH 标签后再分屏，也可以重复打开同一连接。"); return; }
        layout = action;
        LayoutSessions(tab);
    }

    private void LayoutSessions(SessionTab? selected)
    {
        if (active != null && !sessions.Contains(active)) active = null;
        if (previous != null && !sessions.Contains(previous)) previous = null;
        var terminals = sessions.Where(t => t.Detail is null).ToArray();
        bool split = layout != "single" && terminals.Length >= 2 && selected is { Detail: null };
        if (terminals.Length < 2) layout = "single";
        if (split && (partner is null || partner == selected || !sessions.Contains(partner)))
            partner = active is { Detail: null } && active != selected && sessions.Contains(active) ? active :
                previous is { Detail: null } && previous != selected && sessions.Contains(previous) ? previous : terminals.First(s => s != selected);
        if (!split) partner = null;
        if (selected is { Detail: null } && selected != active)
        {
            previous = active;
            active = selected;
        }
        string nextLayout = split ? layout : "single";
        bool columns = nextLayout == "columns";
        if (nextLayout != appliedLayout)
        {
            appliedLayout = nextLayout;
            SessionHost.Children.Remove(divider);
            SessionHost.ColumnDefinitions.Clear();
            SessionHost.RowDefinitions.Clear();
            if (split)
            {
                foreach (int part in new[] { 0, 1, 2 })
                {
                    var size = part == 1 ? new GridLength(5) : new GridLength(1, GridUnitType.Star);
                    if (columns) SessionHost.ColumnDefinitions.Add(new ColumnDefinition { Width = size, MinWidth = part == 1 ? 5 : 220 });
                    else SessionHost.RowDefinitions.Add(new RowDefinition { Height = size, MinHeight = part == 1 ? 5 : 185 });
                }
                divider.ResizeDirection = columns ? GridResizeDirection.Columns : GridResizeDirection.Rows;
                divider.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
                divider.Background = Brush("DividerBrush");
                Grid.SetColumn(divider, columns ? 1 : 0);
                Grid.SetRow(divider, columns ? 0 : 1);
                SessionHost.Children.Add(divider);
            }
        }
        foreach (var tab in sessions)
        {
            int column = tab == partner && columns ? 2 : 0;
            int row = tab == partner && !columns ? 2 : 0;
            if (Grid.GetColumn(tab.View) != column) Grid.SetColumn(tab.View, column);
            if (Grid.GetRow(tab.View) != row) Grid.SetRow(tab.View, row);
            // Keep the last terminal measured at its current size for fast back-and-forth switching.
            var visibility = tab == selected || tab == partner ? Visibility.Visible :
                tab.Detail is null && (tab == previous || tab == active || tab.Pane.NeedsInitialLayout)
                    ? Visibility.Hidden : Visibility.Collapsed;
            if (tab.View.Visibility != visibility) tab.View.Visibility = visibility;
        }
    }

    private void Detach(SessionTab tab, Point? dropPoint = null)
    {
        int old = sessions.IndexOf(tab);
        if (old < 0) return;
        var next = sessions.ElementAtOrDefault(old + 1);
        SessionHost.Children.Remove(tab.View);
        detached.Add(tab);
        sessions.Remove(tab);
        if (sessions.Count == 0) ShowDirectory();
        else SessionTabs.SelectedIndex = Math.Min(old, sessions.Count - 1);
        Grid.SetColumn(tab.View, 0);
        Grid.SetRow(tab.View, 0);
        tab.View.Visibility = Visibility.Visible;
        var window = new DetachedTabWindow(this, tab, dropPoint);
        window.PreviewKeyDown += WindowKeyDown;
        window.Closed += (_, _) =>
        {
            fullscreen.Remove(window);
            window.Content = null;
            if (!detached.Remove(tab) || exiting) return;
            SessionHost.Children.Add(tab.View);
            int before = next is null ? -1 : sessions.IndexOf(next);
            sessions.Insert(before >= 0 ? before : Math.Min(old, sessions.Count), tab);
            SessionTabs.SelectedItem = tab;
            if (!IsVisible || WindowState == WindowState.Minimized) RestoreWindow();
            if (tab.Detail is null) tab.Pane.FocusTerminal();
        };
        window.Show();
        if (tab.Detail is null)
        {
            tab.Pane.RefreshLayout();
            tab.Pane.FocusTerminal();
        }
    }
}
