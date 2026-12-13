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
                if (w.SavedPasswordDots.IsVisible || w.KeepHint.IsVisible) throw new Exception("New SSH showed a saved password.");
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
                void CheckDots(bool expected)
                {
                    w.UpdateLayout();
                    if (w.SavedPasswordDots.IsVisible != expected || w.KeepHint.IsVisible != expected ||
                        w.SavedPasswordDots.IsHitTestVisible || w.SavedPasswordDots.Text != "••••••••")
                        throw new Exception("Wrong SSH saved-password indicator.");
                }
                CheckDots(true);
                Capture(w, Path.Combine(destination, "ssh-saved-password.png"));
                w.Password.Password = "temporary";
                CheckDots(false);
                w.Password.Clear();
                CheckDots(true);
                w.Host.Text = "other.invalid";
                CheckDots(false);
                w.Host.Text = profile.Host;
                w.Port.Text = "2200";
                CheckDots(false);
                w.Port.Text = "22";
                w.Username.Text = "other";
                CheckDots(false);
                w.Username.Text = profile.Username;
                w.Auth.SelectedIndex = 1;
                CheckDots(false);
                w.Auth.SelectedIndex = 0;
                CheckDots(true);
                if (w.Password.Password.Length != 0) throw new Exception("Decorative dots populated the SSH input.");
                w.Notes.Text = "changed";
                Press(w.Accept);
                if (w.IsVisible) throw new Exception("Edit failed: " + w.Error.Text);
            });
            typeof(MainWindow).GetMethod("EditServer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, [profile]);
            await edit;
            var after = store.Load().Servers.Single();
            if (after.Route != profile.Route || after.Notes != "changed" || credentials.Read(after) != secret)
                throw new Exception("Editing cleared prior credential or VLESS node.");
            var replacement = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var replace = NextDialog<ServerEditor>(owner, "编辑连接", w =>
            {
                w.Password.Password = replacement;
                if (w.SavedPasswordDots.IsVisible || w.KeepHint.IsVisible)
                    throw new Exception("Saved hint obscured the new password.");
                Press(w.Accept);
            });
            typeof(MainWindow).GetMethod("EditServer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, [after]);
            await replace;
            after = store.Load().Servers.Single();
            if (credentials.Read(after) != replacement) throw new Exception("SSH replacement was not saved.");
            var reopen = NextDialog<ServerEditor>(owner, "编辑连接", w =>
            {
                if (!w.SavedPasswordDots.IsVisible || !w.KeepHint.IsVisible || w.Password.Password.Length != 0)
                    throw new Exception("SSH replacement did not reopen with an empty input and saved hint.");
                w.Close();
            });
            typeof(MainWindow).GetMethod("EditServer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, [after]);
            await reopen;
            Console.WriteLine("PASS SSH replacement saved and reopened with decorative dots only.");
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
            var noPassword = after with { Id = Guid.NewGuid(), Name = "Imported without password" };
            var verifyEmpty = NextDialog<ServerEditor>(owner, Ui.T("编辑连接"), w =>
            {
                if (w.SavedPasswordDots.IsVisible || w.KeepHint.IsVisible || w.Password.Password.Length != 0)
                    throw new Exception("Unsaved SSH password indicated as saved.");
                w.Close();
            });
            typeof(MainWindow).GetMethod("EditServer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, [noPassword]);
            await verifyEmpty;
            Console.WriteLine("PASS SSH saved password indicator, no credential, endpoint, account, authentication, typed replacement and empty save.");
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
