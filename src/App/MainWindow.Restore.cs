using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    // Persist only an ordered view of the workspace. Resolve each target against the
    // live connection list again after confirmation, including duplicate tabs.
    private sealed record WorkSession(int Version, DateTimeOffset SavedAt, WorkWindow[] Windows);
    private sealed record WorkWindow(WorkFrame? Frame, string Layout, double Ratio, int Selected, int Partner,
        bool Sidebar, double SidebarWidth, WorkTab[] Tabs);
    private sealed record WorkTab(Guid Id, string Identity, SessionPane.FileView Files, bool Detached, WorkFrame? Frame);
    private sealed record WorkFrame(double Left, double Top, double Width, double Height, bool Maximized)
    {
        internal static WorkFrame? Capture(Window? window)
        {
            if (window == null || window.RestoreBounds.IsEmpty) return null;
            var r = window.RestoreBounds;
            return new(r.Left, r.Top, r.Width, r.Height, window.WindowState == WindowState.Maximized);
        }

        internal void Apply(Window window)
        {
            // The previous display might no longer be connected. Clamp to an actual working area.
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
            var anchor = new System.Drawing.Point((int)((Left + 50) * dpi.DpiScaleX), (int)((Top + 16) * dpi.DpiScaleY));
            var bounds = System.Windows.Forms.Screen.FromPoint(anchor).WorkingArea;
            window.WindowState = WindowState.Normal;
            window.Width = Math.Clamp(Width, window.MinWidth, Math.Max(window.MinWidth, bounds.Width / dpi.DpiScaleX));
            window.Height = Math.Clamp(Height, window.MinHeight, Math.Max(window.MinHeight, bounds.Height / dpi.DpiScaleY));
            window.Left = Math.Clamp(Left, bounds.Left / dpi.DpiScaleX,
                Math.Max(bounds.Left / dpi.DpiScaleX, bounds.Right / dpi.DpiScaleX - window.Width));
            window.Top = Math.Clamp(Top, bounds.Top / dpi.DpiScaleY,
                Math.Max(bounds.Top / dpi.DpiScaleY, bounds.Bottom / dpi.DpiScaleY - window.Height));
            if (Maximized) window.WindowState = WindowState.Maximized;
        }
    }

    private static long nextWindowOrder;
    private readonly long windowOrder = Interlocked.Increment(ref nextWindowOrder);

    private string WorkSessionFile(bool lastExit) => Path.Combine(store.DirectoryPath,
        (lastExit ? "last-session" : "saved-session") + WorkspaceFiles.Extension(store.Vault));

    private string WorkIdentity(ServerProfile profile)
    {
        // A relay or jump can be retargeted without changing the final host or its ID.
        // Only hash endpoint metadata. Never load keys, passwords or protected node links.
        static object Endpoint(ServerProfile p) => new
        {
            Host = p.Host.Trim().ToLowerInvariant(), p.Port, p.Username, p.Protocol, p.RequiresProxy,
            Kind = p.Route?.Kind ?? RouteKind.Direct, RouteHost = p.Route?.Host.Trim().ToLowerInvariant(),
            RoutePort = p.Route?.Port, ProxyUser = p.Route?.User, JumpId = p.Route?.JumpId,
            p.Forwards
        };
        var jump = profile.Route is { Kind: RouteKind.Jump, JumpId: Guid id }
            ? workspace.Servers.Find(s => s.Id == id) : null;
        var data = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Target = Endpoint(profile), Jump = jump == null ? null : Endpoint(jump)
        });
        return Convert.ToHexString(SHA256.HashData(data));
    }

    private ServerProfile? ResolveWorkTab(WorkTab tab)
    {
        var server = workspace.Servers.Find(s => s.Id == tab.Id && s.Protocol == ProtocolKind.Ssh);
        return server != null && WorkIdentity(server) == tab.Identity ? server : null;
    }

    private WorkWindow CaptureWorkWindow()
    {
        var tabs = sessions.Concat(detached).Where(t => t.Detail == null).ToArray();
        var selected = (SessionTabs.SelectedItem as SessionTab)?.Pane;
        double ratio = .5;
        if (appliedLayout == "columns" && SessionHost.ColumnDefinitions.Count == 3)
        {
            var columns = SessionHost.ColumnDefinitions;
            ratio = columns[0].Width.Value / (columns[0].Width.Value + columns[2].Width.Value);
        }
        else if (appliedLayout == "rows" && SessionHost.RowDefinitions.Count == 3)
        {
            var rows = SessionHost.RowDefinitions;
            ratio = rows[0].Height.Value / (rows[0].Height.Value + rows[2].Height.Value);
        }

        return new(WorkFrame.Capture(this), appliedLayout, ratio is > 0 and < 1 ? ratio : .5,
            Array.FindIndex(tabs, t => t.Pane == selected), Array.IndexOf(tabs, partner),
            SidebarHost.Visibility == Visibility.Visible, SidebarColumn.Width.Value > 0 ? SidebarColumn.Width.Value : sidebarWidth,
            tabs.Select(t => new WorkTab(t.Pane.Profile.Id, WorkIdentity(t.Pane.Profile), t.Pane.CaptureFileView(),
                detached.Contains(t), WorkFrame.Capture(Window.GetWindow(t.Pane) as DetachedTabWindow))).ToArray());
    }

    private static bool IsSceneError(Exception e) => e is IOException or UnauthorizedAccessException or
        CryptographicException or JsonException or InvalidDataException or ArgumentException;

    private ToolTip? workStatusTip;

    // The home footer is collapsed while an SSH tab is selected. A short notice
    // beside the menu keeps the terminal at its current size and doesn't take focus.
    private async void ShowWorkStatus(string message)
    {
        AppStatus.Text = message;
        if (HomeFooter.IsVisible || !IsActive || !MainMenuButton.IsVisible) return;
        if (workStatusTip != null) workStatusTip.IsOpen = false;
        var tip = workStatusTip = new ToolTip
        {
            PlacementTarget = MainMenuButton, Placement = PlacementMode.Bottom, IsHitTestVisible = false,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 410 }
        };
        void HideTip(object? sender, EventArgs e) => tip.IsOpen = false;
        Deactivated += HideTip;
        try
        {
            tip.IsOpen = true;
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
        finally
        {
            Deactivated -= HideTip;
            tip.IsOpen = false;
            if (workStatusTip == tip) workStatusTip = null;
        }
    }

    private void SaveWorkSessionClicked(object sender, RoutedEventArgs e)
    {
        if (ImportBusy() || group.Restoring) return;
        var windows = group.Windows.Where(w => !w.exiting).Select(w => w.CaptureWorkWindow())
            .Where(w => w.Tabs.Length > 0).ToArray();
        if (windows.Length == 0)
        {
            ShowWorkStatus(Ui.T("没有可保存的 SSH 标签，原现场已保留。"));
            return;
        }
        try
        {
            WorkspaceFiles.Write(WorkSessionFile(false), new WorkSession(1, DateTimeOffset.UtcNow, windows), store.Vault);
            ShowWorkStatus(Ui.F($"已保存工作现场，含 {windows.Length} 个工作台窗口、{windows.Sum(w => w.Tabs.Length)} 个 SSH 标签。"));
        }
        catch (Exception error) when (IsSceneError(error))
        { ShowError(Ui.T("无法保存工作现场"), error); }
    }

    private void SaveWorkSessionOnExit()
    {
        if (!IsLoaded || group.Restoring) return;
        // Windows close individually, sometimes in reverse order. Keep a short sequence
        // of consecutive closes together, discarding it when a new window is opened.
        var now = Environment.TickCount64;
        if (now - group.LastWindowClose > 60000) group.ClosingWindows.Clear();
        group.LastWindowClose = now;
        var scene = CaptureWorkWindow();
        if (scene.Tabs.Length > 0) group.ClosingWindows.Add((windowOrder, scene));
        if (group.Windows.Any(w => w != this && !w.exiting) || group.ClosingWindows.Count == 0) return;
        try
        {
            var windows = group.ClosingWindows.OrderBy(w => w.Order).Select(w => w.Window).ToArray();
            WorkspaceFiles.Write(WorkSessionFile(true), new WorkSession(1, DateTimeOffset.UtcNow, windows), store.Vault);
        }
        catch (Exception error) when (IsSceneError(error))
        { AppStatus.Text = Ui.T("无法保存工作现场"); }
    }

    private async void RestoreWorkSessionClicked(object sender, RoutedEventArgs e) => await RestoreWorkSessionAsync(false);
    private async void RestoreLastSessionClicked(object sender, RoutedEventArgs e) => await RestoreWorkSessionAsync(true);

    internal async Task RestoreWorkSessionAsync(bool lastExit)
    {
        if (exiting || ImportBusy() || group.Restoring) return;
        group.Restoring = true;
        try
        {
            var file = new FileInfo(WorkSessionFile(lastExit));
            if (!file.Exists)
            {
                ShowWorkStatus(lastExit ? Ui.T("还没有退出时保存的工作现场。") : Ui.T("请先保存当前工作现场。"));
                return;
            }
            if (file.Length > 16 * 1024 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException();
            var scene = WorkspaceFiles.Read<WorkSession>(file.FullName, store.Vault);
            if (scene.Version != 1 || scene.Windows is not { Length: > 0 } ||
                scene.Windows.Any(w => w == null || w.Tabs is not { Length: > 0 } ||
                    w.Layout is not ("single" or "columns" or "rows") || w.Ratio is <= 0 or >= 1 ||
                    w.Tabs.Any(t => t == null || t.Files == null || !t.Files.IsValid())))
                throw new InvalidDataException();

            var windows = scene.Windows.Where(w => w.Tabs.Any(t => ResolveWorkTab(t) != null)).ToArray();
            var count = windows.Sum(w => w.Tabs.Count(t => ResolveWorkTab(t) != null));
            var skipped = scene.Windows.Sum(w => w.Tabs.Length) - count;
            if (count == 0)
            {
                ShowWorkStatus(Ui.T("现场中的连接已删除或登录地址已更改，没有可恢复的 SSH 标签。"));
                return;
            }
            var message = Ui.F($"保存时间 {scene.SavedAt.ToLocalTime():g}\n将恢复 {windows.Length} 个工作台窗口，并重新连接 {count} 个 SSH 标签。");
            if (skipped != 0) message += "\n" + Ui.F($"跳过 {skipped} 个已删除或登录地址已更改的标签。");
            message += "\n\n" + Ui.T("当前会话会保留。恢复会新建 SSH 连接，不会重放命令或恢复远端进程。继续吗？");
            if (Dialogs.ConfirmChoice(DialogOwner, message, Ui.T("恢复工作现场")) != MessageBoxResult.Yes || exiting || importing) return;

            bool reuse = sessions.Count == 0 && detached.Count == 0 && manager == null && SearchBox.Text.Length == 0;
            int opened = 0, connected = 0;
            foreach (var saved in windows)
            {
                if (exiting || importing) break;
                var target = reuse ? this : OpenWorkspaceWindow();
                reuse = false;
                var restored = await target.RestoreWorkWindowAsync(saved);
                opened += restored.Length;
                connected += restored.Count(t => t.Pane.ActiveShell != null);
            }
            if (!exiting)
                (group.Windows.FirstOrDefault(w => w.IsActive) ?? this).ShowWorkStatus(
                    Ui.F($"已恢复 {opened} 个 SSH 标签，已连接 {connected} 个，跳过 {count + skipped - opened} 个。"));
        }
        catch (Exception error) when (IsSceneError(error) || error is InvalidOperationException)
        { if (!exiting) ShowWorkStatus(Ui.T("无法恢复工作现场，请检查现场文件和当前工作区。")); }
        finally { group.Restoring = false; }
    }

    private async Task<SessionTab[]> RestoreWorkWindowAsync(WorkWindow saved)
    {
        saved.Frame?.Apply(this);
        var restored = new SessionTab?[saved.Tabs.Length];
        await RunConnectionBatchAsync(Enumerable.Range(0, saved.Tabs.Length), index =>
        {
            var tab = saved.Tabs[index];
            return OpenServerCoreAsync(ResolveWorkTab(tab), null, added =>
            {
                restored[index] = added;
                added.Pane.RestoreFileView(tab.Files);
            });
        });
        if (exiting) return [];
        for (int i = 0; i < restored.Length; i++)
        {
            if (restored[i] is not { } tab || !saved.Tabs[i].Detached || !sessions.Contains(tab)) continue;
            Detach(tab);
            if (Window.GetWindow(tab.Pane) is DetachedTabWindow window) saved.Tabs[i].Frame?.Apply(window);
        }

        SessionTab? Find(int index) => index >= 0 && index < restored.Length && restored[index] is { } t && sessions.Contains(t) ? t : null;
        var selected = saved.Selected < 0 ? null : Find(saved.Selected) ?? sessions.FirstOrDefault(t => t.Detail == null);
        SessionTabs.SelectedItem = selected;
        partner = Find(saved.Partner);
        layout = saved.Layout;
        LayoutSessions(selected);
        var first = new GridLength(saved.Ratio, GridUnitType.Star);
        var second = new GridLength(1 - saved.Ratio, GridUnitType.Star);
        if (appliedLayout == "columns")
        {
            SessionHost.ColumnDefinitions[0].Width = first;
            SessionHost.ColumnDefinitions[2].Width = second;
        }
        else if (appliedLayout == "rows")
        {
            SessionHost.RowDefinitions[0].Height = first;
            SessionHost.RowDefinitions[2].Height = second;
        }
        sidebarWidth = Math.Clamp(saved.SidebarWidth, 175, 420);
        if (SidebarHost.Visibility == Visibility.Visible) SidebarColumn.Width = new GridLength(sidebarWidth);
        if (saved.Sidebar != (SidebarHost.Visibility == Visibility.Visible)) ToggleSidebar(this, new RoutedEventArgs());
        return restored.OfType<SessionTab>().Where(t => sessions.Contains(t) || detached.Contains(t)).ToArray();
    }
}

