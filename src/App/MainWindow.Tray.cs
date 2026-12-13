using System.Windows;
using Forms = System.Windows.Forms;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private Forms.NotifyIcon? tray;
    private bool exitFromTray;

    private void OptionsClicked(object sender, RoutedEventArgs e)
        => new OptionsWindow(tools) { Owner = this }.ShowDialog();

    private void MinimizeToTray()
    {
        if (tray is null)
        {
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add(Ui.T("显示工作台"), null, (_, _) => RestoreWindow());
            menu.Items.Add(Ui.T("退出"), null, (_, _) =>
            {
                RestoreWindow();
                exitFromTray = true;
                try { Close(); } finally { exitFromTray = false; }
            });
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
            tray = new Forms.NotifyIcon
            {
                Icon = (System.Drawing.Icon)(icon ?? System.Drawing.SystemIcons.Application).Clone(),
                Text = "ApexShell", ContextMenuStrip = menu
            };
            tray.DoubleClick += (_, _) => RestoreWindow();
        }
        tray.Visible = true;
        manager?.Close();
        Hide();
    }

    internal void RestoreWindow()
    {
        if (exiting || Dispatcher.HasShutdownStarted) return;
        if (!IsVisible) Show();
        if (tray is not null) tray.Visible = false;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!Activate())
        {
            // The owner can be disabled while a settings or connection dialog is open.
            var dialog = OwnedWindows.OfType<Window>().LastOrDefault(w => w.IsVisible && w.IsEnabled);
            dialog?.Activate();
        }
    }

    private void DisposeTray()
    {
        if (tray is null) return;
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Icon?.Dispose();
        tray.Dispose();
        tray = null;
    }
}
