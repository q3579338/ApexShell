using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal sealed class VlessSummary : Border
{
    private readonly Workspace draft;
    private readonly PortableVault? vault;
    private readonly TextBlock address = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock settings = new() { Name = "VlessProtocol", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock notes = new() { Name = "VlessMemo", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock related = new() { Name = "VlessRelated", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock latency = new() { Name = "VlessLatency", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button test = new() { Name = "TestVlessLatency", Content = Ui.T("测试延迟"), Margin = new Thickness(0, 0, 10, 0) };
    private SavedVlessNode? selected;
    private CancellationTokenSource? pending;

    internal VlessSummary(Window dialog, Workspace draft, PortableVault? vault)
    {
        this.draft = draft;
        this.vault = vault;
        BorderBrush = (Brush)dialog.FindResource("ControlBorderBrush");
        BorderThickness = new Thickness(0, 1, 1, 1);
        Padding = new Thickness(12, 10, 12, 10);
        Height = 300;
        var panel = new DockPanel();
        Child = panel;
        var footer = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(test);
        footer.Children.Add(latency);
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);
        var body = new StackPanel();
        panel.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        body.Children.Add(address);
        settings.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(settings);
        void Section(string title, TextBlock field)
        {
            body.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 10, 0, 3),
                Foreground = (Brush)dialog.FindResource("TertiaryBrush") });
            body.Children.Add(field);
        }
        Section(Ui.T("备注"), notes);
        Section(Ui.T("关联服务器"), related);
        test.Click += TestLatency;
        dialog.Closed += (_, _) => pending?.Cancel();
    }

    internal void SelectNode(SavedVlessNode? node)
    {
        pending?.Cancel();
        pending = null;
        selected = node;
        test.IsEnabled = node != null;
        latency.Text = node == null ? "" : Ui.T("仅测试到节点的 TCP 连接");
        address.Text = settings.Text = notes.Text = related.Text = "";
        address.ToolTip = null;
        if (node == null) return;
        string host = node.Route.Host;
        address.Text = host.Contains(':') ? $"[{host}]:{node.Route.Port}" : $"{host}:{node.Route.Port}";
        address.ToolTip = address.Text;
        notes.Text = string.IsNullOrWhiteSpace(node.Notes) ? "—" : node.Notes;
        bool UsesNode(ServerProfile s) => s.Protocol == ProtocolKind.Ssh && s.Route == node.Route;
        var names = draft.Servers.Where(UsesNode).Select(s => $"{s.Name}  ·  {s.Endpoint}")
            .Concat(draft.DeletedServers.Where(UsesNode).Select(s => Ui.F($"{s.Name}  ·  {s.Endpoint}（回收站）")));
        related.Text = draft.VlessUsage(node) == 0 ? Ui.T("暂无关联服务器") : string.Join(Environment.NewLine, names);
        try
        {
            var stream = VlessNode.Load(node.Route, vault).Outbound["streamSettings"]!;
            string security = stream["security"]!.GetValue<string>();
            string network = stream["network"]!.GetValue<string>();
            var sni = stream[security + "Settings"]?["serverName"]?.GetValue<string>();
            settings.Text = "VLESS  ·  " + (network == "raw" ? "TCP" : network.ToUpperInvariant()) + "  ·  " +
                (security == "none" ? Ui.T("无 TLS") : security.ToUpperInvariant()) +
                (string.IsNullOrWhiteSpace(sni) ? "" : Environment.NewLine + "SNI   " + sni);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or CryptographicException or FormatException)
        {
            settings.Text = Ui.T("无法读取节点，请编辑并重新填写配置。");
            test.IsEnabled = false;
        }
    }

    private async void TestLatency(object sender, RoutedEventArgs e)
    {
        if (selected is not { } node || pending != null) return;
        using var attempt = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        pending = attempt;
        test.IsEnabled = false;
        latency.Text = Ui.T("正在测试…");
        string message;
        try
        {
            using var socket = new TcpClient();
            var timer = Stopwatch.StartNew();
            await socket.ConnectAsync(node.Route.Host, node.Route.Port, attempt.Token);
            message = $"TCP  {Math.Max(1, timer.ElapsedMilliseconds)} ms";
        }
        catch (OperationCanceledException) { message = Ui.T("连接超时"); }
        catch (Exception ex) when (ex is SocketException or ArgumentException or IOException)
        { message = Ui.T("无法连接到节点"); }
        if (pending != attempt) return;
        pending = null;
        test.IsEnabled = true;
        latency.Text = message;
    }
}
