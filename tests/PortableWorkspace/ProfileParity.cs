using System.Security.Cryptography;
using System.Text.Json;
using ApexShell.Bridge;
using SshWorkbench.Core;

internal static class ProfileParity
{
    private const string Phrase = "synthetic-key-passphrase";
    private const string Route = "vless://synthetic-user@node.invalid:443?security=tls";
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("Profile check failed: " + label);
    }

    private static void Reject<T>(Action action, string label) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Unexpected success: " + label);
    }

    public static void Run()
    {
        var root = Directory.CreateTempSubdirectory("apex-profile-check-").FullName;
        try { Exercise(root); }
        finally { Directory.Delete(root, true); }
    }

    private static void Exercise(string root)
    {
        using var host = new WorkspaceHost(Path.Combine(root, "app"));
        JsonElement Call(string method, object? args = null)
        {
            var result = host.Handle(method, JsonSerializer.SerializeToElement(args ?? new { }, Wire));
            var state = JsonSerializer.SerializeToElement(result, Wire);
            var text = state.GetRawText();
            Check(!new[] { Phrase, "PRIVATE KEY", "replacement.pem", "synthetic-user", "fileDigest", "protectedNode" }
                .Any(text.Contains), "private material excluded from " + method);
            return state;
        }
        string NodeId() => Call("workspace.state").GetProperty("nodes")[0].GetProperty("id").GetString()!;
        var workspace = Call("workspace.create").GetProperty("id").GetString();
        var oldFile = Path.Combine(root, "original.pem");
        var newFile = Path.Combine(root, "replacement.pem");
        using (var rsa = RSA.Create(2048)) File.WriteAllText(oldFile, rsa.ExportRSAPrivateKeyPem());
        using (var rsa = RSA.Create(2048))
            File.WriteAllText(newFile, rsa.ExportEncryptedPkcs8PrivateKeyPem(Phrase,
                new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 10000)));
        Call("key.import", new { name = "Workspace key", path = oldFile });
        var original = host.Keys.Entries.Values.Single();
        var keyId = original.Id;
        foreach (var name in new[] { "first", "second" })
            Call("server.save", new { name, host = name + ".invalid", username = "test", managedKeyId = keyId });
        var ids = host.Workspace.Servers.Select(s => s.Id).ToArray();
        Call("node.save", new { name = "Shared", link = Route });
        var nodeId = NodeId();
        Call("node.apply", new { id = nodeId, serverIds = ids });
        var state = Call("server.delete", new { id = ids[1] });
        var revision = state.GetProperty("revision").GetInt64();
        var vaultFile = Path.Combine(host.DirectoryPath, "ssh-keys.apx");
        var initial = File.ReadAllBytes(vaultFile);
        JsonElement Replace(bool confirmed = true, string? fingerprint = null, string phrase = Phrase,
            int offset = 0, string? path = null) => Call("key.replace", new
            {
                id = keyId, path = path ?? newFile, passphrase = phrase, confirmed,
                expectedRevision = revision + offset, expectedFingerprint = fingerprint ?? original.Fingerprint
            });
        Reject<ArgumentException>(() => Replace(confirmed: false), "unconfirmed replacement");
        Reject<ArgumentException>(() => Replace(fingerprint: "stale"), "wrong key");
        Reject<InvalidOperationException>(() => Replace(offset: -1), "stale key confirmation");
        Reject<IOException>(() => Replace(path: Path.Combine(root, "missing.pem")), "missing file");
        var publicFile = Path.Combine(root, "sample.pub");
        File.WriteAllText(publicFile, "synthetic-public-file");
        Reject<ArgumentException>(() => Replace(path: publicFile), "public key selected");
        Reject<IOException>(() => Replace(phrase: "incorrect"), "wrong passphrase");
        Check(File.ReadAllBytes(vaultFile).SequenceEqual(initial) && host.Keys.Entries.Values.Single() == original,
            "failed replacement leaves the key vault intact");
        var key = Replace().GetProperty("keys")[0];
        Check(key.GetProperty("id").GetGuid() == keyId && key.GetProperty("name").GetString() == original.Name &&
            key.GetProperty("fingerprint").GetString() != original.Fingerprint && key.GetProperty("usage").GetInt32() == 1 &&
            key.GetProperty("trashUsage").GetInt32() == 1, "key identity and both associations preserved");
        Reject<InvalidOperationException>(() => Replace(), "replayed key replacement");
        Check(File.Exists(newFile) && File.Exists(oldFile), "source files retained");

        var previous = host.Workspace.VlessNodes.Single();
        Call("node.save", new { id = nodeId, link = Route + "&type=tcp", name = "Same route" });
        Check(NodeId() == nodeId, "equivalent route keeps the protected record");
        var changed = Route.Replace("node.invalid", "other.invalid");
        Reject<ArgumentException>(() => Call("node.save", new { id = nodeId, link = changed }), "missing confirmation");
        Reject<ArgumentException>(() => Call("node.save", new { id = nodeId, link = changed, confirmedUsage = 1 }),
            "confirmation excluding trash");
        Check(host.Workspace.VlessUsage(previous) == 2, "rejected edit leaves all associations intact");
        Call("node.save", new { id = nodeId, link = changed, confirmedUsage = 2 });
        var updated = host.Workspace.VlessNodes.Single();
        Check(NodeId() != nodeId && host.Workspace.VlessUsage(updated) == 2, "confirmed edit includes trash");

        // A legacy or damaged encrypted route must survive a metadata-only edit byte for byte.
        var unreadable = updated with { Route = updated.Route with { ProtectedNode = Convert.ToBase64String(new byte[64]) } };
        host.Workspace.ReplaceVlessNode(updated, unreadable);
        nodeId = NodeId();
        Reject<IOException>(() => Call("node.details", new { id = nodeId }), "unreadable node");
        Call("node.save", new { id = nodeId, name = "Retained", notes = "legacy", link = "" });
        Call("workspace.lock");
        Call("workspace.unlock", new { id = workspace });
        var saved = host.Workspace.VlessNodes.Single();
        Check(saved.Name == "Retained" && saved.Notes == "legacy" && saved.Route == unreadable.Route &&
            host.Workspace.VlessUsage(saved) == 2, "unreadable configuration retained on disk");
        Reject<ArgumentException>(() => Call("node.save", new { id = nodeId, link = Route }),
            "unconfirmed replacement of an unreadable node");
        Call("node.save", new { id = nodeId, link = Route, confirmedUsage = 2 });
        Check(NodeId() != nodeId && host.Workspace.VlessUsage(host.Workspace.VlessNodes.Single()) == 2,
            "confirmed new link repairs an unreadable route");
        Call("trash.restore", new { ids = new[] { ids[1] } });
        Check(host.Workspace.Servers.Count == 2 && host.Workspace.Servers.All(s => s.ManagedKeyId == keyId),
            "restored profiles use the original key ID");
        using (var loaded = host.Keys.Open(keyId))
            Check(Convert.ToHexString(SHA256.HashData(loaded.HostKeyAlgorithms.First().Data)) ==
                key.GetProperty("fingerprint").GetString(), "encrypted replacement reopens");

        var folder = Directory.CreateDirectory(Path.Combine(root, "exports")).FullName;
        var path = Path.Combine(folder, "profiles.apexbak");
        Call("workspace.export", new { path, password = "initial-backup" });
        var first = File.ReadAllBytes(path);
        Reject<IOException>(() => Call("workspace.export", new { path, password = "unconfirmed" }), "unconfirmed overwrite");
        Reject<ArgumentException>(() => Call("workspace.export", new { path, password = "short", replace = true }),
            "failed overwrite");
        Check(File.ReadAllBytes(path).SequenceEqual(first) && Directory.GetFiles(folder).Length == 1,
            "original backup unchanged after failure");
        Call("workspace.export", new { path, password = "updated-backup", replace = true });
        using var reopened = WorkspaceBackup.Open(path, "updated-backup");
        Check(reopened.Summary is { Keys: 1, Servers: 2 } && Directory.GetFiles(folder).Length == 1,
            "confirmed overwrite publishes one complete backup");
        Console.WriteLine("PASS managed key replacement, shared node confirmation, unreadable route edits and backup overwrite.");
    }
}
