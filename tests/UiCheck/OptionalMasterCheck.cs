using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckOptionalMaster(Window owner, string root)
    {
        string data = Path.Combine(root, "optional-master", "Data");
        var clickCreate = owner.Dispatcher.InvokeAsync(() =>
        {
            var dialog = Application.Current.Windows.Cast<Window>().Single(w => w.Title == "创建 ApexShell 便携工作区");
            var panel = (StackPanel)((ScrollViewer)dialog.Content).Content;
            var submit = panel.Children.OfType<StackPanel>().SelectMany(p => p.Children.OfType<Button>()).Single(b => b.IsDefault);
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, submit));
        }, DispatcherPriority.ApplicationIdle);
        var created = Dialogs.OpenPortable(data, Path.Combine(root, "empty-legacy")) ?? throw new Exception("Blank create was cancelled.");
        await clickCreate;
        using var vault = created.Vault;
        var profile = new ServerProfile(Guid.NewGuid(), "test", "127.0.0.1", 22, "tester");
        new WorkspaceStore(data, vault).Save(new Workspace { Servers = [profile] });
        var secret = Guid.NewGuid().ToString("N");
        new PortableCredentials(data, vault).Save(profile, secret);
        byte[] config = File.ReadAllBytes(Path.Combine(data, "connections.apx")), creds = File.ReadAllBytes(Path.Combine(data, "ssh-credentials.apx"));
        if (System.Text.Encoding.UTF8.GetString(creds).Contains(secret)) throw new Exception("Unprotected-mode payload contains plaintext credentials.");
        var tools = new LocalTools(data, vault);
        string master = Guid.NewGuid().ToString("N");
        string rotated = Guid.NewGuid().ToString("N");
        var options = new OptionsWindow(tools) { Owner = owner, ShowInTaskbar = false };
        options.Show();
        async Task SetMode(bool on, string next)
        {
            var action = NextDialog<Window>(options, "工作区主密码", w =>
            {
                var panel = (StackPanel)((ScrollViewer)w.Content).Content;
                panel.Children.OfType<CheckBox>().Single().IsChecked = on;
                if (on) foreach (var input in Visuals<PasswordBox>(panel)) input.Password = next;
                var save = Visuals<Button>(panel).Single(b => b.IsDefault);
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, save));
            });
            Click(options, "MasterSettings");
            await action;
        }
        void CheckStore(PortableVault opened)
        {
            if (new WorkspaceStore(data, opened).Load().Servers.Single().Id != profile.Id || new PortableCredentials(data, opened).Read(profile) != secret ||
                !config.SequenceEqual(File.ReadAllBytes(Path.Combine(data, "connections.apx"))) ||
                !creds.SequenceEqual(File.ReadAllBytes(Path.Combine(data, "ssh-credentials.apx"))))
                throw new Exception("Changing master-password protection modified the saved data.");
        }
        try
        {
            using (var first = Dialogs.OpenPortable(data, "")!.Vault) CheckStore(first);
            if (PortableVault.RequiresPassword(data)) throw new Exception("Blank setup still requires a password.");
            await SetMode(true, master);
            if (!PortableVault.RequiresPassword(data)) throw new Exception("Settings did not enable protection.");
            using (var protectedKey = PortableVault.Open(data, master)) CheckStore(protectedKey);
            try { using var bypass = PortableVault.Open(data, null); throw new Exception("Protected workspace opened without the password."); } catch (ArgumentException) { }
            await SetMode(true, rotated);
            try { using var previous = PortableVault.Open(data, master); throw new Exception("Old password still opens the rotated vault."); } catch (AuthenticationTagMismatchException) { }
            using (var valid = PortableVault.Open(data, rotated)) CheckStore(valid);
            await SetMode(false, "");
            using (var reopened = Dialogs.OpenPortable(data, "")!.Vault) CheckStore(reopened);
            string copied = Path.Combine(root, "optional-copy", "Data");
            Directory.CreateDirectory(copied);
            foreach (var file in Directory.EnumerateFiles(data)) File.Copy(file, Path.Combine(copied, Path.GetFileName(file)));
            using (var copy = PortableVault.Open(copied, null))
                if (new PortableCredentials(copied, copy).Read(profile) != secret) throw new Exception("Copied optional-mode login failed.");
            var header = File.ReadAllBytes(Path.Combine(copied, PortableVault.HeaderFile));
            header[15] ^= 0x20;
            File.WriteAllBytes(Path.Combine(copied, PortableVault.HeaderFile), header);
            try { using var corrupt = PortableVault.Open(copied, null); throw new Exception("Damaged open key was accepted."); } catch (IOException) { }
        }
        finally { options.Close(); }
        Console.WriteLine("PASS blank first-run, prompt-free reopen and folder copy; Settings enable, rotate and disable; original credentials, IDs and encrypted data stay byte-identical; locked/corrupt headers rejected.");
    }
}
