using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private sealed record Placement(double X, double Y, double Width, double Height, double Sidebar, bool Maximized,
        double[]? ColumnShares = null, int HiddenColumns = 0);
    private string PlacementFile => Path.Combine(store.DirectoryPath, "window" + WorkspaceFiles.Extension(store.Vault));

    private void LoadPlacement()
    {
        if (!File.Exists(PlacementFile)) return;
        try
        {
            var p = WorkspaceFiles.Read<Placement>(PlacementFile, store.Vault);
            ConnectionColumns.Restore(p.ColumnShares, p.HiddenColumns);
            var bounds = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (!bounds.Contains(new Point(p.X + 50, p.Y + 16))) return;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = p.X;
            Top = p.Y;
            Width = Math.Clamp(p.Width, MinWidth, Math.Max(MinWidth, bounds.Width));
            Height = Math.Clamp(p.Height, MinHeight, Math.Max(MinHeight, bounds.Height));
            sidebarWidth = Math.Clamp(p.Sidebar, 175, 420);
            SidebarColumn.Width = new GridLength(sidebarWidth);
            if (p.Maximized) WindowState = WindowState.Maximized;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException or InvalidDataException)
        { AppStatus.Text = Ui.T("无法读取上次的窗口布局。"); }
    }

    private void SavePlacement()
    {
        var r = RestoreBounds;
        if (r.IsEmpty || !IsLoaded || tools.LoadError != null) return;
        try
        {
            foreach (var peer in group.Windows)
                if (peer != this) peer.ConnectionColumns.Restore(ConnectionColumns.Shares, ConnectionColumns.Hidden);
            WorkspaceFiles.Write(PlacementFile, new Placement(r.X, r.Y, r.Width, r.Height,
                SidebarColumn.Width.Value > 0 ? SidebarColumn.Width.Value : sidebarWidth, WindowState == WindowState.Maximized,
                ConnectionColumns.Shares, ConnectionColumns.Hidden), store.Vault);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        { AppStatus.Text = Ui.T("无法保存窗口布局。"); }
    }
}

public partial class OptionsWindow
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string StartupCommand => "\"" + Environment.ProcessPath + "\"";
    private static bool StartsAtLogin()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(run?.GetValue("ApexShell") as string, StartupCommand, StringComparison.OrdinalIgnoreCase);
    }

    private static void SetStartup(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) run.SetValue("ApexShell", StartupCommand);
        else if (StartsAtLogin()) run.DeleteValue("ApexShell", false);
    }
}
