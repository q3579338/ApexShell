using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal static partial class Dialogs
{
    private static SavedVlessNode? EditVlessNode(Window owner, Workspace draft, SavedVlessNode? previous, PortableVault? vault)
    {
        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
        var dialog = Create(owner, previous == null ? Ui.T("新增 VLESS 节点") : Ui.T("编辑 VLESS 节点"),
            panel, Math.Min(560, SystemParameters.WorkArea.Width - 24));

        static StackPanel Field(Panel parent, string label, Control input)
        {
            var cell = new StackPanel();
            AddField(cell, label, input, 7);
            parent.Children.Add(cell);
            return cell;
        }
        static Grid Pair(Panel parent, string leftLabel, Control left, string rightLabel, Control right, double ratio = 1)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new() { Width = new GridLength(ratio, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new());
            Field(row, leftLabel, left).Margin = new Thickness(0, 0, 6, 0);
            var second = Field(row, rightLabel, right);
            second.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(second, 1);
            parent.Children.Add(row);
            return row;
        }
        static ComboBox Choice(string name, params (string Key, string Label)[] choices) => new()
        {
            Name = name, ItemsSource = choices.Select(x => new { x.Key, x.Label }).ToArray(),
            DisplayMemberPath = "Label", SelectedValuePath = "Key", SelectedIndex = 0
        };

        var name = new TextBox { Name = "VlessName", Text = previous?.Name ?? "", MaxLength = 100 };
        var notes = new TextBox { Name = "VlessNotes", Text = previous?.Notes ?? "", MaxLength = 1024 };
        Pair(panel, Ui.T("节点名称"), name, Ui.T("备注"), notes);
        var link = new PasswordBox { Name = "VlessLink", MaxLength = 16385 };
        var parse = new Button { Name = "VlessParse", Content = Ui.T("解析填入"), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
        var import = new DockPanel();
        DockPanel.SetDock(parse, Dock.Right);
        import.Children.Add(parse);
        import.Children.Add(link);
        AddField(panel, Ui.T("粘贴 VLESS 分享链接自动填入，或直接填写下方配置"), import);

        var details = new StackPanel();
        panel.Children.Add(details);
        var host = new TextBox { Name = "VlessHost", Text = previous?.Route.Host ?? "" };
        var port = new TextBox { Name = "VlessPort", Text = (previous?.Route.Port ?? 443).ToString() };
        Pair(details, Ui.T("节点地址"), host, Ui.T("端口"), port, 3);
        var userId = new PasswordBox { Name = "VlessUserId" };
        var encryption = new TextBox { Name = "VlessEncryption", Text = "none" };
        Pair(details, Ui.T("用户标识（UUID）"), userId, Ui.T("加密方式"), encryption, 2);
        var transport = Choice("VlessTransport", ("tcp", "TCP / RAW"), ("ws", "WebSocket (WS)"),
            ("grpc", "gRPC"), ("xhttp", "XHTTP"), ("httpupgrade", "HTTPUpgrade"));
        var security = Choice("VlessSecurity", ("none", Ui.T("无")), ("tls", "TLS"), ("reality", "REALITY"));
        Pair(details, Ui.T("传输方式"), transport, Ui.T("安全设置"), security);
        var flow = Choice("VlessFlow", ("", Ui.T("无")), ("xtls-rprx-vision", "xtls-rprx-vision"),
            ("xtls-rprx-vision-udp443", "xtls-rprx-vision-udp443"));
        var flowRow = Field(details, Ui.T("流控（flow）"), flow);
        var path = new TextBox { Name = "VlessPath", Text = "/" };
        var httpHost = new TextBox { Name = "VlessHttpHost" };
        var httpRow = Pair(details, Ui.T("路径"), path, "Host", httpHost);
        var xhttpMode = new TextBox { Name = "VlessXhttpMode", Text = "auto" };
        var xhttpRow = Field(details, Ui.T("XHTTP 模式"), xhttpMode);
        var grpc = new StackPanel();
        details.Children.Add(grpc);
        var service = new TextBox { Name = "VlessServiceName" };
        var authority = new TextBox { Name = "VlessAuthority" };
        Pair(grpc, Ui.T("服务名称（serviceName）"), service, "Authority", authority);
        var grpcMode = Choice("VlessGrpcMode", ("gun", "gun"), ("multi", "multi"));
        AddField(grpc, Ui.T("gRPC 模式"), grpcMode, 7);
        var sni = new TextBox { Name = "VlessSni" };
        var fp = new TextBox { Name = "VlessFp" };
        var secureRow = Pair(details, Ui.T("服务器名称（SNI）"), sni, Ui.T("指纹（fp）"), fp);
        var alpn = new TextBox { Name = "VlessAlpn" };
        var tlsRow = Field(details, Ui.T("ALPN（用逗号分隔）"), alpn);
        var reality = new StackPanel();
        details.Children.Add(reality);
        var pbk = new TextBox { Name = "VlessPbk" };
        var sid = new TextBox { Name = "VlessSid" };
        Pair(reality, Ui.T("公钥（pbk）"), pbk, Ui.T("短 ID（sid）"), sid, 2);
        var spx = new TextBox { Name = "VlessSpx" };
        var pqv = new TextBox { Name = "VlessPqv" };
        Pair(reality, "SpiderX (spx)", spx, "ML-DSA-65 (pqv)", pqv);

        string Network() => (string)transport.SelectedValue;
        string Security() => (string)security.SelectedValue;
        void UpdateFields()
        {
            void Show(UIElement row, bool visible) => row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            Show(flowRow, Network() == "tcp");
            Show(httpRow, Network() is "ws" or "xhttp" or "httpupgrade");
            Show(xhttpRow, Network() == "xhttp");
            Show(grpc, Network() == "grpc");
            Show(secureRow, Security() is "tls" or "reality");
            Show(tlsRow, Security() == "tls");
            Show(reality, Security() == "reality");
        }
        transport.SelectionChanged += (_, _) => UpdateFields();
        security.SelectionChanged += (_, _) => UpdateFields();
        UpdateFields();

        var error = Hint("", "DangerBrush");
        error.Name = "VlessError";
        panel.Children.Add(error);
        void ShowError(string message)
        {
            error.Text = message;
            dialog.UpdateLayout();
            error.BringIntoView();
        }
        static bool NodeError(Exception ex) => ex is ArgumentException or CryptographicException or FormatException or InvalidOperationException or IOException;
        VlessNode? original = null, source = null;
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool modified = false;
        details.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => modified = true));
        details.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => modified = true));
        userId.PasswordChanged += (_, _) => modified = true;
        void Fill(VlessNode node)
        {
            var form = VlessForm.From(node);
            options = form.Options;
            string Get(string key, string fallback = "") => options.TryGetValue(key, out var value) && value.Length > 0 ? value : fallback;
            host.Text = form.Host;
            port.Text = form.Port.ToString();
            userId.Password = form.UserId;
            encryption.Text = Get("encryption", "none");
            var type = Get("type", "tcp").ToLowerInvariant();
            transport.SelectedValue = type == "raw" ? "tcp" : type;
            security.SelectedValue = Get("security", "none").ToLowerInvariant();
            flow.SelectedValue = Get("flow");
            path.Text = Get("path", "/");
            httpHost.Text = Get("host");
            xhttpMode.Text = type == "xhttp" ? Get("mode", "auto") : "auto";
            service.Text = Get("serviceName");
            authority.Text = Get("authority");
            grpcMode.SelectedValue = type == "grpc" ? Get("mode", "gun") : "gun";
            sni.Text = Get("sni");
            fp.Text = Get("fp");
            alpn.Text = Get("alpn");
            pbk.Text = Get("pbk");
            sid.Text = Get("sid");
            spx.Text = Get("spx");
            pqv.Text = Get("pqv");
            source = node;
            modified = false;
        }
        if (previous != null)
        {
            try { Fill(original = VlessNode.Load(previous.Route, vault)); }
            catch (Exception ex) when (NodeError(ex))
            {
                error.Text = Ui.T("无法读取原配置。可只改名称和备注，或重新粘贴链接或填写配置。");
            }
        }

        bool ParseLink()
        {
            try
            {
                Fill(VlessNode.Parse(link.Password));
                link.Clear();
                error.Text = "";
                return true;
            }
            catch (Exception ex) when (NodeError(ex))
            {
                link.SelectAll();
                ShowError(ex is ArgumentException ? ex.Message : Ui.T("请检查节点名称和分享链接。"));
                return false;
            }
        }
        link.PasswordChanged += (_, _) =>
        {
            using var value = link.SecurePassword;
            parse.IsEnabled = value.Length > 0;
            details.IsEnabled = !parse.IsEnabled;
        };
        parse.Click += (_, _) => ParseLink();
        DataObject.AddPastingHandler(link, (_, _) => link.Dispatcher.InvokeAsync(() =>
        {
            if (dialog.IsVisible && parse.IsEnabled) ParseLink();
        }));

        VlessNode ReadDetails()
        {
            if (!int.TryParse(port.Text, out int number) || number is < 1 or > 65535)
                throw new ArgumentException(Ui.T("端口须在 1 到 65535 之间。"));
            var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Set(string key, string value) { if (value.Length > 0) next[key] = value; }
            Set("type", Network());
            Set("security", Security());
            Set("encryption", encryption.Text);
            Set("headerType", options.GetValueOrDefault("headerType", ""));
            if (Network() == "tcp") Set("flow", (string)flow.SelectedValue);
            if (Network() is "ws" or "xhttp" or "httpupgrade")
            {
                Set("path", path.Text);
                Set("host", httpHost.Text);
                if (Network() == "xhttp") Set("mode", xhttpMode.Text);
            }
            if (Network() == "grpc")
            {
                Set("serviceName", service.Text);
                Set("authority", authority.Text);
                Set("mode", (string)grpcMode.SelectedValue);
            }
            if (Security() is "tls" or "reality")
            {
                Set("sni", sni.Text);
                Set("fp", fp.Text);
            }
            if (Security() == "tls")
            {
                Set("allowInsecure", options.GetValueOrDefault("allowInsecure", ""));
                Set("alpn", alpn.Text);
            }
            if (Security() == "reality")
            {
                Set("pbk", pbk.Text);
                Set("sid", sid.Text);
                Set("spx", spx.Text);
                Set("pqv", pqv.Text);
            }
            return new VlessForm(host.Text, number, userId.Password, next).ToNode();
        }

        RouteSettings ReadRoute()
        {
            // Sharing depends on the exact protected route, including for metadata-only edits.
            if (!modified && previous != null && source == original) return previous.Route;
            var node = !modified && source != null ? source : ReadDetails();
            if (previous != null && original != null && JsonNode.DeepEquals(original.Outbound, node.Outbound))
                return previous.Route;
            return node.Protect(vault);
        }
        SavedVlessNode? result = null;
        AddButtons(dialog, panel, Ui.T("确定"), () =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name.Text))
                {
                    name.Focus();
                    ShowError(Ui.T("请输入节点名称。"));
                    return;
                }
                if (name.Text.Contains("vless://", StringComparison.OrdinalIgnoreCase) || notes.Text.Contains("vless://", StringComparison.OrdinalIgnoreCase))
                {
                    ShowError(Ui.T("请将分享链接粘贴到专用输入框，避免在名称或备注中显示。"));
                    return;
                }
                if (parse.IsEnabled && !ParseLink()) return;
                var node = new SavedVlessNode(name.Text.Trim(), ReadRoute(), notes.Text.Trim());
                if (previous == null) draft.AddVlessNode(node);
                else
                {
                    int used = draft.VlessUsage(previous);
                    if (previous.Route != node.Route && used > 0 &&
                        ConfirmChoice(dialog, Ui.F($"更改节点配置会影响 {used} 条连接（含回收站），下次连接时生效。是否继续？"),
                            Ui.T("编辑 VLESS 节点")) != MessageBoxResult.Yes) return;
                    draft.ReplaceVlessNode(previous, node);
                }
                result = node;
                dialog.DialogResult = true;
            }
            catch (Exception ex) when (NodeError(ex))
            {
                ShowError(ex is ArgumentException ? ex.Message : Ui.T("请检查节点名称和分享链接。"));
            }
        }, primaryFirst: true);
        dialog.Loaded += (_, _) => name.Focus();
        try { return dialog.ShowDialog() == true ? result : null; }
        finally { link.Clear(); userId.Clear(); }
    }
}
