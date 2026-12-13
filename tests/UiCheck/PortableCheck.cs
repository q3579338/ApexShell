using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static void CopyFolder(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string path in Directory.GetFiles(source)) File.Copy(path, Path.Combine(destination, Path.GetFileName(path)));
        foreach (string folder in Directory.GetDirectories(source)) CopyFolder(folder, Path.Combine(destination, Path.GetFileName(folder)));
    }

    private static void CheckGroupRetention(string root)
    {
        var dir = Path.Combine(root, "group-expiry", "Data");
        using var vault = PortableWorkspace.Create(dir, null, null).Vault;
        var store = new WorkspaceStore(dir, vault);
        var accounts = new PortableCredentials(dir, vault);
        var folder = new ServerGroup(Guid.NewGuid(), "Test");
        var nested = new ServerGroup(Guid.NewGuid(), "Nested", folder.Id);
        var server = new ServerProfile(Guid.NewGuid(), "Test", "test.invalid", 22, "demo", nested.Id);
        var unrelated = server with { Id = Guid.NewGuid(), GroupId = null };
        var next = new Workspace { Groups = [folder, nested], Servers = [server, unrelated] };
        var token = Guid.NewGuid().ToString();
        accounts.Save(server, token);
        accounts.Save(unrelated, token);
        var none = new HashSet<Guid>();
        var group = new HashSet<Guid> { folder.Id };
        next.MoveToDeleted(none, group);
        store.Save(next);
        var loaded = store.Load();
        if (loaded.RestoreDeleted(none, group) != 3 || !loaded.Servers.Contains(server) || accounts.Read(server) != token)
            throw new Exception("Portable trash did not retain the original profile.");
        loaded.MoveToDeleted(none, group);
        var old = DateTimeOffset.UtcNow.AddDays(-31);
        foreach (var id in loaded.DeletedAt.Keys.ToArray()) loaded.DeletedAt[id] = old;
        store.Save(loaded);
        var after = store.Load();
        if (after.DeletedServers.Count != 0 || after.DeletedGroups.Count != 0 || accounts.Read(server) != null ||
            accounts.Read(unrelated) != token || after.Servers.Single() != unrelated)
            throw new Exception("Folder expiration did not isolate its records by ID.");
        Console.WriteLine("PASS portable folder restore retains login, 30-day expiry clears only the expired profile.");
    }

    private static void CheckPortableFiles(string testRoot)
    {
        CheckGroupRetention(testRoot);
        string source = Path.Combine(testRoot, "first portable"), data = Path.Combine(source, "Data");
        string target = Path.Combine(testRoot, "移动后的工作区"), copied = Path.Combine(target, "Data");
        string legacy = Path.Combine(testRoot, "old-settings");
        string pass = Convert.ToHexString(RandomNumberGenerator.GetBytes(20)) + " 主密码 ";
        string secret = " 登录 " + Convert.ToHexString(RandomNumberGenerator.GetBytes(18)) + " ";
        var host = new ServerProfile(Guid.NewGuid(), "portable-demo", "example.invalid", 22, "demo");
        var privatePath = Path.Combine(source, "keys", "demo.pem");
        Directory.CreateDirectory(Path.GetDirectoryName(privatePath)!);
        File.WriteAllText(privatePath, "fixture path only");
        var keyHost = host with { Id = Guid.NewGuid(), Authentication = AuthenticationKind.PrivateKey, KeyPath = privatePath };
        var vless = VlessNode.Parse($"vless://{Guid.NewGuid():D}@example.invalid:443?security=tls").Protect();
        var other = host with { Id = Guid.NewGuid(), Route = vless };
        var group = new ServerGroup(Guid.NewGuid(), "portable-group");
        var workspace = new Workspace { Servers = [host, keyHost, other], Groups = [group] };
        for (int i = 0; i < 54; i++) workspace.Servers.Add(host with { Id = Guid.NewGuid(), Name = "fixture-" + i, GroupId = group.Id });
        new WorkspaceStore(legacy).Save(workspace);
        var pin = new HostIdentity(host.Host, host.Port, "ssh-ed25519", "synthetic-fingerprint");
        new HostPins(legacy).Verify(pin, _ => true);
        var oldTools = new LocalTools(legacy);
        oldTools.Remember("portable-history");
        oldTools.SetSnippet(new("portable-command", "fixture-command"));
        oldTools.RecordVisit(host.Id);
        var plan = new TransferPlan(Guid.NewGuid(), false, Path.Combine(testRoot, "target.txt"), "/fixture.txt", false, 2, 123, null, null);
        using (var journal = new TransferJournal(legacy, host)) journal.Save(plan);
        var oldPasswords = new WindowsCredentials("ApexShell-Portable-UiCheck-" + Guid.NewGuid().ToString("N"));
        try
        {
            oldPasswords.Save(host, secret);
            oldPasswords.Save(keyHost, "fixture-key-passphrase");
            var created = PortableWorkspace.Create(data, pass, legacy, oldPasswords);
            using (created.Vault)
                if (created.MigrationResult?.Contains("57 条连接，其中 2 条") != true) throw new Exception("Unexpected portable migration count.");
            if (oldPasswords.Read(host) != secret) throw new Exception("Migration modified its source.");
        }
        finally { oldPasswords.Forget(host); oldPasswords.Forget(keyHost); }
        CopyFolder(source, target);
        using var unlocked = PortableVault.Open(copied, pass);
        var accounts = new PortableCredentials(copied, unlocked);
        var loaded = new WorkspaceStore(copied, unlocked).Load();
        var movedKey = loaded.Servers.Single(s => s.Id == keyHost.Id);
        if (!PortableWorkspace.IsInitialized(copied) || loaded.Servers.Count != 57 || loaded.Groups.Single() != group ||
            accounts.Read(host) != secret || accounts.Read(host with { Username = "another-user" }) != null ||
            movedKey.KeyPath != Path.Combine(target, "keys", "demo.pem") || !File.Exists(movedKey.KeyPath) ||
            accounts.Read(movedKey) != "fixture-key-passphrase" || VlessNode.Load(loaded.Servers[2].Route!, unlocked).Host != "example.invalid")
            throw new Exception("Copied workspace data or credential binding failed.");
        var movedPins = new HostPins(copied, unlocked);
        if (!movedPins.Verify(pin, null) || movedPins.Verify(pin with { Fingerprint = "mismatch" }, _ => true)) throw new Exception("Moved pin integrity failed.");
        var movedTools = new LocalTools(copied, unlocked);
        if (movedTools.History.Single() != "portable-history" || movedTools.Snippets.Single().Text != "fixture-command" ||
            movedTools.LastVisit(host.Id) != oldTools.LastVisit(host.Id)) throw new Exception("Portable commands or settings did not travel.");
        using (var journal = new TransferJournal(copied, host, unlocked))
            if (journal.Restore(out int errors).Single().Plan != plan || errors != 0) throw new Exception("Copied transfer journal failed.");

        try { using var invalid = PortableVault.Open(copied, pass + "wrong"); throw new Exception("Accepted an incorrect password."); }
        catch (AuthenticationTagMismatchException) { }
        foreach (var file in Directory.GetFiles(copied, "*", SearchOption.AllDirectories))
        {
            string text = Encoding.UTF8.GetString(File.ReadAllBytes(file));
            if (new[] { pass, secret, host.Host, "fixture-command", "portable-history", "fixture-key-passphrase" }.Any(text.Contains))
                throw new Exception("Found plaintext in portable workspace.");
        }
        string filePath = Path.Combine(copied, "ssh-credentials.apx");
        var bytes = File.ReadAllBytes(filePath);
        var damaged = bytes.ToArray();
        damaged[^1] ^= 1;
        File.WriteAllBytes(filePath, damaged);
        try { accounts.Save(host, "replacement"); throw new Exception("Overwrote an altered credentials file."); }
        catch (IOException) { }
        if (!File.ReadAllBytes(filePath).SequenceEqual(damaged)) throw new Exception("Changed a rejected file.");
        File.WriteAllBytes(filePath, bytes);
        accounts.Forget(host);
        if (accounts.Read(host) != null || accounts.Read(movedKey) == null) throw new Exception("Credential removal was not scoped.");
        string partial = Directory.CreateDirectory(Path.Combine(testRoot, "partial-copy")).FullName;
        File.Copy(filePath, Path.Combine(partial, "ssh-credentials.apx"));
        try { PortableWorkspace.Create(partial, pass, null); throw new Exception("Reinitialized partial portable data."); }
        catch (IOException) { }
        using (var lease = PortableWorkspace.AcquireFolder(target))
        {
            try { using var second = PortableWorkspace.AcquireFolder(target); throw new Exception("Allowed a concurrent workspace writer."); }
            catch (IOException) { }
        }
        Console.WriteLine("PASS portable copy with 57 synthetic profiles, scoped legacy SSH migration, relative private key, pins, VLESS, shortcuts, history and queue; wrong password, tamper, incomplete copy and duplicate writer handled.");
    }

    private static void CheckMasterDialog(string testRoot)
    {
        string path = Path.Combine(testRoot, "wizard", "Data"), legacy = Path.Combine(testRoot, "empty-legacy");
        string master = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        foreach (bool create in new[] { true, false })
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            int step = 0;
            Exception? failure = null;
            timer.Tick += (_, _) =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().SingleOrDefault(w => w.Title.Contains("ApexShell 便携工作区"));
                if (dialog == null || !dialog.IsVisible || dialog.Content is not ScrollViewer { Content: StackPanel panel } || !panel.IsEnabled) return;
                try
                {
                    var inputs = panel.Children.OfType<PasswordBox>().ToArray();
                    var submit = panel.Children.OfType<StackPanel>().SelectMany(row => row.Children.OfType<Button>()).Single(b => b.IsDefault);
                    if (step == 0)
                    {
                        if (!create) panel.Children.OfType<CheckBox>().Single().IsChecked = true;
                        inputs[0].Password = create ? master : master + "!";
                        if (create) inputs[1].Password = master + "!";
                    }
                    else
                    {
                        string expected = create ? "两次输入" : "主密码不正确";
                        if (!panel.Children.OfType<TextBlock>().Any(t => t.Text.Contains(expected))) throw new Exception("Missing master-password validation feedback.");
                        if (!create && !PortableVault.RequiresPassword(path)) throw new Exception("Wrong password disabled protection.");
                        foreach (var box in inputs) box.Password = master;
                        timer.Stop();
                    }
                    step++;
                    submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, submit));
                }
                catch (Exception ex) { failure = ex; timer.Stop(); dialog.Close(); }
            };
            timer.Start();
            try
            {
                var session = Dialogs.OpenPortable(path, legacy);
                if (failure != null) throw failure;
                using var key = session?.Vault ?? throw new Exception("Master-password dialog failed.");
                if (step != 2) throw new Exception("Master-password dialog skipped validation.");
            }
            finally { timer.Stop(); }
        }
        if (PortableVault.RequiresPassword(path)) throw new Exception("Verified unlock did not honor the explicit disable option.");
        using var reopened = Dialogs.OpenPortable(path, legacy)!.Vault;
        Console.WriteLine("PASS first-run master-password confirmation, rejection on wrong password, unlock and explicit one-time removal.");
    }

    private static async Task CheckCopiedLogin(string testRoot, ServerProfile host, string fingerprint, string secret)
    {
        string source = Path.Combine(testRoot, "signin-source", "Data"), copied = Path.Combine(testRoot, "signin-copied", "Data");
        string master = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        using (var key = PortableWorkspace.Create(source, master, null).Vault)
        {
            var sourceStore = new WorkspaceStore(source, key);
            sourceStore.Save(new Workspace { Servers = [host] });
            new HostPins(source, key).Verify(new(host.Host, host.Port, "ssh-ed25519", fingerprint), _ => true);
            var original = new MainWindow(sourceStore) { ShowActivated = false, ShowInTaskbar = false };
            original.Show();
            var paneOnSource = (SessionPane)typeof(MainWindow).GetMethod("CreateSession", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(original, [host])!;
            try
            {
                var accounts = new PortableCredentials(source, key);
                foreach (string entered in new[] { secret + "wrong", secret })
                {
                    bool rememberInFolder = false;
                    var typePassword = original.Dispatcher.InvokeAsync(() =>
                    {
                        var dialog = original.OwnedWindows.OfType<Window>().Single(w => w.Title == "SSH 登录");
                        try
                        {
                            var panel = (StackPanel)((ScrollViewer)dialog.Content).Content;
                            var remember = panel.Children.OfType<CheckBox>().Single();
                            rememberInFolder = remember.IsChecked == true && remember.Content.ToString()!.Contains("便携文件夹");
                            panel.Children.OfType<PasswordBox>().Single().Password = entered;
                            var send = panel.Children.OfType<StackPanel>().SelectMany(row => row.Children.OfType<Button>()).Single(b => b.IsDefault);
                            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, send));
                        }
                        finally { if (dialog.IsVisible) dialog.DialogResult = false; }
                    }, DispatcherPriority.ApplicationIdle);
                    await paneOnSource.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(12));
                    await typePassword;
                    bool success = entered == secret;
                    if (!rememberInFolder || (paneOnSource.ActiveShell != null) != success || accounts.Read(host) != (success ? secret : null))
                        throw new Exception("Portable remember-on-success handling failed.");
                }
            }
            finally { paneOnSource.Close(); original.Close(); }
        }
        string archive = Path.Combine(testRoot, "signin.apexbak");
        string transfer = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await Task.Run(() =>
        {
            WorkspaceBackup.Export(source, archive, transfer, new(1, 0, 0, 0));
            using var restored = WorkspaceBackup.Open(archive, transfer);
            if (!restored.ProtectedWorkspace) throw new Exception("Missing workspace password.");
            restored.RestoreNew(copied);
        });
        Console.WriteLine("PASS encrypted backup restored a password-protected workspace for independent SSH/SFTP sign-in.");
        using var opened = PortableVault.Open(copied, master);
        var store = new WorkspaceStore(copied, opened);
        var window = new MainWindow(store) { ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        var profile = store.Load().Servers.Single();
        var createPane = typeof(MainWindow).GetMethod("CreateSession", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var pane = (SessionPane)createPane.Invoke(window, [profile])!;
        bool unexpectedlyPrompted = false;
        var guard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        guard.Tick += (_, _) =>
        {
            foreach (var prompt in window.OwnedWindows.OfType<Window>().Where(w => w.Title == "SSH 登录").ToArray())
            { unexpectedlyPrompted = true; prompt.DialogResult = false; }
        };
        guard.Start();
        try
        {
            await pane.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(12));
            for (int i = 0; i < 70 && pane.FileGrid.Items.Count == 0; i++) await Task.Delay(80);
            if (unexpectedlyPrompted || pane.ActiveShell == null || pane.FileGrid.Items.Count != 2) throw new Exception("Copied-folder automatic SSH/SFTP login failed.");
        }
        finally { guard.Stop(); pane.Close(); window.Close(); }
        Console.WriteLine("PASS copied portable folder authenticated the loopback SSH terminal and loaded its SFTP directory without a server-password prompt.");

        string desktop = DesktopName();
        if (!desktop.StartsWith("SshWorkbenchTest-", StringComparison.Ordinal)) return;
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false), ArgumentList = { "--copied-login", "--desktop", desktop }
        };
        using var fresh = Process.Start(start) ?? throw new Exception("Could not start the clean sign-in process.");
        await fresh.StandardInput.WriteLineAsync(copied);
        await fresh.StandardInput.WriteLineAsync(master);
        fresh.StandardInput.Close();
        await fresh.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        if (fresh.ExitCode != 0) throw new Exception("Independent copied-folder SSH/SFTP login failed.");
        Console.WriteLine("PASS failed SSH login saved nothing; successful interactive login wrote portable credentials; a fresh process received only the copied path and master password and authenticated SSH/SFTP.");
    }

    private static async Task<int> CopiedLoginInFreshProcess()
    {
        try
        {
            string? path = Console.ReadLine(), master = Console.ReadLine();
            if (path == null || master == null) return 1;
            var temp = new DirectoryInfo(path);
            if (temp.Name != "Data" || temp.Parent?.Name != "signin-copied" || temp.Parent.Parent is not { } root ||
                !root.Name.StartsWith("ssh-workbench-ui-", StringComparison.Ordinal) ||
                !string.Equals(root.Parent?.FullName, Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)) return 2;
            using var key = PortableVault.Open(path, master);
            var profile = new WorkspaceStore(path, key).Load().Servers.Single();
            if (profile is not { Host: "127.0.0.1", Username: "demo", Authentication: AuthenticationKind.Password, Route: null, Forwards: null }) return 3;
            var password = new PortableCredentials(path, key).Read(profile);
            if (password == null) return 4;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(9));
            var transport = new SshTransport(new HostPins(path, key));
            using var shell = await transport.OpenTerminalAsync(profile, password, _ => false, TerminalSize.Default, timeout.Token);
            using var sftp = await transport.OpenSftpAsync(profile, password, timeout.Token);
            var files = await sftp.ListAsync("/", timeout.Token);
            return files.Any(f => f.Name == "sample.txt") ? 0 : 5;
        }
        catch { return 6; }
    }
}
