using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static void CheckBackupDialog(Window owner, string root, string evidence)
    {
        string source = Path.Combine(root, "backup-source", "Data"), other = Path.Combine(root, "other-pc");
        string original = Path.Combine(other, "Data"), target = WorkspaceSelection.NewPath(other);
        string archive = Path.Combine(root, "终端配置.apexbak");
        string transport = Convert.ToHexString(RandomNumberGenerator.GetBytes(20)) + " 备份";
        string fixture = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var group = new ServerGroup(Guid.NewGuid(), "示例分组");
        var host = new ServerProfile(Guid.NewGuid(), "example", "example.invalid", 22, "demo") with { GroupId = group.Id };
        var ws = new Workspace { Servers = [host], Groups = [group] };
        for (int i = 1; i < 57; i++) ws.Servers.Add(host with { Id = Guid.NewGuid(), Name = $"示例 {i}" });
        using var vault = PortableWorkspace.Create(source, null, null).Vault;
        new WorkspaceStore(source, vault).Save(ws);
        new PortableCredentials(source, vault).Save(host, fixture);
        var tools = new LocalTools(source, vault);
        tools.SetSnippet(new("示例命令", "echo fixture"));
        tools.ApplyOptions(new TerminalAppearance(Size: 17), new DesktopPreferences(Scrollback: 23000));
        using var rsa = RSA.Create(2048);
        new SshKeyLibrary(source, vault).Import("fixture", Encoding.ASCII.GetBytes(rsa.ExportRSAPrivateKeyPem()), null);
        File.WriteAllText(Path.Combine(source, "unrelated.txt"), fixture);
        using var previous = PortableWorkspace.Create(original, null, null).Vault;
        var before = File.ReadAllBytes(Path.Combine(original, "connections.apx"));

        foreach (bool export in new[] { true, false })
        {
            Exception? failure = null;
            int step = 0;
            var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            tick.Tick += (_, _) =>
            {
                string title = export ? "导出配置" : step < 2 ? "导入 ApexShell 备份" : "确认导入配置";
                var w = Application.Current.Windows.OfType<Window>().SingleOrDefault(w => w.Title == title && w.IsVisible);
                if (w?.Content is not ScrollViewer { Content: StackPanel p } || !p.IsEnabled) return;
                try
                {
                    if (step == 1 && !p.Children.OfType<TextBlock>().Any(t => t.Text.Contains(export ? "不一致" : "密码错误")))
                        throw new Exception("Missing validation feedback.");
                    if (Directory.Exists(target)) throw new Exception("Imported before confirmation.");
                    if (step == 2)
                    {
                        if (!p.Children.OfType<TextBlock>().Any(t => t.Text.Contains("57 条连接"))) throw new Exception("Missing preview.");
                        Capture(w, Path.Combine(evidence, "backup-preview.png"));
                    }
                    else
                    {
                        var boxes = p.Children.OfType<PasswordBox>().ToArray();
                        boxes[0].Password = step == 0 && !export ? transport + "!" : transport;
                        if (export) boxes[1].Password = step == 0 ? "wrong" : transport;
                    }
                    var submit = p.Children.OfType<StackPanel>().SelectMany(row => row.Children.OfType<Button>()).Single(b => b.IsDefault);
                    if (++step == (export ? 2 : 3)) tick.Stop();
                    submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, submit));
                }
                catch (Exception ex) { failure = ex; tick.Stop(); w.Close(); }
            };
            tick.Start();
            try
            {
                bool ok = Dialogs.BackupDialog(owner, archive, export ? source : target, export ? new(57,1,1,1) : null);
                if (failure != null) throw failure;
                if (!ok) throw new Exception("Backup wizard failed.");
            }
            finally { tick.Stop(); }
        }
        if (WorkspaceSelection.Current(other) != target || WorkspaceSelection.Choices(other).Count() != 2 ||
            !File.ReadAllBytes(Path.Combine(original, "connections.apx")).SequenceEqual(before) ||
            File.Exists(Path.Combine(target, "unrelated.txt"))) throw new Exception("Backup isolation failed.");
        using var opened = PortableVault.Open(target, null);
        var migrated = new WorkspaceStore(target, opened).Load();
        var settings = new LocalTools(target, opened);
        if (migrated.Servers.Count != 57 || migrated.Groups.Single() != group || settings.Appearance.Size != 17 ||
            settings.Preferences.Scrollback != 23000 || settings.Snippets.Single().Text != "echo fixture" ||
            new PortableCredentials(target, opened).Read(migrated.Servers[0]) != fixture ||
            new SshKeyLibrary(target, opened).Entries.Single().Value.Name != "fixture") throw new Exception("Backup contents incomplete.");
        WorkspaceSelection.Select(original);
        if (WorkspaceSelection.Current(other) != original) throw new Exception("Switch back failed.");
        var bytes = File.ReadAllBytes(archive);
        if (new[] { fixture, transport, host.Host, "echo fixture", "workspace.key" }.Any(Encoding.UTF8.GetString(bytes).Contains))
            throw new Exception("Unencrypted data in backup.");
        using (var copy = WorkspaceBackup.Open(archive, transport))
        {
            try { copy.RestoreNew(original); throw new Exception("Overwrote existing data."); }
            catch (IOException) { }
        }
        bytes[^1] ^= 1;
        File.WriteAllBytes(archive, bytes);
        try { using var corrupt = WorkspaceBackup.Open(archive, transport); throw new Exception("Accepted corrupted backup."); }
        catch (AuthenticationTagMismatchException) { }
        Console.WriteLine("PASS encrypted backup dialogs, 57 synthetic connections, group, preferences, command, remembered password, managed SSH key, wrong password, tamper, allowlist, switch back and no overwrite.");
    }
}
