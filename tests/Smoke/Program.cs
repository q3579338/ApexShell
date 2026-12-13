using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SshWorkbench.Core;

return await Verify.RunAsync(args);

internal static partial class Verify
{
    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["fixture", string port, string fingerprint, string forward, string reverse, string proxy]:
                    try
                    {
                        await CheckFixtureAsync(int.Parse(port), fingerprint, await Console.In.ReadToEndAsync(), int.Parse(forward), int.Parse(reverse), int.Parse(proxy));
                        return 0;
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
                case ["local", string folder]:
                    CheckImport(folder);
                    return 0;
                case ["live", string host, string username, string fingerprint]:
                    Console.InputEncoding = Encoding.UTF8;
                    await CheckLiveAsync(host, username, fingerprint, await Console.In.ReadToEndAsync());
                    return 0;
                case ["files", string host, string username, string fingerprint]:
                    Console.InputEncoding = Encoding.UTF8;
                    await CheckLiveAsync(host, username, fingerprint, await Console.In.ReadToEndAsync(), testTerminals: false);
                    return 0;
                case ["saved-readonly", string host, string username, string port]:
                    await CheckSavedReadOnlyAsync(host, username, int.Parse(port));
                    return 0;
                default:
                    Console.Error.WriteLine("Usage: Smoke local <FinalShell-root> | Smoke live <host> <username> <fingerprint> | Smoke saved-readonly <host> <username> <port>");
                    return 2;
            }
        }
        catch (Exception error)
        {
            // Only test stage and exception type leave this process.
            Console.Error.WriteLine(error is VerificationException
                ? $"Verification stopped at {error.Message}"
                : $"Verification stopped: {error.GetType().Name}");
            return 1;
        }
    }

    private static void CheckImport(string realFolder)
    {
        var root = Directory.CreateTempSubdirectory("ssh-workbench-import-").FullName;
        var conn = Directory.CreateDirectory(Path.Combine(root, "fixture", "conn")).FullName;
        var group = Directory.CreateDirectory(Path.Combine(conn, "group1")).FullName;
        Write(group, "folder.json", new { id = "g", name = "运维服务器", parent_id = "" });
        var nested = Directory.CreateDirectory(Path.Combine(group, "group2")).FullName;
        Write(nested, "folder.json", new { id = "n", name = "测试环境", parent_id = "g" });
        Write(nested, "ssh_connect_config.json", new
        {
            id = "a", name = "甲", host = "127.0.0.1", port = 2222, conection_type = 100,
            user_name = "operator", parent_id = "n", terminal_encoding = "GBK", authentication_type = 2,
            password = "smoke-password-that-must-not-be-copied", secret_key_id = "foreign-key"
        });
        Write(group, "rdp_connect_config.json", new { id = "rdp", name = "桌面", host = "127.0.0.1", port = 3389, conection_type = 101 });
        Write(group, "gone_connect_config.json", new { id = "gone", name = "删除", host = "127.0.0.1", port = 22, conection_type = 100, delete_time = 1 });
        Write(group, "proxy_connect_config.json", new
        {
            id = "p", name = "带代理", host = "proxy-test.example", conection_type = 100,
            parent_id = "g", user_name = "operator", proxy_id = "saved-proxy"
        });

        var fixture = Path.Combine(root, "fixture");
        Write(fixture, "config.json", new
        {
            en_font_name = "DejaVuSansMono.ttf", font_size = 16, auto_select_tab = false,
            confirm_close = true, close_window_after_connect = false, close_to_tray = true,
            selected_cmd_group = "g2", layout = new { left_side_width = 230, center_bottom_height = 310 },
            cmd_history = new[] { new { text = "ignored-history" } },
            quick_commands = new object[]
            {
                new { id = "g2", order = 12, name = "第二组", commands = new object[] {
                    new { id = "z", order = 7, name = "同名", command = "echo b", append_cr = false },
                    new { id = "a", order = 1, name = "同名", command = "echo a\necho c\n", append_cr = true },
                    new { id = "deleted", name = "已删除", command = "ignored", delete_time = 123 },
                    new { id = "empty", name = "空命令", command = "" } } },
                new { id = "g1", order = 1, name = "第一组", commands = Array.Empty<object>() },
                new { id = "orphan", order = 0, name = "回收站", delete_time = 123, commands = new[] { new { name = "x", command = "ignored" } } }
            }
        });
        var commandSet = FinalShellCommands.Read(conn);
        Check(commandSet.Groups.Count == 2 && commandSet.Count == 2 && commandSet.Skipped == 1 &&
              commandSet.Groups[0].Name == "第一组" && commandSet.Groups[1].Id == commandSet.Selected &&
              commandSet.Groups[1].Items[0].Text == "echo a\necho c\n" && !commandSet.Groups[1].Items[1].AppendReturn &&
              commandSet.SidebarWidth == 230 && commandSet.BottomHeight == 310, "command groups, sort order, multiline, deletion and layout");
        Check(commandSet.Options is { Font: "DejaVu Sans Mono", Size: 16, AutoSelect: false, CloseOnConnect: false,
            ConfirmClose: true, CloseToTray: true }, "FinalShell font and window preferences");
        var metrics = LinuxMonitor.Parse("cpu 500 50\nmem 1000 200\ndisk 2500 1250\nnet 11 22\nup 302400\nload 0.02 0.24 0.87\nswap 500 400\nmount 2500 1250 /\nmount 5100 100 /boot\n 33 1.2 0.2 Fri Dec 11 10:11:12 2026 sample app\n");
        Check(metrics.Mounts?.Count == 2 && metrics.Uptime == 302400 && metrics.SwapFree == 400 &&
            metrics.Load == "0.02  0.24  0.87" && metrics.Processes.Count == 1, "sidebar Linux metrics and mounts");
        var detail = LinuxMonitor.Parse("cpu 500 50\nmem 1000 200\ndisk 2500 1250\nnet 50 90\nnic ens3 11 22\nnic enp0s1 39 68\nmount 512 320 /run\n 54 125.2 5.0 2048 Fri Dec  4 10:11:12 2026 sample task\n");
        Check(detail.Interfaces is [{ Name: "ens3", Received: 11 }, { Sent: 68 }] && detail.Mounts is [{ Name: "/run" }] &&
            detail.Processes is [{ Name: "sample task", StartTime: "Fri Dec 4 10:11:12 2026", ResidentBytes: 2097152, Cpu: 125.2 }],
            "per-interface counters, memory in bytes and process start time");
        var workspace = new Workspace();
        var summary = FinalShellImporter.Import(Path.Combine(root, "fixture"), workspace);
        Check(summary.Servers == 3 && summary.Groups == 2 && summary.OtherProtocols == 0 && summary.RemoteDesktops == 1, "fixture import");
        Check(workspace.Servers.Single(x => x.Name == "桌面") is { Protocol: ProtocolKind.Rdp, Port: 3389 }, "RDP import");
        var node = workspace.Servers.Single(x => x.Name == "甲");
        var nodeGroup = workspace.Groups.Single(x => x.Id == node.GroupId);
        Check(nodeGroup.Name == "测试环境" && workspace.Groups.Single(x => x.Id == nodeGroup.ParentId).Name == "运维服务器", "group hierarchy");
        Check(node.Port == 2222 && node.Authentication == AuthenticationKind.PrivateKey && node.KeyPath is null && node.Encoding == "gb2312", "saved SSH settings");
        Check(workspace.Servers.Single(x => x.Name == "带代理").RequiresProxy, "proxy guard");
        var duplicate = FinalShellImporter.Import(conn, workspace);
        Check(duplicate.Servers == 0 && duplicate.Groups == 0 && duplicate.Duplicates == 3, "repeat import");
        var store = new WorkspaceStore(Path.Combine(root, "data"));
        store.Save(workspace);
        Check(store.Load().Servers.SequenceEqual(workspace.Servers), "survives restart");
        var contents = File.ReadAllText(Path.Combine(store.DirectoryPath, "connections.json"));
        Check(!contents.Contains("smoke-password-that-must-not-be-copied", StringComparison.Ordinal) &&
              !contents.Contains("foreign-key", StringComparison.Ordinal), "no protected data imported");

        workspace.Servers.Remove(node);
        workspace.DeletedServers.Add(node);
        store.Save(workspace);
        var removed = store.Load();
        Check(FinalShellImporter.Import(conn, removed).Servers == 0 && removed.DeletedServers.Single() == node &&
              removed.Servers.Count == 2, "deleted entries survive restart and repeated import");
        var actual = new Workspace();
        var actualSummary = FinalShellImporter.Import(realFolder, actual);
        Check(actualSummary.Servers >= 1, "actual FinalShell directory");
        var actualAgain = FinalShellImporter.Import(realFolder, actual);
        Check(actualAgain.Servers == 0 && actualAgain.Groups == 0, "actual directory repeat import");
        var shortcuts = FinalShellCommands.Read(realFolder);
        Console.WriteLine(JsonSerializer.Serialize(new { Synthetic = "passed", RealFinalShell = actualSummary, Reimport = "passed",
            ShortcutGroups = shortcuts.Groups.Count, Shortcuts = shortcuts.Count, Multiline = shortcuts.Groups.Sum(g => g.Items.Count(i => i.Text.Contains('\n'))),
            shortcuts.SidebarWidth, shortcuts.BottomHeight }));
    }

    private static async Task CheckSavedReadOnlyAsync(string host, string username, int port)
    {
        var directory = WorkspaceStore.DefaultDirectory;
        var matches = new WorkspaceStore(directory).Load().Servers.Where(s => s.Host.Equals(host, StringComparison.OrdinalIgnoreCase)
            && s.Port == port && s.Username == username && s.Protocol == ProtocolKind.Ssh).ToArray();
        Check(matches.Length == 1, "one matching saved SSH profile");
        var server = matches[0] with { Forwards = [] };
        Check(server.Route is null or { Kind: RouteKind.Direct } && !server.RequiresProxy, "direct route");
        var pins = new HostPins(directory);
        Check(!string.IsNullOrEmpty(pins.Get(server.Host, server.Port)), "previously pinned host");
        var secret = new WindowsCredentials().Read(server) ?? throw new VerificationException("existing local login");
        var transport = new SshTransport(pins);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using (var terminal = await transport.OpenTerminalAsync(server, secret, _ => false, TerminalSize.Default, timeout.Token))
        {
            var output = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reading = terminal.ReadAsync(chunk =>
            {
                if (!chunk.IsEmpty) output.TrySetResult();
                return Task.CompletedTask;
            }, timeout.Token);
            try { await output.Task.WaitAsync(TimeSpan.FromSeconds(12), timeout.Token); }
            finally { terminal.Dispose(); await reading.WaitAsync(TimeSpan.FromSeconds(5)); }
            Check(true, "authenticated SSH terminal received remote output");
        }
        using var files = await transport.OpenSftpAsync(server, secret, timeout.Token);
        _ = await files.ListAsync(files.Home, timeout.Token);
        Check(true, "authenticated SFTP home listing");
    }

    private static async Task CheckLiveAsync(string host, string username, string fingerprint, string secret, bool testTerminals = true)
    {
        Check(secret.Length > 0 && fingerprint.StartsWith("SHA256:", StringComparison.Ordinal), "live credentials");
        var root = Directory.CreateTempSubdirectory("ssh-workbench-live-").FullName;
        var server = new ServerProfile(Guid.NewGuid(), "OVH", ServerProfile.NormalizeHost(host), 22, username);
        var pins = new HostPins(root);
        var transport = new SshTransport(pins);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(145));
        var token = deadline.Token;
        bool Approve(HostIdentity identity) => identity.Fingerprint.Equals(fingerprint, StringComparison.Ordinal);

        if (testTerminals)
        {
            using var first = await transport.OpenTerminalAsync(server, secret, Approve, TerminalSize.Default, token, "ssh-ed25519");
            Check(true, "first SSH login");
            using var second = await transport.OpenTerminalAsync(server, secret, Approve, new TerminalSize(96, 26, 0, 0), token, "ssh-ed25519");
            Check(true, "second SSH login");
            await Task.WhenAll(VerifyShellAsync(first, token), VerifyShellAsync(second, token));
            Check(true, "independent terminal input and output");
            Check(pins.Get(host, 22) == fingerprint, "host pinned");
            var rejected = false;
            try
            {
                var changed = new HostPins(Path.Combine(root, "changed"));
                changed.Verify(new HostIdentity(host, 22, "ssh-ed25519", "SHA256:" + new string('A', 43)), _ => true);
                using var unexpected = await new SshTransport(changed).OpenTerminalAsync(
                    server, secret, _ => true, TerminalSize.Default, token, "ssh-ed25519");
            }
            catch (HostPinException error) when (error.PreviousFingerprint is not null) { rejected = true; }
            Check(rejected, "changed host rejected");
        }
        else pins.Verify(new HostIdentity(host, 22, "ssh-ed25519", fingerprint), _ => true);

        using var files = await transport.OpenSftpAsync(server, secret, token, "ssh-ed25519");
        Check(true, "SFTP authentication and subsystem");
        _ = await files.ListAsync(files.Home, token);
        Check(true, "SFTP home listing");
        var temporary = RemoteFiles.Combine(files.Home, $".ssh-workbench-test-{Guid.NewGuid():N}");
        var uploadPath = RemoteFiles.Combine(temporary, "上传 验证.bin");
        var renamedPath = RemoteFiles.Combine(temporary, "重命名 验证.bin");
        var local = Path.Combine(root, "upload.bin");
        var roundtrip = Path.Combine(root, "download.bin");
        var bytes = RandomNumberGenerator.GetBytes(37139);
        await File.WriteAllBytesAsync(local, bytes, token);
        bool created = false;
        try
        {
            await files.CreateDirectoryAsync(temporary, token);
            created = true;
            Check(true, $"isolated remote test directory {temporary}");
            await files.UploadAsync(local, uploadPath, replace: false, token);
            Check(true, "SFTP upload completed");
            var remote = await files.ListAsync(temporary, token);
            Check(remote.Any(entry => entry.Name == "上传 验证.bin" && entry.Size == bytes.Length), "uploaded UTF-8 filename");
            await files.RenameAsync(uploadPath, renamedPath, token);
            Check(true, "SFTP rename completed");
            await files.DownloadAsync(renamedPath, roundtrip, replace: false, token);
            var received = await File.ReadAllBytesAsync(roundtrip, token);
            Check(SHA256.HashData(bytes).SequenceEqual(SHA256.HashData(received)), "SFTP content hashes equal");
            var reused = RandomNumberGenerator.GetBytes(9807);
            await File.WriteAllBytesAsync(local, reused, token);
            await files.UploadAsync(local, renamedPath, replace: true, token);
            await files.DownloadAsync(renamedPath, roundtrip, replace: true, token);
            var replacement = await File.ReadAllBytesAsync(roundtrip, token);
            Check(reused.SequenceEqual(replacement), "SFTP replace");
        }
        finally
        {
            if (created)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                foreach (var file in new[] { uploadPath, renamedPath })
                    if (await files.ExistsAsync(file, cleanup.Token)) await files.RemoveAsync(file, directory: false, cleanup.Token);
                await files.RemoveAsync(temporary, directory: true, cleanup.Token);
                Check(true, "isolated remote test files removed");
            }
        }

        var testVault = new WindowsCredentials($"SshWorkbench-Test-{Guid.NewGuid():N}");
        try
        {
            const string sample = "smoke-test-only-not-a-real-password";
            testVault.Save(server, sample);
            Check(testVault.Read(server) == sample, "Windows credential vault");
            Check(testVault.Read(server with { Port = 2222 }) is null, "credential endpoint isolation");
        }
        finally { testVault.Forget(server); }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            SSH = testTerminals ? "passed" : "not exercised in this run", ConcurrentTerminals = testTerminals ? 2 : 0,
            UntamperedHost = "matched previously trusted OpenSSH fingerprint",
            SFTP = "list, create directory, upload, rename, download, replace and sha256 passed",
            RemoteCleanup = "passed", WindowsCredentials = "verified and test credential removed"
        }));
    }

    private static async Task VerifyShellAsync(TerminalSession terminal, CancellationToken token)
    {
        var marker = "WORKBENCH_" + Guid.NewGuid().ToString("N");
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new StringBuilder();
        var read = terminal.ReadAsync(bytes =>
        {
            output.Append(Encoding.UTF8.GetString(bytes.Span));
            if (output.ToString().Replace("\r", "", StringComparison.Ordinal).Contains("\n" + marker + "\n", StringComparison.Ordinal))
                seen.TrySetResult();
            return Task.CompletedTask;
        }, token);
        terminal.Send($" unset HISTFILE; printf '\\n%s\\n' '{marker}'\n");
        try
        {
            await seen.Task.WaitAsync(TimeSpan.FromSeconds(16), token);
        }
        finally
        {
            terminal.Dispose();
            await read.WaitAsync(TimeSpan.FromSeconds(6));
        }
    }

    private static void Write(string folder, string name, object payload) =>
        File.WriteAllText(Path.Combine(folder, name), JsonSerializer.Serialize(payload));

    private static void Check(bool ok, string operation)
    {
        if (!ok) throw new VerificationException(operation);
        Console.WriteLine($"PASS {operation}");
    }

    private sealed class VerificationException(string stage) : Exception(stage);
}
