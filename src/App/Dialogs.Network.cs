using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal static partial class Dialogs
{
    internal sealed record NetworkChoice(RouteSettings? Route, PortMapping[]? Rules);
    private sealed class DuplicateListenerException() : ArgumentException(Ui.T("同一侧有重复的监听端口。"));

    internal static NetworkChoice? EditNetwork(Window owner, NetworkChoice choice, IReadOnlyList<ServerProfile> hosts,
        PortableVault? vault = null, string? acceleration = null, string? target = null, bool forceRelay = true,
        IReadOnlyList<SavedVlessNode>? savedNodes = null, Func<Window, SavedVlessNode?, VlessPickerUpdate?>? manageNodes = null)
    {
        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 16) };
        var dialog = Create(owner, acceleration ?? Ui.T("网络与端口转发"), panel, 520);
        if (target != null) panel.Children.Add(Hint(Ui.F($"目标  {target}    ·    更改只对新连接生效，现有会话仍用原线路。"), "SecondaryBrush"));
        var fields = BuildNetwork(dialog, panel, panel, choice, hosts, vault, savedNodes, acceleration != null && forceRelay, manageNodes);
        var error = Hint("", "DangerBrush");
        panel.Children.Add(error);
        NetworkChoice? result = null;
        AddButtons(dialog, panel, Ui.T("应用"), () =>
        {
            try { result = fields.Read(); dialog.DialogResult = true; }
            catch (Exception exception) when (exception is ArgumentException or CryptographicException) { error.Text = exception.Message; }
        });
        try { return dialog.ShowDialog() == true ? result : null; }
        finally { fields.Link.Clear(); }
    }

    private sealed record NetworkMode(RouteKind Kind, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record NetworkFields(ComboBox Mode, PasswordBox Link, Func<NetworkChoice> Read, Action<bool> SetRdp,
        ComboBox Picker, Action<ServerEditor, bool> ShowInline);

    private static NetworkFields BuildNetwork(Window dialog, StackPanel panel, StackPanel tunnels, NetworkChoice choice,
        IReadOnlyList<ServerProfile> hosts, PortableVault? vault, IReadOnlyList<SavedVlessNode>? savedNodes, bool forceRelay = false,
        Func<Window, SavedVlessNode?, VlessPickerUpdate?>? manageNodes = null)
    {
        NetworkMode[] modes =
        [
            new(RouteKind.Direct, Ui.T("直连")), new(RouteKind.Http, "HTTP CONNECT"),
            new(RouteKind.Socks4, "SOCKS4"), new(RouteKind.Socks5, "SOCKS5"),
            new(RouteKind.Jump, Ui.T("SSH 跳板机")), new(RouteKind.Vless, "VLESS"),
            new(RouteKind.TcpRelay, Ui.T("双边 TCP 加速（自建中继）"))
        ];
        var selectedKind = forceRelay ? RouteKind.TcpRelay : choice.Route?.Kind ?? RouteKind.Direct;
        var mode = new ComboBox
        {
            ItemsSource = modes, SelectedValuePath = nameof(NetworkMode.Kind), SelectedValue = selectedKind
        };
        bool rdp = false;
        void SetRdp(bool value)
        {
            if (rdp == value) return;
            if (mode.SelectedValue is RouteKind current) selectedKind = current;
            rdp = value;
            var available = rdp ? modes.Where(m => m.Kind is RouteKind.Direct or RouteKind.Vless).ToArray() : modes;
            mode.ItemsSource = available;
            // An SSH-only route needs an explicit replacement. Switching back restores the draft.
            mode.SelectedItem = available.FirstOrDefault(m => m.Kind == selectedKind);
        }
        AddField(panel, Ui.T("连接方式"), mode);
        var proxy = new StackPanel();
        var host = AddText(proxy, Ui.T("代理地址"), choice.Route?.Host);
        var port = AddText(proxy, Ui.T("代理端口"), choice.Route is { Port: > 0 } route ? route.Port.ToString() : "1080");
        var user = AddText(proxy, Ui.T("代理用户名（可留空）"), choice.Route?.User);
        panel.Children.Add(proxy);
        var relay = new StackPanel();
        var priorRelay = choice.Route?.Kind == RouteKind.TcpRelay ? choice.Route : null;
        var ingress = AddText(relay, Ui.T("自建中继入口地址"), priorRelay?.Host);
        var ingressPort = AddText(relay, Ui.T("中继监听端口"), priorRelay?.Port.ToString());
        relay.Children.Add(Hint(Ui.T("请先配置中继，将 TCP 流量转发到目标 SSH 端口。SSH 和 SFTP 共用中继，并校验目标主机指纹。ApexShell 不会自动安装服务或改用直连。速度取决于线路。"), "SecondaryBrush"));
        panel.Children.Add(relay);
        var jumpBox = new StackPanel();
        var jump = new ComboBox
        {
            ItemsSource = hosts.Select(x => new GroupChoice(x.Id, $"{x.Name}   ·   {x.Username}@{x.Endpoint}")).ToArray(),
            DisplayMemberPath = nameof(GroupChoice.Label), SelectedValuePath = nameof(GroupChoice.Id), SelectedValue = choice.Route?.JumpId
        };
        AddField(jumpBox, Ui.T("已保存的直连 SSH 主机"), jump);
        if (hosts.Count == 0) jumpBox.Children.Add(Hint(Ui.T("请先保存一条可直接登录的 SSH 连接。"), "WarningBrush"));
        panel.Children.Add(jumpBox);
        var nodeBox = new StackPanel();
        var nodes = new List<SavedVlessNode>();
        var picker = new ComboBox { Name = "VlessNodePicker" };
        var pickerRow = new Grid();
        pickerRow.ColumnDefinitions.Add(new ColumnDefinition());
        pickerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pickerRow.Children.Add(picker);
        var pickerLabel = Ui.T("选择 VLESS 节点");
        AutomationProperties.SetName(picker, pickerLabel);
        var detailPicker = new Border { Child = pickerRow };
        AddField(nodeBox, pickerLabel, detailPicker);
        var nodeLink = new PasswordBox { MaxLength = 16384, ToolTip = Ui.T("VLESS 分享链接") };
        AutomationProperties.SetName(nodeLink, Ui.T("VLESS 分享链接"));
        var detailLink = new Border { Child = nodeLink };
        AddField(nodeBox, Ui.T("VLESS 分享链接"), detailLink);

        // Both pages share the same controls, including any unsubmitted masked link.
        void ShowInline(ServerEditor editor, bool inline)
        {
            if (inline == (editor.InlineNode.Child != null)) return;
            (inline ? detailPicker : editor.InlineNode).Child = null;
            (inline ? detailLink : editor.InlineLink).Child = null;
            (inline ? editor.InlineNode : detailPicker).Child = pickerRow;
            (inline ? editor.InlineLink : detailLink).Child = nodeLink;
        }
        var pasteHint = Ui.T("粘贴 vless:// 分享链接。保存后，其他连接可以直接选择这个节点。");
        var nodeHint = Hint(pasteHint, "SecondaryBrush");
        nodeBox.Children.Add(nodeHint);
        SavedVlessNode? SelectedNode() => picker.SelectedIndex > 0 ? nodes[picker.SelectedIndex - 1] : null;
        bool reloading = false;
        void ReloadNodes(IReadOnlyList<SavedVlessNode>? source, RouteSettings? selected)
        {
            nodes = (source ?? []).Where(n => n is { Route.Kind: RouteKind.Vless } &&
                !string.IsNullOrWhiteSpace(n.Name) && !n.Name.Contains("vless://", StringComparison.OrdinalIgnoreCase)).ToList();
            if (selected is { Kind: RouteKind.Vless } current && !nodes.Any(n => n.Route == current))
            {
                string hostLabel = current.Host?.Contains(':') == true ? $"[{current.Host}]" : current.Host ?? "";
                nodes.Add(new(Ui.F($"当前节点 · {hostLabel}:{current.Port}"), current));
            }
            reloading = true;
            try
            {
                picker.ItemsSource = nodes.Select(n => n.Name).Prepend(Ui.T("粘贴新链接")).ToArray();
                picker.SelectedIndex = nodes.FindIndex(n => n.Route == selected) + 1;
            }
            finally { reloading = false; }
            picker.IsEnabled = nodes.Count > 0;
            nodeHint.Text = nodes.Count == 0 ? pasteHint
                : Ui.T("选择已有节点，无需再填链接。粘贴新链接只更改当前连接，保存后其他连接也可选用。");
        }
        ReloadNodes(savedNodes, choice.Route);
        if (manageNodes != null)
        {
            var manage = new Button
            {
                Name = "ManageVlessPicker", Content = Ui.T("管理…"), ToolTip = Ui.T("VLESS 节点管理"),
                Margin = new Thickness(6, 0, 0, 0)
            };
            Grid.SetColumn(manage, 1);
            pickerRow.Children.Add(manage);
            manage.Click += (_, _) =>
            {
                if (manageNodes(dialog, SelectedNode()) is { } update) ReloadNodes(update.Nodes, update.Selected?.Route);
            };
        }
        nodeLink.PasswordChanged += (_, _) =>
        {
            if (picker.SelectedIndex <= 0) return;
            using var input = nodeLink.SecurePassword;
            if (input.Length > 0) picker.SelectedIndex = 0;
        };
        picker.SelectionChanged += (_, _) => { if (!reloading && picker.SelectedIndex > 0) nodeLink.Clear(); };
        panel.Children.Add(nodeBox);
        void Update()
        {
            var kind = (mode.SelectedItem as NetworkMode)?.Kind;
            relay.Visibility = kind == RouteKind.TcpRelay ? Visibility.Visible : Visibility.Collapsed;
            proxy.Visibility = kind is RouteKind.Http or RouteKind.Socks4 or RouteKind.Socks5 ? Visibility.Visible : Visibility.Collapsed;
            jumpBox.Visibility = kind == RouteKind.Jump ? Visibility.Visible : Visibility.Collapsed;
            nodeBox.Visibility = kind == RouteKind.Vless ? Visibility.Visible : Visibility.Collapsed;
        }
        mode.SelectionChanged += (_, _) => Update();
        Update();
        var rules = new ObservableCollection<PortMapping>(choice.Rules ?? []);
        var list = new ListBox { ItemsSource = rules, Height = panel == tunnels ? 96 : 215, Padding = new Thickness(4), BorderBrush = (System.Windows.Media.Brush)dialog.FindResource("ControlBorderBrush") };
        AddField(tunnels, Ui.T("端口转发 · 随 SSH 会话启停"), list);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var add = new Button { Content = Ui.T("添加规则") };
        var remove = new Button { Content = Ui.T("移除选中规则"), Margin = new Thickness(8, 0, 0, 0) };
        add.Click += (_, _) =>
        {
            if (AskMapping(dialog) is { } rule && !rules.Contains(rule)) rules.Add(rule);
        };
        remove.Click += (_, _) => { if (list.SelectedItem is PortMapping rule) rules.Remove(rule); };
        row.Children.Add(add);
        row.Children.Add(remove);
        tunnels.Children.Add(row);
        NetworkChoice Read()
        {
            RouteSettings? route = null;
            if (mode.SelectedItem is not NetworkMode selected || (rdp && selected.Kind is not (RouteKind.Direct or RouteKind.Vless)))
                throw new ArgumentException(rdp ? Ui.T("远程桌面仅支持直连或 VLESS 节点，请选择连接方式。")
                    : Ui.T("请在连接设置中指定网络路径或确认可以直连。"));
            var kind = selected.Kind;
            if (kind == RouteKind.Jump)
            {
                if (jump.SelectedValue is not Guid id) throw new ArgumentException(Ui.T("请选择跳板机。"));
                route = new RouteSettings(kind, JumpId: id);
            }
            else if (kind == RouteKind.Vless)
            {
                route = SelectedNode()?.Route ?? VlessNode.Parse(nodeLink.Password).Protect(vault);
            }
            else if (kind == RouteKind.TcpRelay)
            {
                if (!int.TryParse(ingressPort.Text, out int relayPort) || relayPort is < 1 or > 65535)
                    throw new ArgumentException(Ui.T("中继端口须在 1 到 65535 之间。"));
                route = new RouteSettings(kind, ServerProfile.NormalizeHost(ingress.Text), relayPort);
            }
            else if (kind != RouteKind.Direct)
            {
                if (!int.TryParse(port.Text, out int number) || number is < 1 or > 65535)
                    throw new ArgumentException(Ui.T("代理端口须在 1 到 65535 之间。"));
                route = new RouteSettings(kind, ServerProfile.NormalizeHost(host.Text), number, user.Text.Trim());
            }
            if (rdp) return new NetworkChoice(route, null);
            if (rules.GroupBy(x => (x.Port, x.Remote)).Any(x => x.Count() > 1)) throw new DuplicateListenerException();
            return new NetworkChoice(route, rules.Count == 0 ? null : rules.ToArray());
        }
        return new(mode, nodeLink, Read, SetRdp, picker, ShowInline);
    }

    private static PortMapping? AskMapping(Window owner)
    {
        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 16) };
        var dialog = Create(owner, Ui.T("添加转发规则"), panel, 450);
        var direction = new ComboBox { ItemsSource = new[] { Ui.T("本地监听 → 远端目标"), Ui.T("远端监听 → 本地目标") }, SelectedIndex = 0 };
        AddField(panel, Ui.T("方向"), direction);
        var port = AddText(panel, Ui.T("监听端口（回环地址）"), "");
        var host = AddText(panel, Ui.T("目标地址"), "127.0.0.1");
        var target = AddText(panel, Ui.T("目标端口"), "");
        var error = Hint("", "DangerBrush");
        panel.Children.Add(error);
        PortMapping? result = null;
        AddButtons(dialog, panel, Ui.T("添加"), () =>
        {
            try
            {
                if (!int.TryParse(port.Text, out int sourcePort) || !int.TryParse(target.Text, out int targetPort))
                    throw new ArgumentException(Ui.T("请填写监听和目标端口。"));
                var rule = new PortMapping(direction.SelectedIndex == 1, sourcePort, ServerProfile.NormalizeHost(host.Text), targetPort);
                rule.Validate();
                result = rule;
                dialog.DialogResult = true;
            }
            catch (ArgumentException exception) { error.Text = exception.Message; }
        });
        return dialog.ShowDialog() == true ? result : null;
    }

    public static string? AskProxyPassword(Window owner, RouteSettings settings)
    {
        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 16) };
        var dialog = Create(owner, Ui.T("代理认证"), panel, 425);
        var password = new PasswordBox();
        AddField(panel, Ui.F($"{settings.User}@{settings.Host} 的代理密码"), password);
        string? result = null;
        AddButtons(dialog, panel, Ui.T("继续"), () => { result = password.Password; password.Clear(); dialog.DialogResult = true; });
        return dialog.ShowDialog() == true ? result : null;
    }
}
