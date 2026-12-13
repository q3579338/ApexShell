using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexShell.Bridge;
using SshWorkbench.Core;

// All data, including the RSA key and every credential, is generated in a unique test directory.
internal static partial class Program
{
    private const string Master = "fixture-master-only", Password = "fixture-login-only", Backup = "fixture-backup-only";
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);
    private static readonly string[] Slots = ["workspace.key", "connections.apx", "ssh-credentials.apx", "ssh-keys.apx",
        "host-keys.apx", "local-tools.apx", "command-library.apx", "window.apx", "recent.apx"];
    private static int checks;

    private static void Check(bool value, string description)
    {
        if (!value) throw new Exception("FAIL " + description);
        checks++;
    }

    private static void Reject<T>(Action operation, string description) where T : Exception
    {
        try { operation(); }
        catch (T) { checks++; return; }
        throw new Exception("Unexpected success: " + description);
    }

    private static JsonElement Call(WorkspaceHost host, string method, object? args = null)
    {
        var result = host.Handle(method, JsonSerializer.SerializeToElement(args ?? new { }, Wire));
        var state = JsonSerializer.SerializeToElement(result, Wire);
        var raw = state.GetRawText();
        Check(!new[] { Master, Password, Backup, "BEGIN RSA PRIVATE KEY", "sensitive-route", "fixture-history" }.Any(raw.Contains),
            "secret-free response " + method);
        return state;
    }

    private static string Id(JsonElement state) => state.GetProperty("id").GetString()!;
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static string Snapshot(string path) => string.Join("|", Directory.EnumerateFiles(path).Order().Select(Hash));

    private static void Main(string[] args)
    {
        if (args is ["/args-from:stdin"])
        {
            // Synthetic client for the IPC fixture. No network and no actual RDP binary.
            var input = Console.In.ReadToEnd();
            Console.WriteLine(new string('x', 100000));
            Console.Error.WriteLine(new string('x', 100000));
            Environment.ExitCode = input == "/v:[2001:db8::1]:3390\n/u:demo\n/cert:deny\n/size:1440x900\n/p:fixture only\n" ? 0 : 1;
            return;
        }
        var root = Directory.CreateTempSubdirectory("apex-portable-check-").FullName;
        try
        {
            var pem = Path.Combine(root, "fixture.pem");
            using (var rsa = RSA.Create(2048)) File.WriteAllText(pem, rsa.ExportRSAPrivateKeyPem());
            Imports.Run(root, pem);
            CommandImportChecks.Run();
            CommandHistoryChecks.Run();
            ProfileParity.Run();
            DesktopToolsChecks.Run();
            ConnectionClipboardChecks(root);
            ImportPreferencesChecks.Run();
            FinalShellKeyChecks.Run(root);
            Paths(root);
            LegacySelection(root);
            Network(root);
            var app = Path.Combine(root, "app");
            string primary;
            using (var host = new WorkspaceHost(app))
            {
                primary = NewWorkspace(host, app, pem);
                var original = Snapshot(Path.Combine(app, primary));
                RoundTrip(host, root, app, pem, primary);
                LegacyCommands(host, root, app);
                Check(Snapshot(Path.Combine(app, primary)) == original, "original workspace untouched after all restores");
                Call(host, "workspace.switch", new { id = primary, password = Master });
                Check(host.Workspace.Servers.Count == 3, "switch back");
            }
            using (var restarted = new WorkspaceHost(app))
            {
                var state = Call(restarted, "workspace.state");
                Check(!state.GetProperty("unlocked").GetBoolean() && Id(state) == primary, "locked restart and selected marker");
                Check(state.GetProperty("servers").GetArrayLength() == 0 && state.GetProperty("commands").GetArrayLength() == 0,
                    "locked metadata only");
                Call(restarted, "workspace.unlock", new { id = primary, password = Master });
                Check(restarted.Workspace.Servers.Count == 3, "persisted workspace");
            }
            Console.WriteLine($"PASS {checks} synthetic checks; no network or desktop used.");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Network(string root)
    {
        using var host = new WorkspaceHost(Path.Combine(root, "network"));
        var original = Call(host, "workspace.create", new { name = "Network" });
        var parent = Id(Call(host, "group.save", new { name = "Parent" }).GetProperty("groups")[0]);
        var group = Id(Call(host, "group.save", new { name = "Child", parentId = parent }).GetProperty("groups")[1]);
        Guid Add(string name, string? groupId = null, string protocol = "ssh")
        {
            Call(host, "server.save", new { name, protocol, groupId, host = "demo.invalid", username = "demo", password = Password });
            return host.Workspace.Servers.Last().Id;
        }
        var jump = Add("Jump", group);
        var via = Add("Via");
        var desktop = Add("Desktop", group, "rdp");
        var target = Add("Target", group);
        var link = "vless://sensitive-route@127.0.0.1:32001?type=grpc&mode=multi&serviceName=demo&security=tls&sni=example.invalid";
        var parsed = Call(host, "node.parse", new { link });
        Check(parsed.GetProperty("options").GetProperty("serviceName").GetString() == "demo", "parse node without returning identity");
        Reject<ArgumentException>(() => Call(host, "node.parse", new { link = link + "&security=none" }), "duplicate node option");
        var state = Call(host, "node.save", new { name = "Shared", link });
        var node = Id(state.GetProperty("nodes")[0]);
        Reject<ArgumentException>(() => Call(host, "node.save", new { name = "Shared", link }), "duplicate node name");
        Call(host, "server.save", new { id = via, network = new { kind = "jump", jumpId = jump } });
        Reject<ArgumentException>(() => Call(host, "server.save", new { id = via, network = new { kind = "jump", jumpId = via } }), "self jump");
        Reject<ArgumentException>(() => Call(host, "server.save", new { id = desktop, network = new { kind = "jump", jumpId = jump } }), "RDP jump");
        Reject<ArgumentException>(() => Call(host, "group.delete", new { id = parent, includeChildren = true }), "external jump dependency");
        Reject<ArgumentException>(() => Call(host, "server.delete", new { serverIds = new[] { target, jump } }), "batch delete jump conflict");
        Reject<ArgumentException>(() => Call(host, "node.apply", new { id = node, serverIds = new[] { target, jump } }), "batch edit jump conflict");
        Check(host.Workspace.Servers.Count == 4 && host.Workspace.Servers.Last().Route == null, "batch failure does not change other rows");
        Call(host, "server.delete", new { serverIds = new[] { jump, via } });
        Reject<ArgumentException>(() => Call(host, "trash.restore", new { ids = new[] { via } }), "restore without deleted jump");
        Call(host, "trash.restore", new { ids = new[] { jump, via } });
        Check(host.Workspace.Servers.Single(s => s.Id == via).Route?.JumpId == jump, "restore linked jump selection");
        var rule = new PortMapping(false, 15432, "localhost", 5432);
        Reject<ArgumentException>(() => Call(host, "server.save", new { id = target, forwards = new[] { rule, rule } }), "duplicate rule");
        Reject<ArgumentException>(() => Call(host, "server.save", new { id = target, forwards = new[] { rule with { Port = 0 } } }), "invalid listen port");
        Reject<ArgumentException>(() => Call(host, "server.save", new { id = desktop, forwards = new[] { rule } }), "RDP forward");
        state = Call(host, "server.save", new { id = target, forwards = new[] { rule, rule with { Remote = true } }, enableExecChannel = false, encoding = "gb18030" });
        var version = state.GetProperty("servers").EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == target).GetProperty("version").GetString();
        var snapshot = JsonSerializer.SerializeToElement(new { serverId = target, expectedVersion = version });
        host.CheckConnectionVersion(snapshot);
        state = Call(host, "node.apply", new { id = node, serverIds = new[] { target, desktop } });
        Reject<InvalidOperationException>(() => host.CheckConnectionVersion(snapshot), "stale route");
        Check(state.GetProperty("nodes")[0].GetProperty("usage").GetInt32() == 2 &&
            host.Workspace.Servers.Single(s => s.Id == target) is { EnableExecChannel: false, Forwards.Length: 2, Encoding: "gb18030" }, "batch preserves settings");
        Reject<ArgumentException>(() => Call(host, "node.clear", new { serverIds = new[] { desktop, via } }), "cannot silently clear another route");
        Reject<ArgumentException>(() => Call(host, "node.save", new { id = node, details = new { host = "other.invalid", port = 443 } }), "no implicit identity reuse");
        Call(host, "server.delete", new { id = desktop });
        Call(host, "server.save", new { id = via, network = new { kind = "direct" } });
        state = Call(host, "group.delete", new { id = parent, includeChildren = true });
        Check(state.GetProperty("trash").GetArrayLength() == 2 && host.Workspace.Servers.Count == 1, "subtree and separate older deletion");
        Reject<ArgumentException>(() => Call(host, "node.delete", new { id = node }), "deleted connections still own node");
        state = Call(host, "node.save", new { id = node, confirmedUsage = 2, details = new { host = "127.0.0.1", port = 32001,
            options = new { type = "ws", security = "tls", path = "/fixture" } } });
        var newNode = Id(state.GetProperty("nodes")[0]);
        Check(newNode != node && host.Workspace.VlessUsage(host.Workspace.VlessNodes.Single()) == 2, "node edit updates deleted associations");
        Call(host, "group.save", new { name = "Parent" });
        Reject<ArgumentException>(() => Call(host, "trash.restore", new { ids = new[] { parent } }), "conflict blocks entire restore");
        Check(host.Workspace.DeletedServers.Count == 3, "no partial restore");
        Call(host, "group.save", new { id = host.Workspace.Groups.Single().Id, name = "Other" });
        Call(host, "trash.restore", new { ids = new[] { parent } });
        Check(host.Workspace.DeletedServers.Single().Id == desktop && host.Workspace.Servers.Single(s => s.Id == target).GroupId.ToString() == group,
            "group restored without unrelated earlier removal");
        Call(host, "trash.restore", new { ids = new[] { desktop } });
        Check(host.Workspace.Servers.All(s => host.Credentials.Read(s) == Password), "no password loss");
        Call(host, "node.clear", new { serverIds = new[] { desktop, target } });
        Call(host, "node.delete", new { id = newNode });
        Call(host, "server.save", new { id = via, network = new { kind = "vless", link } });
        Check(host.Workspace.VlessNodes.Count == 1, "inline link added to library");
        Call(host, "workspace.lock");
        var reopened = Call(host, "workspace.unlock", new { id = Id(original) });
        var retained = Id(reopened.GetProperty("nodes")[0]);
        Call(host, "node.details", new { id = retained });
        Check(host.Workspace.Servers.Single(s => s.Id == target).Forwards?.Length == 2, "tunnels kept through restart");
        Console.WriteLine("PASS node masking, atomic assignment, jump protection, tunnels, trash recovery and saved identities.");
    }

    private static void LegacySelection(string root)
    {
        var app = Path.Combine(root, "selection");
        var data = Path.Combine(app, "Data");
        using (var vault = PortableVault.Create(data, null))
        {
            PortableCredentials.Create(data, vault);
            new WorkspaceStore(data, vault).Save(new Workspace());
        }
        var malformed = Path.Combine(app, "Data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(malformed);
        foreach (string slot in Slots.Take(3)) File.WriteAllBytes(Path.Combine(malformed, slot), [0]);
        Directory.CreateDirectory(Path.Combine(app, "Data-unrelated"));
        File.WriteAllText(Path.Combine(app, ".apexshell-workspace"), "../Data");
        using var host = new WorkspaceHost(app);
        var state = Call(host, "workspace.state");
        Check(Id(state) == "Data" && state.GetProperty("workspaces").GetArrayLength() == 1, "desktop Data folder and invalid marker");
        Call(host, "workspace.unlock", new { id = "Data" });
        Check(host.Workspace.Servers.Count == 0, "desktop Data opened");
        Reject<IOException>(() => { using var duplicate = new WorkspaceHost(app); }, "duplicate writer");
        Console.WriteLine("PASS original Data folder, malformed workspace isolation, marker validation and single writer.");
    }

    private static void Paths(string root)
    {
        string native = Path.Combine(root, "keys", "fixture.key");
        foreach (string relative in new[] { "keys/fixture.key", @"keys\fixture.key" })
            Check(WorkspaceStore.ResolvePath(root, relative) == native, "relative path separators");
        Check(WorkspaceStore.StorePath(root, native) == @"keys\fixture.key", "legacy relative credential identity");
        foreach (string foreign in new[] { @"C:\fixture\key", "C:/fixture/key", @"\\example.invalid\fixture\key", "/home/fixture/key" })
            Check(WorkspaceStore.ResolvePath(root, foreign) == foreign, "external path preserved");
        foreach (string invalid in new[] { @"..\fixture", "../fixture", @"nested\..\../fixture", "C:fixture" })
            Reject<IOException>(() => WorkspaceStore.ResolvePath(root, invalid), "relative path outside root");
        Console.WriteLine("PASS native and foreign paths, mixed separators, out-of-root rejection.");
    }

    private static string NewWorkspace(WorkspaceHost host, string app, string pem)
    {
        Check(Call(host, "workspace.state").GetProperty("workspaces").GetArrayLength() == 0, "empty app");
        Reject<InvalidOperationException>(() => Call(host, "server.save"), "locked access");
        Reject<ArgumentException>(() => Call(host, "workspace.create", new { password = "short" }), "short master password");
        Reject<IOException>(() => Call(host, "workspace.unlock", new { id = "../Data" }), "foreign workspace id");
        var current = Call(host, "workspace.create", new { name = "工作区", password = Master });
        var id = Id(current);
        Check(current.GetProperty("workspaces")[0].GetProperty("protected").GetBoolean(), "protected workspace");
        var group = Id(Call(host, "group.save", new { name = "Group" }).GetProperty("groups")[0]);
        var child = Id(Call(host, "group.save", new { name = "Child", parentId = group }).GetProperty("groups")[1]);
        Reject<ArgumentException>(() => Call(host, "group.save", new { id = group, parentId = child }), "cycle");
        Reject<ArgumentException>(() => Call(host, "group.delete", new { id = group }), "nonempty group");
        Call(host, "group.save", new { id = group, name = "Renamed" });
        Call(host, "server.save", new { name = "Fixture", host = "[2001:db8::1]", username = "fixture", groupId = child, password = Password });
        var ssh = host.Workspace.Servers.Single();
        Check(ssh.Port == 22 && ssh.Host == "2001:db8::1" && host.Credentials.Read(ssh) == Password, "SSH credential");
        Reject<IOException>(() => Call(host, "workspace.password", new { current = "wrong", remove = true }), "wrong old password");
        Reject<ArgumentException>(() => Call(host, "workspace.password", new { current = Master, password = "" }), "no silent removal");
        Call(host, "workspace.password", new { current = Master, password = "demo-rotated" });
        var cleared = Call(host, "workspace.password", new { current = "demo-rotated", remove = true });
        Check(!cleared.GetProperty("workspaces")[0].GetProperty("protected").GetBoolean(), "explicit removal");
        Call(host, "workspace.password", new { password = Master });
        Check(host.Credentials.Read(ssh) == Password, "master rotation keeps existing SSH authentication");
        var renamed = Call(host, "server.save", new { id = ssh.Id, name = "Renamed", password = "", groupId = group });
        Check(renamed.GetProperty("servers")[0].GetProperty("hasPassword").GetBoolean() && host.Credentials.Read(ssh) == Password,
            "preserve saved password");
        Call(host, "group.delete", new { id = child });
        Reject<ArgumentException>(() => Call(host, "server.save", new { id = ssh.Id, port = 65536 }), "bad port");
        Reject<ArgumentException>(() => Call(host, "server.save", new { id = ssh.Id, managedKeyId = Guid.NewGuid() }), "missing key");
        Reject<ArgumentException>(() => Call(host, "server.save", new { id = ssh.Id, authentication = "privateKey" }), "private key required");
        Reject<ArgumentException>(() => Call(host, "server.save", new { protocol = "rdp", host = "fixture.invalid", password = Password }),
            "RDP password requires account");
        Call(host, "server.save", new { id = ssh.Id, host = "fixture.invalid" });
        Check(!host.Credentials.HasPassword(ssh) && !host.Credentials.HasPassword(host.Workspace.Servers.Single()), "host change drops password");
        Call(host, "server.save", new { id = ssh.Id, password = Password });
        Call(host, "server.save", new { id = ssh.Id, clearPassword = true });
        Check(!host.Credentials.HasPassword(host.Workspace.Servers.Single()), "explicit password removal");
        Call(host, "server.save", new { id = ssh.Id, password = Password });
        var credentialsPath = Path.Combine(app, id, "ssh-credentials.apx");
        var savedCredentials = File.ReadAllBytes(credentialsPath);
        File.WriteAllBytes(credentialsPath, [1, 2, 3]);
        try
        {
            Reject<IOException>(() => Call(host, "server.save", new { id = ssh.Id, name = "Failed", password = Password }),
                "corrupt credential write");
            Check(host.Workspace.Servers.Single().Name == "Renamed", "failed save preserves in-memory workspace");
        }
        finally { File.WriteAllBytes(credentialsPath, savedCredentials); }
        Call(host, "workspace.unlock", new { id, password = Master });
        Check(host.Workspace.Servers.Single().Name == "Renamed" && host.Credentials.HasPassword(host.Workspace.Servers.Single()),
            "failed credential save rolls back profile on disk");
        var rdpState = Call(host, "server.save", new { name = "Desktop", protocol = "rdp", host = "desktop.invalid",
            username = @"fixture\user", password = Password, rdpDisplay = new { width = 1280, height = 800, fullScreen = true } });
        var rdp = host.Workspace.Servers[1];
        Check(rdpState.GetProperty("servers")[1].GetProperty("rdpDisplay").GetProperty("fullScreen").GetBoolean() &&
            rdp.Port == 3389 && host.Credentials.Read(rdp) == Password, "RDP username, password and size");
        Reject<ArgumentException>(() => Call(host, "server.save", new { id = rdp.Id, rdpDisplay = new { width = 42 } }), "invalid RDP size");
        var key = Id(Call(host, "key.import", new { path = pem, name = "Fixture key" }).GetProperty("keys")[0]);
        Call(host, "server.save", new { name = "Managed", host = "key.invalid", username = "fixture", managedKeyId = key });
        Check(host.Workspace.Servers[2].Authentication == AuthenticationKind.PrivateKey, "existing managed key");
        Call(host, "server.save", new { name = "Remove", host = "remove.invalid", username = "fixture", password = Password });
        var removed = host.Workspace.Servers[^1];
        Call(host, "server.save", new { id = removed.Id, protocol = "rdp" });
        Check(!host.Credentials.HasPassword(removed) && !host.Credentials.HasPassword(host.Workspace.Servers[^1]), "protocol change");
        Call(host, "server.delete", new { id = removed.Id });
        Check(host.Workspace.DeletedServers.Single().Id == removed.Id && host.Workspace.DeletedGroups.Count == 1, "desktop trash semantics");
        var command = Call(host, "command.save", new { name = "Hello", text = "echo fixture", appendReturn = false }).GetProperty("commands")[0];
        var cg = Id(Call(host, "commandGroup.save", new { name = "Alternate" }).GetProperty("commandGroups")[1]);
        Call(host, "commandGroup.save", new { id = cg, name = "Renamed" });
        var temp = Call(host, "command.save", new { name = "Test", text = "echo test", groupId = cg }).GetProperty("commands")[1];
        Reject<ArgumentException>(() => Call(host, "commandGroup.delete", new { id = cg }), "nonempty command group");
        Call(host, "command.delete", new { id = Id(temp), groupId = cg });
        Call(host, "commandGroup.delete", new { id = cg });
        var path = Path.Combine(app, "portable.apexbak");
        var export = Call(host, "workspace.export", new { path, password = Backup });
        Check(export.GetProperty("summary").GetProperty("commands").GetInt32() == 1, "command count");
        var before = Hash(path);
        Reject<IOException>(() => Call(host, "workspace.export", new { path, password = Master }), "overwrite");
        Check(Hash(path) == before, "existing archive left untouched");
        Check(File.ReadAllBytes(path).AsSpan().StartsWith("APXBAK01"u8), "backup magic");
        var legacy = Path.Combine(app, "desktop-import");
        using (var backup = WorkspaceBackup.Open(path, Backup)) backup.RestoreNew(legacy);
        using (var vault = PortableVault.Open(legacy, Master))
        {
            var profiles = new WorkspaceStore(legacy, vault).Load();
            var credentials = new PortableCredentials(legacy, vault);
            Check(profiles.Servers.Count == 3 && profiles.Groups.Single().Name == "Renamed" &&
                profiles.Servers.Take(2).All(s => credentials.Read(s) == Password), "desktop reads portable SSH and RDP");
            using var opened = new SshKeyLibrary(legacy, vault).Open(Guid.Parse(key));
            var item = Read(legacy, vault, "command-library.apx").GetProperty("Items")[0];
            Check(item.GetProperty("Id").GetString() == Id(command) && !item.GetProperty("AppendReturn").GetBoolean(), "desktop reads command");
        }
        var previous = host.Credentials;
        Call(host, "workspace.lock");
        Reject<ObjectDisposedException>(() => previous.Read(rdp), "disposed vault");
        Reject<IOException>(() => Call(host, "workspace.unlock", new { id, password = "incorrect" }), "wrong master password");
        Call(host, "workspace.unlock", new { id, password = Master });
        Console.WriteLine("PASS new workspace to desktop, groups, SSH, RDP, key import, commands, password lifecycle, trash, no overwrite.");
        return id;
    }

    private static void Write(string directory, PortableVault vault, string file, object data) =>
        File.WriteAllBytes(Path.Combine(directory, file), vault.Protect(JsonSerializer.SerializeToUtf8Bytes(data), file));

    private static JsonElement Read(string directory, PortableVault vault, string file) =>
        JsonSerializer.Deserialize<JsonElement>(vault.Unprotect(File.ReadAllBytes(Path.Combine(directory, file)), file));

    private static void RoundTrip(WorkspaceHost host, string root, string app, string pem, string primary)
    {
        var data = Path.Combine(root, "desktop", "Data");
        var archive = Path.Combine(root, "desktop.apexbak");
        var group = new ServerGroup(Guid.NewGuid(), "Legacy", ImportId: "original-group");
        var route = new RouteSettings(RouteKind.Socks5, "fixture.invalid", 1080, ProtectedNode: "sensitive-route");
        var server = new ServerProfile(Guid.NewGuid(), "SSH", "legacy.invalid", 22, "demo", group.Id,
            ImportId: "original-profile", ImportNote: "note", RequiresProxy: true, Route: route,
            Forwards: [new(false, 10001, "example.invalid", 443)], EnableExecChannel: false);
        var external = server with { Id = Guid.NewGuid(), Name = "External", Authentication = AuthenticationKind.PrivateKey,
            ImportId = null, KeyPath = Path.Combine(root, "desktop", "keys", "external.key") };
        using (var vault = PortableVault.Create(data, Master))
        {
            var key = new SshKeyLibrary(data, vault).Save(null, "Old key", pem, null);
            var managed = server with { Id = Guid.NewGuid(), ImportId = null, Name = "Managed", ManagedKeyId = key.Id,
                Authentication = AuthenticationKind.PrivateKey };
            var ws = new Workspace { Groups = [group], Servers = [server, external, managed] };
            new WorkspaceStore(data, vault).Save(ws);
            var credentials = PortableCredentials.Create(data, vault);
            credentials.Save(server, Password);
            credentials.Save(external, Password);
            new HostPins(data, vault).Verify(new(server.Host, server.Port, "fixture", "old-fingerprint"), _ => true);
            Write(data, vault, "local-tools.apx", new { Appearance = new { Size = 16, Opacity = 53 }, Desktop = new { DownloadPath = "demo-folder", UnknownSetting = 73 },
                History = new[] { "fixture-history" }, Snippets = Array.Empty<object>() });
            Write(data, vault, "command-library.apx", new
            {
                Groups = new[] { new { Id = "fs:one", Name = "One" }, new { Id = "fs:two", Name = "Two" } },
                Items = new[]
                {
                    new { Id = "same", GroupId = "fs:one", Name = "First", Text = "echo 1", AppendReturn = false, More = "preserved" },
                    new { Id = "same", GroupId = "fs:two", Name = "Second", Text = "echo 2", AppendReturn = true, More = "preserved" }
                },
                Selected = "fs:one", Width = 273, Height = 312, Future = true
            });
            Write(data, vault, "window.apx", new { Width = 900, Height = 650 });
            Write(data, vault, "recent.apx", new Dictionary<Guid, long> { [server.Id] = 123456 });
            File.WriteAllText(Path.Combine(data, "ignored.txt"), "desktop-only");
            WorkspaceBackup.Export(data, archive, Backup, new(3, 1, 2, 1));
        }
        var hashes = Slots.ToDictionary(x => x, x => Hash(Path.Combine(data, x)));
        var preview = Call(host, "workspace.preview", new { path = archive, password = Backup });
        var digest = preview.GetProperty("digest").GetString();
        var alternate = Path.Combine(root, "changed-after-preview.apexbak");
        WorkspaceBackup.Export(data, alternate, Backup, new(3, 1, 2, 1));
        Reject<IOException>(() => Call(host, "workspace.restore", new { path = alternate, password = Backup, masterPassword = Master, digest }),
            "different archive after preview");
        Check(preview.GetProperty("protected").GetBoolean() && preview.GetProperty("summary").GetProperty("keys").GetInt32() == 1, "preview");
        Reject<IOException>(() => Call(host, "workspace.restore", new { path = archive, password = "incorrect" }), "wrong backup password");
        Reject<IOException>(() => Call(host, "workspace.restore", new { path = archive, password = Backup, masterPassword = "incorrect", digest }),
            "wrong original master password");
        var damaged = Path.Combine(root, "damaged.apexbak");
        var bytes = File.ReadAllBytes(archive);
        bytes[^1] ^= 1;
        File.WriteAllBytes(damaged, bytes);
        Reject<IOException>(() => Call(host, "workspace.restore", new { path = damaged, password = Backup }), "damaged backup");
        var invalid = Path.Combine(root, "invalid-inner.apexbak");
        var credentialPath = Path.Combine(data, "ssh-credentials.apx");
        var saved = File.ReadAllBytes(credentialPath);
        File.WriteAllBytes(credentialPath, [1, 2, 3]);
        try { WorkspaceBackup.Export(data, invalid, Backup, new(3, 1, 2, 1)); }
        finally { File.WriteAllBytes(credentialPath, saved); }
        Reject<IOException>(() => Call(host, "workspace.restore", new { path = invalid, password = Backup, masterPassword = Master, digest = Call(host, "workspace.preview", new { path = invalid, password = Backup }).GetProperty("digest") }),
            "outer archive is valid but a required slot is corrupt");
        Check(Id(Call(host, "workspace.state")) == primary && Directory.EnumerateDirectories(app, "Data*").Count() == 1 &&
            !Directory.EnumerateDirectories(app, ".ApexShell-*").Any(), "failure leaves no staging folder or marker change");
        var state = Call(host, "workspace.restore", new { path = archive, password = Backup, masterPassword = Master, digest, name = "工作区" });
        var directory = Path.Combine(app, Id(state));
        Check(Id(state) != primary && state.GetProperty("workspaces").GetArrayLength() == 2 && state.GetProperty("name").GetString() == "工作区 (2)",
            "separate workspace");
        Check(hashes.All(p => Hash(Path.Combine(directory, p.Key)) == p.Value) && !File.Exists(Path.Combine(directory, "ignored.txt")), "nine fixed slots");
        Check(host.Workspace.Servers[1].KeyPath == Path.Combine(app, "keys", "external.key") &&
            host.Credentials.Read(host.Workspace.Servers[1]) == Password, "legacy relative key and credential identity");
        Reject<IOException>(() => Call(host, "workspace.switch", new { id = primary, password = "incorrect" }), "failed switch");
        Check(Id(Call(host, "workspace.state")) == Id(state), "failed switch keeps current workspace");
        Call(host, "group.save", new { id = group.Id, name = "After" });
        Call(host, "server.save", new { id = server.Id, name = "After", password = "" });
        Call(host, "server.save", new { id = external.Id, name = "Preserved external", authentication = "privateKey", managedKeyId = (Guid?)null });
        Call(host, "command.save", new { id = "same", groupId = "fs:two", originalGroupId = "fs:one", text = "echo updated" });
        var returned = Path.Combine(root, "returned.apexbak");
        Call(host, "workspace.export", new { path = returned, password = Backup });
        var final = Path.Combine(root, "returned", "Data");
        using (var archive2 = WorkspaceBackup.Open(returned, Backup)) archive2.RestoreNew(final);
        using var finalVault = PortableVault.Open(final, Master);
        var finalDb = new WorkspaceStore(final, finalVault).Load();
        var first = finalDb.Servers[0];
        Check(finalDb.Servers[1].KeyPath == Path.Combine(root, "returned", "keys", "external.key") &&
            new PortableCredentials(final, finalVault).Read(finalDb.Servers[1]) == Password, "external key reference survives editing");
        Check(first.Name == "After" && first.Route == route && first.Forwards!.Single() == server.Forwards![0] &&
            !first.EnableExecChannel && first.RequiresProxy && first.ImportNote == "note" && first.ImportId == server.ImportId &&
            finalDb.Groups.Single().ImportId == group.ImportId && new PortableCredentials(final, finalVault).Read(first) == Password,
            "desktop preserves unsupported settings and credentials");
        var library = Read(final, finalVault, "command-library.apx");
        var changed = library.GetProperty("Items")[0];
        Check(library.GetProperty("Width").GetInt32() == 273 && library.GetProperty("Future").GetBoolean() &&
            changed.GetProperty("Text").GetString() == "echo updated" && changed.GetProperty("SourceGroupId").GetString() == "fs:one" &&
            changed.GetProperty("SourceId").GetString() == "same" && changed.GetProperty("More").GetString() == "preserved" &&
            changed.GetProperty("Id").GetString() != "same" && library.GetProperty("Items")[1].GetProperty("Text").GetString() == "echo 2",
            "command identity, provenance, extension data and dimensions");
        Check(hashes.Where(p => p.Key is not ("connections.apx" or "command-library.apx")).All(p => Hash(Path.Combine(final, p.Key)) == p.Value),
            "untouched slots remain byte identical");
        Check(state.GetProperty("settings").GetProperty("size").GetInt32() == 16 && !state.GetRawText().Contains("fixture-history"),
            "read Windows appearance without exposing private tool data");
        var options = Call(host, "settings.save", new { theme = 2, size = 17, rightClick = 1, cursorBlink = false,
            shortcuts = new { copy = new { virtualKey = 88, modifiers = 6 } } }).GetProperty("settings");
        Check(options.GetProperty("size").GetInt32() == 17 && !options.GetProperty("cursorBlink").GetBoolean() &&
            options.GetProperty("shortcuts").GetProperty("copy").GetProperty("modifiers").GetInt32() == 6,
            "portable settings edit");
        var updated = Read(directory, host.Vault, "local-tools.apx");
        Check(updated.GetProperty("History")[0].GetString() == "fixture-history" &&
            updated.GetProperty("Appearance").GetProperty("Opacity").GetInt32() == 53 &&
            updated.GetProperty("Desktop").GetProperty("UnknownSetting").GetInt32() == 73 &&
            updated.GetProperty("Desktop").GetProperty("DownloadPath").GetString() == "demo-folder" &&
            updated.GetProperty("Desktop").GetProperty("Shortcuts").GetProperty("copy").GetProperty("VirtualKey").GetInt32() == 88,
            "Windows fields and custom shortcuts round trip");
        var staleRevision = Call(host, "workspace.state").GetProperty("revision").GetInt64();
        var before = host.Workspace.Servers[0];
        Call(host, "server.move", new { ids = new[] { before.Id, external.Id }, groupId = (Guid?)null });
        Check(host.Workspace.Servers[0] == (before with { GroupId = null }) && host.Credentials.Read(host.Workspace.Servers[0]) == Password,
            "batch move only changes group");
        Reject<ArgumentException>(() => Call(host, "server.move", new { ids = new[] { before.Id, Guid.NewGuid() }, groupId = group.Id }), "stale move");
        Check(host.Workspace.Servers[0].GroupId == null, "failed batch move keeps all previous groups");
        Reject<InvalidOperationException>(() => Call(host, "server.save", new { id = before.Id, expectedRevision = staleRevision, host = "overwritten.invalid" }), "stale connection edit rejected");
        Reject<InvalidOperationException>(() => Call(host, "command.save", new { expectedRevision = staleRevision, name = "lost update", text = "demo" }), "stale command edit rejected");
        Reject<InvalidOperationException>(() => Call(host, "settings.save", new { expectedRevision = staleRevision, size = 36 }), "stale preference edit rejected");
        var layout = new { workspaceId = Id(state), windows = new[] { new {
            tabs = new[] { new { serverId = server.Id, version = new string('a', 64), directory = "/test", follow = true, ignored = "unused" } },
            active = 0, ratio = 50, width = 1234, height = 780, commands = true } } };
        Call(host, "layout.save", layout);
        var scene = Call(host, "layout.load");
        Check(!scene.GetRawText().Contains("unused") && !scene.GetRawText().Contains("fixture-history") &&
            scene.GetProperty("windows")[0].GetProperty("tabs")[0].GetProperty("directory").GetString() == "/test", "layout contains sanitized view only");
        Reject<InvalidOperationException>(() => Call(host, "layout.save", new { workspaceId = primary, windows = layout.windows }), "cross-workspace scene blocked");
        Call(host, "history.visit", new { id = before.Id });
        Check(Call(host, "history.list").GetProperty("ids")[0].GetGuid() == before.Id, "most recent connection");
        Check(Call(host, "history.clear").GetProperty("ids").GetArrayLength() == 0, "clear recent connections");
        Console.WriteLine("PASS conflict handling, workspace scene and recent entries.");
        Console.WriteLine("PASS Windows display, keyboard and unknown preference fields, batch group moves.");
        Console.WriteLine("PASS desktop to bridge to desktop, all nine slots, failure isolation, imported metadata and command IDs.");
    }

    private static void LegacyCommands(WorkspaceHost host, string root, string app)
    {
        var old = Path.Combine(root, "legacy");
        var archive = Path.Combine(root, "legacy.apexbak");
        using (var vault = PortableVault.Create(old, null))
        {
            PortableCredentials.Create(old, vault);
            new WorkspaceStore(old, vault).Save(new Workspace());
            Write(old, vault, "local-tools.apx", new { Snippets = new[] { new { Name = "Old", Text = "echo old" } } });
            WorkspaceBackup.Export(old, archive, Backup, new(0, 0, 1, 0));
        }
        var digest = Call(host, "workspace.preview", new { path = archive, password = Backup }).GetProperty("digest");
        var state = Call(host, "workspace.restore", new { path = archive, password = Backup, digest });
        var item = state.GetProperty("commands")[0];
        Check(Id(item) == "local:legacy:0" && item.GetProperty("appendReturn").GetBoolean(), "legacy snippet fallback");
        var directory = Path.Combine(app, Id(state));
        var tools = Path.Combine(directory, "local-tools.apx");
        var hash = Hash(tools);
        Call(host, "command.save", new { id = Id(item), groupId = "personal", text = "echo new" });
        Check(Hash(tools) == hash, "legacy preferences untouched");
        Call(host, "workspace.lock");
        var library = Path.Combine(directory, "command-library.apx");
        File.WriteAllBytes(library, [1, 2, 3]);
        var corrupt = Call(host, "workspace.unlock", new { id = Id(state) });
        var target = Path.Combine(root, "must-not-export.apexbak");
        Reject<IOException>(() => Call(host, "workspace.export", new { path = target, password = Backup }), "reject export of damaged command library");
        Check(!File.Exists(target), "damaged export leaves no file");
        Check(corrupt.GetProperty("commandError").GetString() != null, "corrupt command warning");
        Reject<IOException>(() => Call(host, "command.save", new { name = "Blocked", text = "echo blocked" }), "corrupt command write");
        Check(File.ReadAllBytes(library).SequenceEqual(new byte[] { 1, 2, 3 }), "corrupt file preserved");
        var open = Call(host, "workspace.create", new { name = "无主密码", password = "" });
        Call(host, "workspace.lock");
        Check(Call(host, "workspace.unlock", new { id = Id(open) }).GetProperty("unlocked").GetBoolean(), "optional master password");
        Console.WriteLine("PASS open workspace, pre-library desktop commands, corrupt library kept intact.");
    }
}
