using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal partial class ServerEditor : Window
{
    private static readonly (int Width, int Height)[] Resolutions =
    [
        (800, 600), (1024, 768), (1280, 720), (1280, 800), (1280, 1024), (1366, 768),
        (1440, 900), (1600, 900), (1680, 1050), (1920, 1080), (1920, 1200),
        (2560, 1440), (2560, 1600), (3440, 1440), (3840, 2160)
    ];

    internal void SetDisplay(RdpDisplaySettings? display)
    {
        string[] choices = [Ui.T("系统默认"), .. Resolutions.Select(r => $"{r.Width} × {r.Height}"), Ui.T("自定义")];
        Resolution.ItemsSource = choices;
        RdpFullScreen.IsChecked = display?.FullScreen == true;
        int selected = 0;
        (string Width, string Height)? draft = null;
        if (display is { Width: int width, Height: int height })
        {
            selected = Array.IndexOf(Resolutions, (width, height)) + 1;
            if (selected == 0)
            {
                selected = choices.Length - 1;
                draft = (width.ToString(), height.ToString());
            }
        }
        bool custom = false;
        Resolution.SelectionChanged += (_, _) =>
        {
            int index = Resolution.SelectedIndex;
            if (index < 0) return;
            if (custom) draft = (RdpWidth.Text, RdpHeight.Text);
            custom = index == choices.Length - 1;
            RdpWidth.IsEnabled = RdpHeight.IsEnabled = custom;
            if (custom)
            {
                // Start with the last preset when switching to custom for the first time.
                if (draft is { } previous) (RdpWidth.Text, RdpHeight.Text) = previous;
                else if (RdpWidth.Text.Length == 0) (RdpWidth.Text, RdpHeight.Text) = ("1920", "1080");
            }
            else if (index == 0) RdpWidth.Text = RdpHeight.Text = "";
            else
            {
                var size = Resolutions[index - 1];
                RdpWidth.Text = size.Width.ToString();
                RdpHeight.Text = size.Height.ToString();
            }
        };
        Resolution.SelectedIndex = selected;
    }

    internal RdpDisplaySettings? ReadDisplay()
    {
        bool fullScreen = RdpFullScreen.IsChecked == true;
        if (Resolution.SelectedIndex == 0)
            return fullScreen ? new RdpDisplaySettings(FullScreen: true) : null;
        int.TryParse(RdpWidth.Text, out int width);
        int.TryParse(RdpHeight.Text, out int height);
        var display = new RdpDisplaySettings(width, height, fullScreen);
        display.Validate();
        return display;
    }

    internal ServerEditor()
    {
        InitializeComponent();
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 10);
        Categories.SelectionChanged += (_, _) =>
        {
            FrameworkElement[] pages = [General, Terminal, Proxy, Tunnel];
            for (int i = 0; i < pages.Length; i++)
                pages[i].Visibility = i == Categories.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
            PageScroll.ScrollToTop();
            Error.Text = "";
        };
        Loaded += (_, _) => ProfileName.Focus();
    }
}

internal static partial class Dialogs
{
    internal sealed record ServerEdit(ServerProfile Profile, string? Password, bool ClearRdpPassword = false);

