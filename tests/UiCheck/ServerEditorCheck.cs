using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Controls;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static void ToggleProxy(ServerEditor w)
    {
        w.UseProxy.IsChecked = w.UseProxy.IsChecked != true;
        w.UseProxy.RaiseEvent(new System.Windows.RoutedEventArgs(CheckBox.ClickEvent, w.UseProxy));
        w.UpdateLayout();
        if (w.Categories.SelectedIndex != 0 || w.InlineProxy.IsVisible != w.UseProxy.IsChecked)
            throw new Exception("Proxy toggle changed pages or failed to expand inline.");
    }

    private static async Task CheckServerEditor(string data, string destination)
    {
        if (JsonSerializer.Deserialize<ServerProfile>("""{"Host":"example.invalid"}""")?.EnableExecChannel != true)
            throw new Exception("Legacy profile lost monitoring.");
        var dir = Path.Combine(data, "editor-test", "Data");
        using var vault = PortableWorkspace.Create(dir, null, null).Vault;
        var store = new WorkspaceStore(dir, vault);
        var owner = new MainWindow(store) { ShowActivated = false, ShowInTaskbar = false };
        owner.Show();
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        try
        {
            var create = NextDialog<ServerEditor>(owner, "新建连接", w =>
            {
                w.ProfileName.Text = "test";
                w.Host.Text = "example.invalid";
                w.Username.Text = "demo";
                w.Notes.Text = "备注";
                w.Password.Password = secret;
                w.Exec.IsChecked = false;
                w.Categories.SelectedIndex = 2;
                var mode = w.ProxyFields.Children.OfType<ComboBox>().Single();
                mode.SelectedValue = RouteKind.Socks5;
                w.Categories.SelectedIndex = 0;
                ToggleProxy(w);
                ToggleProxy(w);
                if (mode.SelectedValue is not RouteKind.Socks5 || !w.OtherProxy.IsVisible)
                    throw new Exception("Disabling and restoring a SOCKS route replaced the original proxy type.");
                mode.SelectedValue = RouteKind.Vless;
                ToggleProxy(w);
                ToggleProxy(w);
                var link = Visuals<PasswordBox>(w.InlineProxy).Single();
                Capture(w, Path.Combine(destination, "ssh-inline.png"));
                if (!link.IsVisible || w.Password.Password != secret) throw new Exception("SSH inline link missing.");
                Press(w.Accept);
                if (!w.IsVisible || w.Categories.SelectedIndex != 0 || w.Error.Text.Length == 0)
                    throw new Exception("Invalid inline link changed the SSH page.");
                link.Password = $"vless://{Guid.NewGuid():D}@example.invalid:1234?security=none&type=tcp";
                Press(w.ProxyDetails);
                w.UpdateLayout();
                if (w.Categories.SelectedIndex != 2 || Visuals<PasswordBox>(w.ProxyFields).Single() != link)
                    throw new Exception("Proxy details lost the inline draft.");
                w.Categories.SelectedIndex = 0;
                Press(w.Accept);
                if (w.IsVisible) throw new Exception("Save failed: " + w.Error.Text);
            });
            Click(owner, "NewConnection");
            await create;
            var profile = store.Load().Servers.Single();
            var credentials = new PortableCredentials(dir, vault);
            if (profile.Notes != "备注" || profile.EnableExecChannel || profile.Route?.Kind != RouteKind.Vless ||
                credentials.Read(profile) != secret || JsonSerializer.Serialize(profile).Contains(secret)) throw new Exception("Editor save mismatch.");
            var edit = NextDialog<ServerEditor>(owner, "编辑连接", w =>
            {
                if (w.Password.Password.Length != 0 || w.Notes.Text != "备注" || w.Exec.IsChecked != false ||
                    w.UseProxy.IsChecked != true) throw new Exception("Editor reload mismatch.");
                w.Notes.Text = "changed";
                Press(w.Accept);
                if (w.IsVisible) throw new Exception("Edit failed: " + w.Error.Text);
            });
            typeof(MainWindow).GetMethod("EditServer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, [profile]);
            await edit;
            var after = store.Load().Servers.Single();
            if (after.Route != profile.Route || after.Notes != "changed" || credentials.Read(after) != secret)
                throw new Exception("Editing cleared prior credential or VLESS node.");
            foreach (int protocol in new[] { 1, 0 })
            {
                var change = NextDialog<ServerEditor>(owner, "编辑连接", w =>
                {
                    w.Protocol.SelectedIndex = protocol;
                    w.Port.Text = "2201";
                    if (protocol == 0) w.Password.Password = secret;
                    Press(w.Accept);
                    if (w.IsVisible) throw new Exception("Switch failed: " + w.Error.Text);
                });
                typeof(MainWindow).GetMethod("EditServer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, [after]);
                await change;
                after = store.Load().Servers.Single();
            }
            if (after.Protocol != ProtocolKind.Ssh || credentials.Read(after) != secret)
                throw new Exception("RDP conversion removed newly saved SSH password.");
            Console.WriteLine("PASS RDP to SSH on an unchanged custom port preserved the newly saved password.");
            Console.WriteLine("PASS classic server editor persisted notes, protected password, VLESS and Exec preference. Blank edit preserved credentials and route, legacy monitoring remains enabled.");
            await CheckRdpDisplay(owner, store, destination);
            await CheckRdpPassword(owner, store, credentials, data, destination);
        }
        finally { owner.Close(); }
    }
}
