using System.Windows;
using System.Windows.Controls;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private bool connectingTabs;

    private void SessionMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        var row = source is null ? null : ItemsControl.ContainerFromElement(SessionTabs, source) as ListBoxItem;
        var target = row?.DataContext as SessionTab;
        if (e.CursorLeft == -1 && e.CursorTop == -1) target ??= SessionTabs.SelectedItem as SessionTab;
        if (target is null) { e.Handled = true; return; }
        SessionTabs.SelectedItem = target;
        SessionMenu.Tag = target;
        UpdateSessionMenu();
    }

    private void UpdateSessionMenu()
    {
        if (SessionMenu.Tag is not SessionTab tab || !sessions.Contains(tab)) return;
        bool terminal = tab.Detail is null;
        DuplicateTab.IsEnabled = terminal;
        ConnectTab.IsEnabled = terminal && tab.Pane.CanReconnect;
        DisconnectTab.IsEnabled = terminal && tab.Pane.CanDisconnect;
        ConnectAllTabs.IsEnabled = !connectingTabs && sessions.Any(t => t.Detail is null && t.Pane.CanReconnect);
        CloseOtherTabs.IsEnabled = sessions.Any(t => CanCloseOther(t, tab));
    }

    private static bool CanCloseOther(SessionTab candidate, SessionTab keep) =>
        candidate != keep && !(keep.Detail is not null && candidate.Detail is null && candidate.Pane == keep.Pane);

    private async void SessionMenuClick(object sender, RoutedEventArgs e)
    {
        if (SessionMenu.Tag is not SessionTab tab || !sessions.Contains(tab)) return;
        if (sender == DuplicateTab && tab.Detail is null) await OpenServerAsync(tab.Pane.Profile);
        else if (sender == ConnectTab && tab.Detail is null) await tab.Pane.ConnectAsync();
        else if (sender == DisconnectTab && tab.Detail is null) tab.Pane.Disconnect();
        else if (sender == ConnectAllTabs && !connectingTabs)
        {
            connectingTabs = true;
            try
            {
                var pending = sessions.Where(t => t.Detail is null && t.Pane.CanReconnect).ToArray();
                await RunConnectionBatchAsync(pending, candidate =>
                    sessions.Contains(candidate) && candidate.Pane.CanReconnect
                        ? candidate.Pane.ConnectAsync() : Task.CompletedTask);
            }
            finally { connectingTabs = false; UpdateSessionMenu(); }
        }
        else if (sender == CloseOneTab) CloseTab(tab);
        else if (sender == CloseOtherTabs || sender == CloseEveryTab)
        {
            StopQueuedStarts();
            var closing = sessions.Where(t => sender == CloseEveryTab || CanCloseOther(t, tab)).ToArray();
            foreach (var candidate in closing) CloseTab(candidate);
        }
    }
}