    internal static ServerEdit? EditServer(Window owner, ServerProfile? original, IReadOnlyList<GroupChoice> groups,
        Guid? parent, IReadOnlyList<ServerProfile> hosts, PortableVault? vault = null,
        SshKeySelection? initialKey = null, Func<Window, SshKeySelection?, SshKeySelection?>? selectKey = null,
        IReadOnlyList<SavedVlessNode>? savedNodes = null, Func<Window, SavedVlessNode?, VlessPickerUpdate?>? manageNodes = null,
        bool hasRdpPassword = false)
    {
        var w = new ServerEditor { Owner = owner, Title = original == null ? Ui.T("新建连接") : Ui.T("编辑连接") };
        w.Protocol.SelectedIndex = original?.Protocol == ProtocolKind.Rdp ? 1 : 0;
        w.SetDisplay(original?.RdpDisplay);
        w.ProfileName.Text = original?.Name ?? "";
        w.Host.Text = original?.Host ?? "";
        w.Port.Text = original?.Port.ToString() ?? "22";
        w.Notes.Text = original?.Notes ?? "";
        w.Username.Text = original?.Username ?? "";
        w.Group.ItemsSource = groups;
        w.Group.SelectedItem = groups.FirstOrDefault(x => x.Id == (original?.GroupId ?? parent)) ?? groups[0];
        w.Auth.SelectedIndex = original?.Authentication == AuthenticationKind.PrivateKey ? 1 : 0;
        w.EncodingName.ItemsSource = new[] { "utf-8", "gb2312", "gb18030", "big5", "shift_jis", "iso-8859-1" };
        w.EncodingName.Text = original?.Encoding ?? "utf-8";
        w.Exec.IsChecked = original?.EnableExecChannel ?? true;
        if (!string.IsNullOrEmpty(original?.ImportNote)) w.Warnings.Children.Add(Hint(Ui.ImportNote(original.ImportNote), "WarningBrush"));
        var selection = initialKey;
        w.KeyPath.Text = selection?.Label ?? original?.KeyPath ?? "";
        w.KeyPath.IsReadOnly = selectKey != null;
        w.Browse.Click += (_, _) =>
        {
            if (selectKey != null)
            {
                if (selectKey(w, selection) is { } chosen) { selection = chosen; w.KeyPath.Text = chosen.Label; }
                return;
            }
            var open = new OpenFileDialog { Title = Ui.T("选择 SSH 私钥"), CheckFileExists = true };
            if (open.ShowDialog(w) == true) w.KeyPath.Text = open.FileName;
        };
        var jumps = hosts.Where(x => x.Id != original?.Id && x.Protocol == ProtocolKind.Ssh &&
            x.Route is null or { Kind: RouteKind.Direct } && !x.RequiresProxy).ToArray();
        var network = BuildNetwork(w, w.ProxyFields, w.TunnelFields, new(original?.Route, original?.Forwards), jumps, vault,
            savedNodes, manageNodes: manageNodes);
        network.SetRdp(w.Protocol.SelectedIndex == 1);
        RouteKind lastProxy = RouteKind.Vless;
        void UpdateInline()
        {
            var mode = network.Mode.SelectedItem as NetworkMode;
            bool enabled = mode is { Kind: not RouteKind.Direct };
            bool vless = mode?.Kind == RouteKind.Vless;
            if (enabled) lastProxy = mode!.Kind;
            w.UseProxy.IsChecked = enabled;
            w.InlineProxy.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            w.InlineNodeRow.Visibility = vless ? Visibility.Visible : Visibility.Collapsed;
            w.InlineLinkRow.Visibility = vless && network.Picker.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            w.OtherProxy.Visibility = enabled && !vless ? Visibility.Visible : Visibility.Collapsed;
            w.OtherProxy.Text = mode?.Label ?? "";
            network.ShowInline(w, vless && w.Categories.SelectedIndex == 0);
        }
        w.Categories.SelectionChanged += (_, _) => UpdateInline();
        network.Picker.SelectionChanged += (_, _) => UpdateInline();
        w.UseProxy.Click += (_, _) =>
        {
            var kind = network.Mode.Items.OfType<NetworkMode>().Any(m => m.Kind == lastProxy)
                ? lastProxy : RouteKind.Vless;
            network.Mode.SelectedValue = w.UseProxy.IsChecked == true ? kind : RouteKind.Direct;
            w.Error.Text = "";
            if (w.UseProxy.IsChecked == true) w.InlineProxy.BringIntoView();
        };
        w.ProxyDetails.Click += (_, _) =>
        {
            w.Categories.SelectedIndex = 2;
            network.Mode.Focus();
        };

        bool Direct() => network.Mode.SelectedItem is NetworkMode { Kind: RouteKind.Direct };
        bool CanSaveRdpPassword() => vault != null && w.Protocol.SelectedIndex == 1;
        bool HasSavedRdpPassword() => CanSaveRdpPassword() && hasRdpPassword &&
            original is { Protocol: ProtocolKind.Rdp } &&
            original.Host.Equals(w.Host.Text.Trim().TrimStart('[').TrimEnd(']'), StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(w.Port.Text, out int port) && original.Port == port && original.Username == w.Username.Text.Trim();

        bool PasswordEntered()
        {
            using var input = w.Password.SecurePassword;
            return input.Length > 0;
        }

        void Update(bool changePort)
        {
            bool rdp = w.Protocol.SelectedIndex == 1, key = w.Auth.SelectedIndex == 1;
            if (changePort && w.Port.Text == (rdp ? "22" : "3389")) w.Port.Text = rdp ? "3389" : "22";
            w.GeneralItem.Content = rdp ? Ui.T("远程桌面连接") : Ui.T("SSH 连接");
            var ssh = rdp ? Visibility.Collapsed : Visibility.Visible;
            w.Auth.Visibility = w.MethodLabel.Visibility = w.SshAdvanced.Visibility = w.KeyLabel.Visibility = w.KeyRow.Visibility = ssh;
            w.TerminalItem.Visibility = w.TunnelItem.Visibility = ssh;
            UpdateInline();
            w.ConfirmDirect.Visibility = original?.RequiresProxy == true && Direct() ? Visibility.Visible : Visibility.Collapsed;
            w.RdpDisplayPanel.Visibility = rdp ? Visibility.Visible : Visibility.Collapsed;
            w.DesktopInfo.Visibility = rdp && Direct() && vault == null ? Visibility.Visible : Visibility.Collapsed;
            w.RdpPasswordInfo.Visibility = CanSaveRdpPassword() && Direct() ? Visibility.Visible : Visibility.Collapsed;
            w.RdpNodeInfo.Visibility = rdp && !Direct() ? Visibility.Visible : Visibility.Collapsed;
            w.RdpNodeInfo.Text = network.Mode.SelectedIndex < 0 ? Ui.T("远程桌面仅支持直连或 VLESS 节点，请选择连接方式。")
                : vault == null ? Ui.T("登录凭据由 Windows 远程桌面管理。")
                : Ui.T("代理连接由 Windows 提示登录。\n工作区密码仅用于直连。");
            w.KeyRow.IsEnabled = key;
            bool showPassword = rdp ? CanSaveRdpPassword() : !key;
            bool savedRdp = HasSavedRdpPassword();
            bool keepSsh = !rdp && !key && original is { Authentication: AuthenticationKind.Password, Protocol: ProtocolKind.Ssh } &&
                original.Host.Equals(w.Host.Text.Trim(), StringComparison.OrdinalIgnoreCase) && original.Port.ToString() == w.Port.Text &&
                original.Username == w.Username.Text.Trim();
            w.PasswordLabel.Visibility = w.Password.Visibility = showPassword ? Visibility.Visible : Visibility.Collapsed;
            w.ClearRdpPassword.Visibility = savedRdp ? Visibility.Visible : Visibility.Collapsed;
            w.Password.IsEnabled = !savedRdp || w.ClearRdpPassword.IsChecked != true;
            w.KeepHint.Visibility = (keepSsh || savedRdp) && w.Password.IsEnabled && !PasswordEntered()
                ? Visibility.Visible : Visibility.Collapsed;
            if (rdp && w.Categories.SelectedIndex is 1 or 3) w.Categories.SelectedIndex = 0;
        }

        void TargetChanged(bool changePort)
        {
            if (changePort || w.Protocol.SelectedIndex == 1) w.Password.Clear();
            w.ClearRdpPassword.IsChecked = false;
            Update(changePort);
        }

        w.Protocol.SelectionChanged += (_, _) => { network.SetRdp(w.Protocol.SelectedIndex == 1); TargetChanged(true); };
        network.Mode.SelectionChanged += (_, _) => Update(false);
        w.Auth.SelectionChanged += (_, _) => Update(false);
        w.Password.PasswordChanged += (_, _) => Update(false);
        w.ClearRdpPassword.Checked += (_, _) => { w.Password.Clear(); Update(false); };
        w.ClearRdpPassword.Unchecked += (_, _) => Update(false);
        w.Host.TextChanged += (_, _) => TargetChanged(false);
        w.Port.TextChanged += (_, _) => TargetChanged(false);
        w.Username.TextChanged += (_, _) => TargetChanged(false);
        Update(false);

        ServerEdit? result = null;
        w.Accept.Click += (_, _) =>
        {
            int page = 0;
            try
            {
                var address = ServerProfile.NormalizeHost(w.Host.Text);
                if (!int.TryParse(w.Port.Text, out int number) || number is < 1 or > 65535)
                    throw new ArgumentException(Ui.T("端口须在 1 到 65535 之间。"));
                string account = w.Username.Text.Trim();
                bool rdp = w.Protocol.SelectedIndex == 1;
                if ((!rdp && account.Length == 0) || account.Any(char.IsControl))
                    throw new ArgumentException(rdp ? Ui.T("用户名包含无效字符。") : Ui.T("请填写有效的 SSH 用户名。"));
                bool clearRdpPassword = HasSavedRdpPassword() && w.ClearRdpPassword.IsChecked == true;
                bool saveRdpPassword = CanSaveRdpPassword() && !clearRdpPassword && PasswordEntered();
                if (saveRdpPassword && account.Length == 0)
                {
                    w.Username.Focus();
                    throw new ArgumentException(Ui.T("保存远程桌面密码前，请填写用户名。"));
                }
                var display = rdp ? w.ReadDisplay() : null;
                bool useKey = !rdp && w.Auth.SelectedIndex == 1;
                string? key = selectKey == null ? w.KeyPath.Text.Trim() : selection?.Path;
                if (useKey && selection?.Id == null && !File.Exists(key))
                    throw new ArgumentException(Ui.T("请先选择此连接使用的私钥。"));
                page = 1;
                string encoding = rdp ? "utf-8" : TerminalEncodings.Get(w.EncodingName.Text.Trim()).WebName;
                page = 2;
                var options = network.Read();
                var note = original?.ImportNote?.Replace(FinalShellImporter.MissingKeyNote, "").Trim();
                var profile = new ServerProfile(original?.Id ?? Guid.NewGuid(),
                    string.IsNullOrWhiteSpace(w.ProfileName.Text) ? address : w.ProfileName.Text.Trim(),
                    address, number, account, (w.Group.SelectedItem as GroupChoice)?.Id,
                    useKey ? AuthenticationKind.PrivateKey : AuthenticationKind.Password, useKey ? key : null,
                    encoding, original?.ImportId, string.IsNullOrEmpty(note) ? null : note,
                    RequiresProxy: original?.RequiresProxy == true && w.ConfirmDirect.IsChecked != true && options.Route is null,
                    Protocol: rdp ? ProtocolKind.Rdp : ProtocolKind.Ssh, Route: options.Route, Forwards: options.Rules,
                    ManagedKeyId: useKey ? selection?.Id : null, Notes: string.IsNullOrWhiteSpace(w.Notes.Text) ? null : w.Notes.Text,
                    EnableExecChannel: w.Exec.IsChecked == true, RdpDisplay: display);
                result = new(profile, saveRdpPassword || (!rdp && !useKey) ? w.Password.Password : null, clearRdpPassword);
                w.DialogResult = true;
            }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException or NotSupportedException)
            {
                if (page == 2 && w.InlineLinkRow.IsVisible && ex is not DuplicateListenerException)
                {
                    network.Link.Focus();
                    w.InlineLinkRow.BringIntoView();
                }
                else w.Categories.SelectedIndex = ex is DuplicateListenerException ? 3 : page;
                w.Error.Text = ex.Message;
            }
        };
        try { return w.ShowDialog() == true ? result : null; }
        finally { w.Password.Clear(); network.Link.Clear(); }
    }
}
