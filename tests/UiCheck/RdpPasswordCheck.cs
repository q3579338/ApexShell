using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckRdpPassword(MainWindow owner, WorkspaceStore store, PortableCredentials credentials, string data, string destination)
    {
        const string host = "rdp-auth.invalid";
        const string user = @"LAB\demo";
        string first = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        string replacement = " " + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) + " ";

        async Task<ServerProfile> Save(ServerProfile? previous, Action<ServerEditor> change)
        {
            var dialog = NextDialog<ServerEditor>(owner, Ui.T(previous == null ? "新建连接" : "编辑连接"), w =>
            {
                if (w.Password.Password.Length != 0 || w.ClearRdpPassword.IsChecked == true)
                    throw new Exception("The editor exposed a saved password or preselected removal.");
                change(w);
                Press(w.Accept);
                if (w.IsVisible) throw new Exception("RDP password edit failed: " + w.Error.Text);
            });
            if (previous == null) Click(owner, "NewConnection");
            else typeof(MainWindow).GetMethod("EditServer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, [previous]);
            await dialog;
            return store.Load().Servers.Single(s => previous == null ? s.Host == host : s.Id == previous.Id);
        }

        var profile = await Save(null, w =>
        {
            w.Protocol.SelectedIndex = 1;
            w.ProfileName.Text = "RDP fixture";
            w.Host.Text = host;
            w.Port.Text = "3395";
            w.UpdateLayout();
            if (!w.Password.IsVisible || !w.Password.IsEnabled) throw new Exception("Missing RDP password input.");
            w.Password.Password = first;
            Press(w.Accept);
            if (!w.IsVisible || string.IsNullOrWhiteSpace(w.Error.Text))
                throw new Exception("Accepted an RDP password without an account.");
            w.Username.Text = user;
            if (w.Password.Password.Length != 0) throw new Exception("Account change retained a password draft.");
            w.Password.Password = first;
        });
        if (profile.Protocol != ProtocolKind.Rdp || profile.Username != user || profile.Port != 3395 ||
            credentials.Read(profile) != first || JsonSerializer.Serialize(profile).Contains(first))
            throw new Exception("New RDP profile did not store its password separately.");
        int native = 0, embedded = 0;
        var systemLauncher = owner.OpenSystemDesktop;
        var workspaceLauncher = owner.OpenWorkspaceDesktop;
        try
        {
            owner.OpenSystemDesktop = (target, folder) =>
            {
                if (target != profile || folder != store.DirectoryPath) throw new Exception("Wrong native desktop target.");
                native++;
            };
            owner.OpenWorkspaceDesktop = (target, password) =>
            {
                if (target != profile || password != first) throw new Exception("Wrong workspace target.");
                embedded++;
                return true;
            };
            await owner.OpenServerAsync(profile);
            if (native != 1 || embedded != 0) throw new Exception("Saved profile did not default to Windows.");
            var menu = owner.Dispatcher.InvokeAsync(() =>
            {
                var dialog = owner.OwnedWindows.OfType<System.Windows.Window>().Single(w => w.IsVisible);
                try
                {
                    dialog.UpdateLayout();
                    var tree = owner.ServerTree;
                    var node = tree.Items.Cast<ServerTreeNode>().Single(n => n.Server?.Id == profile.Id);
                    owner.SelectRow((System.Windows.Controls.TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(node),
                        System.Windows.Input.ModifierKeys.None);
                    if (!owner.MenuWorkspaceDesktop.IsEnabled ||
                        owner.MenuWorkspaceDesktop.Visibility != System.Windows.Visibility.Visible)
                        throw new Exception("Missing explicit workspace desktop action.");
                    owner.MenuWorkspaceDesktop.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Click(owner, "FolderManager");
            await menu;
            if (native != 1 || embedded != 1) throw new Exception("Explicit workspace action chose the wrong launcher.");
            Console.WriteLine("PASS saved RDP defaults to native Windows, explicit workspace menu only uses embedded desktop.");
        }
        finally
        {
            owner.OpenSystemDesktop = systemLauncher;
            owner.OpenWorkspaceDesktop = workspaceLauncher;
        }
        foreach (var other in new[] { profile with { Id = Guid.NewGuid() }, profile with { Host = "other.invalid" },
            profile with { Port = 3396 }, profile with { Username = "another" }, profile with { Protocol = ProtocolKind.Ssh } })
            if (credentials.Read(other) != null) throw new Exception("RDP credential leaked across identities.");

        var node = store.Load().VlessNodes.First();
        var viaNode = await Save(profile, w =>
        {
            ToggleProxy(w);
            if (w.RdpNodeInfo.Text != Ui.T("通过 VLESS 代理连接 Windows 远程桌面（RDP）时，每次都需手动输入密码。"))
                throw new Exception("RDP editor did not explain manual sign-in.");
            Capture(w, Path.Combine(destination, "rdp-inline-new.png"));
            if (!w.Password.IsVisible || !w.KeepHint.IsVisible || !w.RdpNodeInfo.IsVisible || !w.SavedPasswordDots.IsVisible)
                throw new Exception("Turning on VLESS hid saved password status.");
            var picker = Visuals<ComboBox>(w.InlineProxy).Single(c => c.Name == "VlessNodePicker");
            picker.SelectedItem = node.Name;
            if (!picker.IsVisible || !Equals(picker.SelectedItem, node.Name)) throw new Exception("RDP node picker unavailable.");
            ToggleProxy(w);
            if (w.RdpNodeInfo.IsVisible) throw new Exception("Direct RDP showed a VLESS hint.");
            ToggleProxy(w);
            if (w.InlineLinkRow.IsVisible || !Equals(picker.SelectedItem, node.Name))
                throw new Exception("Toggling discarded the selected RDP node.");
            Capture(w, Path.Combine(destination, "rdp-inline.png"));
            Press(w.ProxyDetails);
            w.UpdateLayout();
            if (!Visuals<TextBlock>(w.ProxyFields).Any(t => t.IsVisible && t.Text == w.RdpNodeInfo.Text))
                throw new Exception("Missing sign-in hint on RDP proxy details.");
            var mode = w.ProxyFields.Children.OfType<ComboBox>().Single();
            if (!w.ProxyItem.IsVisible || mode.Items.Count != 2 || !picker.IsVisible || picker.SelectedIndex < 1)
                throw new Exception("Wrong RDP routing options.");
        });
        if (viaNode.Route != node.Route || credentials.Read(viaNode) != first)
            throw new Exception("RDP node change lost the saved credential or route.");
        viaNode = await Save(viaNode, w =>
        {
            if (!w.Password.IsVisible || !w.RdpNodeInfo.IsVisible || !w.KeepHint.IsVisible)
                throw new Exception("Incorrect proxied login fields.");
            w.Notes.Text = "edited";
        });
        if (viaNode.Route != node.Route || credentials.Read(viaNode) != first) throw new Exception("Editing lost the RDP node or password.");
        viaNode = await Save(viaNode, w =>
        {
            ToggleProxy(w);
            w.Password.Password = replacement;
            ToggleProxy(w);
            if (!w.Password.IsVisible || w.SavedPasswordDots.IsVisible || w.Password.Password != replacement) throw new Exception("RDP proxy lost typed input.");
        });
        if (credentials.Read(viaNode) != replacement || viaNode.Route != node.Route)
            throw new Exception("RDP proxy did not retain the new workspace password.");
        viaNode = await Save(viaNode, w => w.Password.Password = first);
        Console.WriteLine("PASS inline SSH/RDP proxy selection, invalid and pending link, explicit details, saved and typed RDP passwords.");
        foreach (var invalid in new[] { viaNode, profile with { Route = new(RouteKind.Socks5) } })
        {
            try { RemoteDesktop.Configuration(invalid); throw new Exception("Proxy silently exported as direct."); }
            catch (ArgumentException) { }
        }
        profile = await Save(viaNode, w =>
        {
            w.Categories.SelectedIndex = 2;
            w.ProxyFields.Children.OfType<ComboBox>().Single().SelectedIndex = 0;
        });
        if (profile.Route != null || credentials.Read(profile) != first) throw new Exception("Direct RDP restore failed.");
        Console.WriteLine("PASS RDP editor selects, retains and clears shared VLESS while preserving the workspace password.");
        var unchanged = await Save(profile, w =>
        {
            if (!w.KeepHint.IsVisible || !w.SavedPasswordDots.IsVisible) throw new Exception("Missing RDP blank-password retention hint.");
        });
        if (unchanged != profile || credentials.Read(unchanged) != first)
            throw new Exception("A blank edit changed the RDP profile or password.");
        profile = await Save(unchanged, w => w.Resolution.SelectedItem = "1600 × 900");
        if (profile.RdpDisplay != new RdpDisplaySettings(1600, 900) || credentials.Read(profile) != first)
            throw new Exception("A resolution change discarded the RDP password.");
        profile = await Save(profile, w => w.Password.Password = replacement);
        if (credentials.Read(profile) != replacement || JsonSerializer.Serialize(profile).Contains(replacement.Trim()))
            throw new Exception("RDP password replacement was lost, trimmed or copied into the profile.");
        await Task.Run(() => CheckRdpPasswordCopies(data, store.DirectoryPath, profile, first, replacement));

        profile = await Save(profile, w =>
        {
            if (!w.ClearRdpPassword.IsVisible || !w.ClearRdpPassword.IsEnabled)
                throw new Exception("Missing RDP password removal control.");
            w.Password.Password = first;
            w.ClearRdpPassword.IsChecked = true;
            if (w.SavedPasswordDots.IsVisible || w.Password.IsEnabled || w.Password.Password.Length != 0)
                throw new Exception("Clearing a saved password retained a conflicting draft.");
        });
        if (credentials.Read(profile) != null) throw new Exception("Clearing the RDP password left a credential behind.");
        var config = RemoteDesktop.Configuration(profile);
        if (!config.Contains("username:s:" + user) || config.Contains("password", StringComparison.OrdinalIgnoreCase) ||
            config.Contains(first) || config.Contains(replacement.Trim()))
            throw new Exception("Password-free .rdp configuration contained a secret or lost its username.");

        foreach (bool changeHost in new[] { true, false })
        {
            var previous = await Save(profile, w => w.Password.Password = first);
            if (credentials.Read(previous) != first) throw new Exception("RDP password was not re-saved.");
            profile = await Save(previous, w =>
            {
                w.Password.Password = replacement;
                if (changeHost) w.Host.Text = "moved.invalid";
                else w.Protocol.SelectedIndex = 0;
                if (w.Password.Password.Length != 0) throw new Exception("A new destination retained a password draft.");
            });
            if (profile.Host != "moved.invalid" || profile.Port != previous.Port ||
                profile.Protocol != (changeHost ? ProtocolKind.Rdp : ProtocolKind.Ssh) ||
                credentials.Read(previous) != null || credentials.Read(profile) != null)
                throw new Exception("Host or protocol conversion leaked a saved RDP credential.");
        }
        Console.WriteLine("PASS RDP editor account validation, separate storage, blank edit, resolution, replacement, clear, host and protocol changes, password-free .rdp output.");
    }

    private static void CheckRdpPasswordCopies(string data, string source, ServerProfile rdp, string first, string replacement)
    {
        string copied = Path.Combine(data, "rdp-copied", "Data"), restored = Path.Combine(data, "rdp-restored", "Data");
        string archive = Path.Combine(data, "rdp.apexbak");
        string transport = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        string sshPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var ssh = rdp with { Protocol = ProtocolKind.Ssh, RdpDisplay = null };
        CopyFolder(source, copied);
        using (var vault = PortableVault.Open(copied, null))
        {
            // Seed the pre-r35 SSH identity independently of the current credential implementation.
            string path = Path.Combine(copied, "ssh-credentials.apx");
            var entries = JsonFile.Read<Dictionary<string, string>>(path, vault)!;
            string identity = $"{ssh.Host}\n{ssh.Port}\n{ssh.Username}\nPassword\n";
            entries.Add($"{ssh.Id:N}/{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))}", sshPassword);
            JsonFile.Write(path, entries, vault);
            var workspace = new WorkspaceStore(copied, vault).Load();
            WorkspaceBackup.Export(copied, archive, transport, new(workspace.Servers.Count, workspace.Groups.Count, 0, 0));
        }
        using (var backup = WorkspaceBackup.Open(archive, transport)) backup.RestoreNew(restored);
        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(copied, "*", SearchOption.AllDirectories)).Append(archive);
        foreach (var path in files)
        {
            var bytes = File.ReadAllBytes(path);
            foreach (var marker in new[] { first, replacement.Trim(), sshPassword, transport })
                if (bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(marker)) >= 0 || bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(marker)) >= 0)
                    throw new Exception("Plaintext credential in portable data or encrypted backup.");
        }
        foreach (var folder in new[] { copied, restored })
        {
            using var vault = PortableVault.Open(folder, null);
            var store = new WorkspaceStore(folder, vault);
            var workspace = store.Load();
            var profile = workspace.Servers.Single(s => s.Id == rdp.Id);
            var accounts = new PortableCredentials(folder, vault);
            if (profile != rdp || accounts.Read(profile) != replacement || accounts.Read(ssh) != sshPassword)
                throw new Exception("Copied or restored workspace lost RDP or legacy SSH credentials.");
            if (folder == restored)
            {
                workspace.MoveToDeleted(new HashSet<Guid> { profile.Id }, new HashSet<Guid>());
                workspace.DeletedAt[profile.Id] = DateTimeOffset.UtcNow.AddDays(-31);
                store.Save(workspace);
                if (store.Load().DeletedServers.Any(s => s.Id == profile.Id) || accounts.Read(profile) != null)
                    throw new Exception("Expired RDP profile left a saved credential behind.");
                continue;
            }
            accounts.Forget(profile);
            if (accounts.Read(profile) != null || accounts.Read(ssh) != sshPassword)
                throw new Exception("Removing an RDP password affected a same-ID SSH account.");
            accounts.Save(profile, first);
            accounts.Forget(ssh);
            if (accounts.Read(profile) != first || accounts.Read(ssh) != null)
                throw new Exception("Removing an SSH password affected a same-ID RDP account.");
        }
        Console.WriteLine("PASS portable RDP password in copied Data and encrypted backup, no plaintext, same-ID legacy SSH isolation and expired credential removal.");
    }
}
