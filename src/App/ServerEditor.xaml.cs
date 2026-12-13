using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal partial class ServerEditor : Window
{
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
    internal sealed record ServerEdit(ServerProfile Profile, string? Password);

    internal static ServerEdit? EditServer(Window owner, ServerProfile? original, IReadOnlyList<GroupChoice> groups,
        Guid? parent, IReadOnlyList<ServerProfile> hosts, PortableVault? vault = null,
        SshKeySelection? initialKey = null, Func<Window, SshKeySelection?, SshKeySelection?>? selectKey = null,
        IReadOnlyList<SavedVlessNode>? savedNodes = null, Func<Window, SavedVlessNode?, VlessPickerUpdate?>? manageNodes = null)
    {
        var w = new ServerEditor { Owner = owner, Title = original == null ? Ui.T("新建连接") : Ui.T("编辑连接") };
        w.Protocol.SelectedIndex = original?.Protocol == ProtocolKind.Rdp ? 1 : 0;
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
        w.ConfirmDirect.Visibility = original?.RequiresProxy == true ? Visibility.Visible : Visibility.Collapsed;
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
        w.UseProxy.IsChecked = network.Mode.SelectedIndex > 0;
        network.Mode.SelectionChanged += (_, _) => w.UseProxy.IsChecked = network.Mode.SelectedIndex > 0;
        w.UseProxy.Click += (_, _) =>
        {
            if (w.UseProxy.IsChecked != true) { network.Mode.SelectedIndex = 0; return; }
            w.Categories.SelectedIndex = 2;
            if (network.Mode.SelectedIndex == 0) network.Mode.SelectedIndex = (int)RouteKind.Vless;
            network.Mode.Focus();
        };

        void Update(bool changePort)
        {
            bool rdp = w.Protocol.SelectedIndex == 1, key = w.Auth.SelectedIndex == 1;
            if (changePort && w.Port.Text == (rdp ? "22" : "3389")) w.Port.Text = rdp ? "3389" : "22";
            w.GeneralItem.Content = rdp ? Ui.T("远程桌面连接") : Ui.T("SSH 连接");
            var ssh = rdp ? Visibility.Collapsed : Visibility.Visible;
            w.Auth.Visibility = w.MethodLabel.Visibility = w.Advanced.Visibility = w.KeyLabel.Visibility = w.KeyRow.Visibility = ssh;
            w.TerminalItem.Visibility = w.ProxyItem.Visibility = w.TunnelItem.Visibility = ssh;
            w.DesktopInfo.Visibility = rdp ? Visibility.Visible : Visibility.Collapsed;
            w.KeyRow.IsEnabled = key;
            w.PasswordLabel.Visibility = w.Password.Visibility = !rdp && !key ? Visibility.Visible : Visibility.Collapsed;
            w.KeepHint.Visibility = !rdp && !key && original is { Authentication: AuthenticationKind.Password, Protocol: ProtocolKind.Ssh } &&
                original.Host.Equals(w.Host.Text.Trim(), StringComparison.OrdinalIgnoreCase) && original.Port.ToString() == w.Port.Text &&
                original.Username == w.Username.Text.Trim() && w.Password.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (rdp) w.Categories.SelectedIndex = 0;
        }
        w.Protocol.SelectionChanged += (_, _) => Update(true);
        w.Auth.SelectionChanged += (_, _) => Update(false);
        w.Password.PasswordChanged += (_, _) => Update(false);
        w.Host.TextChanged += (_, _) => Update(false);
        w.Port.TextChanged += (_, _) => Update(false);
        w.Username.TextChanged += (_, _) => Update(false);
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
                    throw new ArgumentException(Ui.T("请填写有效的 SSH 用户名。"));
                bool useKey = !rdp && w.Auth.SelectedIndex == 1;
                string? key = selectKey == null ? w.KeyPath.Text.Trim() : selection?.Path;
                if (useKey && selection?.Id == null && !File.Exists(key))
                    throw new ArgumentException(Ui.T("请先选择此连接使用的私钥。"));
                page = 1;
                string encoding = rdp ? "utf-8" : TerminalEncodings.Get(w.EncodingName.Text.Trim()).WebName;
                page = 2;
                var options = rdp ? new NetworkChoice(null, null) : network.Read();
                var note = original?.ImportNote?.Replace(FinalShellImporter.MissingKeyNote, "").Trim();
                var profile = new ServerProfile(original?.Id ?? Guid.NewGuid(),
                    string.IsNullOrWhiteSpace(w.ProfileName.Text) ? address : w.ProfileName.Text.Trim(),
                    address, number, account, (w.Group.SelectedItem as GroupChoice)?.Id,
                    useKey ? AuthenticationKind.PrivateKey : AuthenticationKind.Password, useKey ? key : null,
                    encoding, original?.ImportId, string.IsNullOrEmpty(note) ? null : note,
                    RequiresProxy: original?.RequiresProxy == true && w.ConfirmDirect.IsChecked != true && options.Route is null,
                    Protocol: rdp ? ProtocolKind.Rdp : ProtocolKind.Ssh, Route: options.Route, Forwards: options.Rules,
                    ManagedKeyId: useKey ? selection?.Id : null, Notes: string.IsNullOrWhiteSpace(w.Notes.Text) ? null : w.Notes.Text,
                    EnableExecChannel: w.Exec.IsChecked == true);
                result = new(profile, rdp || useKey ? null : w.Password.Password);
                w.DialogResult = true;
            }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException or NotSupportedException)
            {
                w.Categories.SelectedIndex = ex is DuplicateListenerException ? 3 : page;
                w.Error.Text = ex.Message;
            }
        };
        try { return w.ShowDialog() == true ? result : null; }
        finally { w.Password.Clear(); network.Link.Clear(); }
    }
}
