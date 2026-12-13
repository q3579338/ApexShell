using System.Windows;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private void FileSyncClicked(object sender, RoutedEventArgs e)
    {
        if (exiting || ImportBusy()) return;
        new FileSyncWindow(this).ShowDialog();
    }

    // Include detached tabs and other windows in this workspace, never other workspaces.
    internal SessionPane.SyncTarget[] FileSyncTargets() => CommandSessions()
        .Select(s => s.Pane.GetSyncTarget() is { } t ? t with { Position = $"{s.WindowNumber} / {(s.Tab < 0 ? "↗" : "")}{Math.Abs(s.Tab)} · " } : null)
        .OfType<SessionPane.SyncTarget>()
        .DistinctBy(t => (t.Profile.Host.ToLowerInvariant(), t.Profile.Port, t.Profile.Username, t.Profile.Route))
        .ToArray();
}
