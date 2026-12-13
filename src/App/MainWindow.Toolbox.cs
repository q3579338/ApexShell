using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private sealed record Target(SessionTab Tab)
    {
        public string Label => $"{Tab.Index}  {Tab.Name}    {Tab.Pane.Profile.Endpoint}";
    }

    private readonly DispatcherTimer networkTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private CancellationTokenSource? testingSpeed;
    private CancellationTokenSource? tracingRoute;
    private PingWindow? pingWindow;
    private Target? TargetSession => ToolSessions.SelectedItem as Target;

    private void ToolboxClicked(object sender, RoutedEventArgs e)
    {
        if (ToolsPopup.IsOpen) { ToolsPopup.IsOpen = false; return; }
        ToolsPopup.HorizontalOffset = ToolsButton.ActualWidth - ToolSurface.Width;
        var targets = sessions.Where(t => t.Detail == null).Select(t => new Target(t)).ToArray();
        ToolSessions.ItemsSource = targets;
        ToolSessions.SelectedItem = targets.FirstOrDefault(t => t.Tab.Pane == (SessionTabs.SelectedItem as SessionTab)?.Pane);
        DownloadPath.Text = tools.DownloadDirectory;
        ToolsPopup.IsOpen = true;
    }

    private void ToolsOpened(object? sender, EventArgs e)
    {
        ResetToolResult();
        networkTimer.Tick += RefreshNetwork;
        ToolSurface.Focusable = true;
        ToolSurface.Focus();
    }

    private void ToolsClosed(object? sender, EventArgs e)
    {
        networkTimer.Stop();
        networkTimer.Tick -= RefreshNetwork;
        testingSpeed?.Cancel();
        CancelTrace();
        ToolSessions.ItemsSource = null;
        DownloadItems.ItemsSource = null;
    }

    private void ToolsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { ToolsPopup.IsOpen = false; e.Handled = true; }
    }

    private void ToolTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ToolsPopup.IsOpen) ResetToolResult();
    }

    private void ResetToolResult()
    {
        networkTimer.Stop();
        testingSpeed?.Cancel();
        CancelTrace();
        ToolMessage.Text = "";
        ToolOutput.Visibility = NetworkDisplay.Visibility = Visibility.Collapsed;
        DownloadItems.Visibility = Visibility.Visible;
        DownloadItems.ItemsSource = TargetSession?.Tab.Pane.Downloads;
    }

    private void ShowToolText(string message)
    {
        networkTimer.Stop();
        DownloadItems.Visibility = NetworkDisplay.Visibility = Visibility.Collapsed;
        ToolOutput.Visibility = Visibility.Visible;
        ToolMessage.Text = message;
    }

    private void CancelTrace()
    {
        var trace = tracingRoute;
        tracingRoute = null;
        trace?.Cancel();
    }

    private void PingClicked(object sender, RoutedEventArgs e)
    {
        if (exiting || ImportBusy()) return;
        var preferred = TargetSession?.Tab.Pane.Profile.Id ?? (ConnectionGrid.SelectedItem as ConnectionRow)?.Server.Id;
        ToolsPopup.IsOpen = false;
        if (group.Windows.Select(w => w.pingWindow).OfType<PingWindow>().FirstOrDefault() is { } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            if (ShowActivated) open.Activate();
            return;
        }
        pingWindow = new PingWindow(this, preferred);
        pingWindow.Closed += (_, _) => pingWindow = null;
        pingWindow.Show();
    }

    internal PingTarget[] PingTargets() => workspace.Servers
        .Select(s => new PingTarget(s.Id, s.Name, s.Host)).ToArray();

    internal bool HasPingTarget(PingTarget target) =>
        workspace.Servers.Any(s => s.Id == target.Id && s.Host == target.Host);

    internal PingSource[] PingSources()
    {
        var sources = new List<PingSource> { new(null, "", "", () => null, PingProbe.LocalAsync) };
        foreach (var item in CommandSessions().DistinctBy(t => t.Pane))
        {
            if (item.Pane.ActiveShell is not { } shell) continue;
            var profile = item.Pane.Profile;
            var label = $"{item.WindowNumber} / {(item.Tab < 0 ? "↗" : "")}{Math.Abs(item.Tab)} · {profile.Name}";
            // Bind to this exact connection. Reconnecting a tab requires a fresh selection.
            sources.Add(new(shell, label, profile.Endpoint, () => shell.PingBlocked, shell.PingAsync));
        }
        return sources.ToArray();
    }

    private SessionTab? GetToolTarget()
    {
        var tab = TargetSession?.Tab;
        if (tab != null && sessions.Contains(tab) && tab.Pane.ActiveShell != null) return tab;
        ShowToolText(Ui.T("请先选择已连接的 SSH 会话。"));
        return null;
    }

    private async void RouteClicked(object sender, RoutedEventArgs e)
    {
        ResetToolResult();
        if (GetToolTarget() is not { } tab) return;
        var profile = tab.Pane.Profile;
        var route = profile.Route;
        var entrance = profile.Host;
        var lines = new StringBuilder(Ui.T("本机"));
        if (route?.Kind == RouteKind.Jump)
        {
            var jump = workspace.Servers.Find(s => s.Id == route.JumpId);
            if (jump == null) { ShowToolText(Ui.T("找不到当前会话的跳板机配置。")); return; }
            entrance = jump.Host;
            lines.Append(Ui.T(" → 跳板机 ")).Append(jump.Endpoint);
        }
        else if (route is { Kind: not RouteKind.Direct })
        {
            entrance = route.Host;
            lines.Append(route.Kind == RouteKind.TcpRelay ? Ui.F($" → 自建 TCP 中继 {route.Host}:{route.Port}") : Ui.F($" → {route.Kind} 代理 {route.Host}:{route.Port}"));
        }
        else lines.Append(Ui.T(" → 直连"));
        lines.AppendLine($" → {profile.Name} ({profile.Endpoint})");
        lines.AppendLine(Ui.F($"从本机追踪到 {entrance}"));
        ShowToolText(lines.ToString());
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        tracingRoute = stop;
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(entrance, stop.Token);
            var address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses.FirstOrDefault();
            if (address == null) throw new IOException(Ui.T("目标地址无法解析。"));
            using var ping = new Ping();
            var buffer = new byte[32];
            const int maxHops = 30;
            for (int ttl = 1; ttl <= maxHops; ttl++)
            {
                var watch = Stopwatch.StartNew();
                var reply = await ping.SendPingAsync(address, TimeSpan.FromMilliseconds(850), buffer, new PingOptions(ttl, false), stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                lines.Append($"{ttl,2}   ");
                if (reply.Status == IPStatus.TimedOut) lines.AppendLine(Ui.T("*   等待超时"));
                else lines.AppendLine($"{reply.Address}    {watch.Elapsed.TotalMilliseconds:0} ms");
                bool reached = reply.Status == IPStatus.Success;
                bool next = reply.Status is IPStatus.TimedOut or IPStatus.TtlExpired or IPStatus.TimeExceeded;
                if (reached) lines.AppendLine(Ui.T("已到达目标。"));
                else if (!next) lines.AppendLine(Ui.F($"追踪结束（{reply.Status}）。"));
                else if (ttl == maxHops) lines.AppendLine(Ui.T("已达到最大跳数。"));
                ShowToolText(lines.ToString());
                if (reached || !next) break;
            }
        }
        catch (OperationCanceledException)
        {
            if (tracingRoute == stop && ToolsPopup.IsOpen && ToolOutput.IsVisible)
                ShowToolText(lines + Ui.T("追踪超时。"));
        }
        catch (Exception ex) when (ex is PingException or SocketException or IOException or UnauthorizedAccessException)
        {
            if (!stop.IsCancellationRequested && ToolsPopup.IsOpen) ShowToolText(lines + Ui.T("追踪失败。") + ex.Message);
        }
        finally { if (tracingRoute == stop) tracingRoute = null; }
    }

    private void ProcessToolClicked(object sender, RoutedEventArgs e)
    {
        if (GetToolTarget() is not { } tab) return;
        ToolsPopup.IsOpen = false;
        tab.Pane.ShowMonitor(true);
    }

    private void NetworkClicked(object sender, RoutedEventArgs e)
    {
        ResetToolResult();
        if (GetToolTarget() is not { } tab) return;
        if (!tab.Pane.Profile.EnableExecChannel) { ShowToolText(SessionPane.ExecChannelDisabledMessage); return; }
        if (!Sidebar.IsVisible) ToggleSidebar(sender, e);
        SessionTabs.SelectedItem = tab;
        DownloadItems.Visibility = ToolOutput.Visibility = Visibility.Collapsed;
        NetworkDisplay.Visibility = Visibility.Visible;
        RefreshNetwork(null, EventArgs.Empty);
        networkTimer.Start();
    }

    private void RefreshNetwork(object? sender, EventArgs e)
    {
        if (GetToolTarget() is not { } tab || tab != SessionTabs.SelectedItem)
        { ShowToolText(Ui.T("请选择当前已连接的会话。")); return; }
        ToolRate.Text = $"{Sidebar.Nic.Content}    {Sidebar.Up.Text}/s    {Sidebar.Down.Text}/s";
        ToolDelay.Text = Ui.T("SSH 采样往返    ") + Sidebar.Delay.Text;
        ToolTraffic.Restore(Sidebar.Traffic.Export());
        ToolLatency.Restore(Sidebar.Latency.Export());
    }

    private async void SpeedClicked(object sender, RoutedEventArgs e)
    {
        if (testingSpeed != null || GetToolTarget() is not { } tab || tab.Pane.ActiveShell is not { } shell) return;
        if (!tab.Pane.Profile.EnableExecChannel) { ShowToolText(Ui.T("此连接已关闭 Exec Channel，无法进行 SSH 测速。")); return; }
        ResetToolResult();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        testingSpeed = stop;
        SpeedTool.IsEnabled = false;
        ShowToolText(Ui.T("正在通过当前 SSH 会话接收 1 MiB 测试数据…"));
        try
        {
            double seconds = await shell.MeasureDownloadAsync(stop.Token);
            if (!stop.IsCancellationRequested && ToolsPopup.IsOpen)
                ShowToolText(Ui.F($"SSH 下载速度    {1 / seconds:0.00} MiB/s\n传输 1 MiB 耗时 {seconds:0.000} 秒\n含 SSH 通道建立时间。"));
        }
        catch (OperationCanceledException) { if (ToolsPopup.IsOpen && ToolOutput.IsVisible && ToolMessage.Text == Ui.T("正在通过当前 SSH 会话接收 1 MiB 测试数据…")) ShowToolText(Ui.T("测速已取消或超时。")); }
        catch (Exception error) { if (!stop.IsCancellationRequested && ToolsPopup.IsOpen) ShowToolText(Ui.T("测速失败。") + error.Message); }
        finally { testingSpeed = null; SpeedTool.IsEnabled = true; }
    }

    private void DownloadMenuClicked(object sender, RoutedEventArgs e)
    {
        var anchor = (Button)sender;
        anchor.ContextMenu.PlacementTarget = anchor;
        anchor.ContextMenu.Placement = PlacementMode.Bottom;
        anchor.ContextMenu.IsOpen = true;
    }

    private void ProxySettingsClicked(object sender, RoutedEventArgs e)
    {
        if (ImportBusy()) return;
        var selectedId = TargetSession?.Tab.Pane.Profile.Id;
        int index = workspace.Servers.FindIndex(s => s.Id == selectedId);
        if (index < 0)
        { ShowToolText(Ui.T("在连接管理器中编辑连接，在“代理服务器”页配置线路。")); return; }
        ToolsPopup.IsOpen = false;
        var profile = workspace.Servers[index];
        var jumps = workspace.Servers.Where(s => s.Id != profile.Id && s.Protocol == ProtocolKind.Ssh &&
            !s.RequiresProxy && s.Route is null or { Kind: RouteKind.Direct }).ToArray();
        var choice = Dialogs.EditNetwork(this, new(profile.Route, profile.Forwards), jumps, store.Vault,
            sender == BilateralTool ? Ui.T("双边 TCP 加速") : Ui.T("自定义加速"), profile.Endpoint, forceRelay: sender == BilateralTool,
            savedNodes: workspace.VlessNodes, manageNodes: ManageVlessFromEditor);
        if (choice == null) return;
        var next = workspace.Copy();
        next.Servers[index] = profile with { Route = choice.Route, RequiresProxy = false, Forwards = choice.Rules };
        Commit(next, Ui.F($"已保存「{profile.Name}」的网络设置，新开连接时生效。"));
    }

    private void ToolQueueClicked(object sender, RoutedEventArgs e)
    {
        if (TargetSession?.Tab is not { } tab) { ShowToolText(Ui.T("请先选择会话。")); return; }
        ToolsPopup.IsOpen = false;
        tab.Pane.OpenQueue();
    }

    private void ChooseDownloadClicked(object sender, RoutedEventArgs e)
    {
        ToolsPopup.IsOpen = false;
        var picker = new OpenFolderDialog { Title = Ui.T("选择默认下载目录") };
        if (Directory.Exists(tools.DownloadDirectory)) picker.InitialDirectory = tools.DownloadDirectory;
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (!Path.IsPathFullyQualified(picker.FolderName) || picker.FolderName.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(picker.FolderName)!).DriveType == DriveType.Network)
                throw new IOException(Ui.T("请选择本机磁盘上的目录。"));
            tools.SetPreferences(tools.Preferences with { DownloadPath = picker.FolderName });
            DownloadPath.Text = tools.DownloadDirectory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        { ShowError(Ui.T("无法更改下载目录"), ex); }
    }

    private void OpenDownloadClicked(object sender, RoutedEventArgs e)
    {
        ToolsPopup.IsOpen = false;
        try
        {
            var directory = Directory.CreateDirectory(tools.DownloadDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = false, ArgumentList = { directory.FullName } });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        { ShowError(Ui.T("无法打开下载目录"), ex); }
    }
}