public partial class SessionPane
{
    internal sealed record FileView(string? Directory, bool Files, bool Expanded, bool Follow)
    {
        internal bool IsValid() => Directory == null ||
            (Directory.Length < 8192 && Directory.StartsWith('/') && !Directory.Any(char.IsControl));
    }

    private string? restoredDirectory;
    private bool awaitingLoginDirectory;

    internal FileView CaptureFileView()
    {
        var state = new FileView(FileGrid.ItemsSource == null ? restoredDirectory : currentPath,
            FileArea.Visibility == Visibility.Visible, LowerPane.Visibility == Visibility.Visible || collapsedForHeight,
            AutoPath.IsChecked == true);
        return state.IsValid() ? state : state with { Directory = null };
    }

    internal void RestoreFileView(FileView saved)
    {
        restoredDirectory = saved.Directory;
        awaitingLoginDirectory = saved.Directory != null;
        AutoPath.IsChecked = saved.Follow;
        if (saved.Files) FilesModeClicked(this, new RoutedEventArgs());
        else ShowCommands();
        if (!saved.Expanded) SetFilesVisible(false);
    }

    // A new shell can report its home directory before or after SFTP opens.
    // Let the saved browser path win once. Never change the shell's working directory.
    private bool SkipRestoredLoginDirectory(string path)
    {
        if (!awaitingLoginDirectory) return false;
        awaitingLoginDirectory = false;
        if (FollowPath.IsChecked == true) return false;
        lastTerminalDirectory = path;
        return true;
    }

    private string? TakeRestoredDirectory()
    {
        var path = restoredDirectory;
        restoredDirectory = null;
        return path;
    }
}
