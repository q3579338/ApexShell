using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexShell.Bridge;
using SshWorkbench.Core;

internal static class FinalShellKeyChecks
{
    public static void Run(string root)
    {
        var baseDir = Directory.CreateDirectory(Path.Combine(root, "key-migration")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(baseDir, "fixture")).FullName;
        var conn = Directory.CreateDirectory(Path.Combine(folder, "conn")).FullName;
        var appDir = Path.Combine(baseDir, "workspaces");
        var config = Path.Combine(folder, "config.json");
        using var rsa = RSA.Create(2048);
        using var other = RSA.Create(2048);
        var pem = rsa.ExportRSAPrivateKeyPem();
        var second = other.ExportRSAPrivateKeyPem();
        const string phrase = "test-only-phrase";
        var encrypted = other.ExportEncryptedPkcs8PrivateKeyPem(phrase,
            new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 10000));
        var fixture = Path.Combine(baseDir, "outside.pem");
        File.WriteAllText(fixture, second);
        var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("FinalShell key check failed: " + label);
            checks++;
        }
        void Reject(Action operation, string label)
        {
            try { operation(); }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
            { checks++; return; }
            throw new Exception("Unexpected success: " + label);
        }
        void Row(string id, string key, string path = "", string host = "", int auth = 2)
        {
            File.WriteAllText(Path.Combine(conn, id + "_connect_config.json"), JsonSerializer.Serialize(new
            {
                id, name = id, host = host.Length == 0 ? id + ".example.org" : host, user_name = "tester",
                authentication_type = auth, secret_key_id = key, private_key_path = path, password = "excluded-login-password",
                proxy_id = id == "one" ? "needs-config" : "0"
            }));
        }
        void Catalog(string current)
        {
            File.WriteAllText(config, JsonSerializer.Serialize(new
            {
                secret_key_list = new object[]
                {
                    new { id = 1, name = "Primary", key_data = Convert.ToBase64String(Encoding.UTF8.GetBytes(current)) },
                    new { id = "old", name = "Unused", key_data = second },
                    new { id = "private", name = "Locked", key_data = encrypted },
                    new { id = "conflict", name = "Same label", key_data = pem },
                    new { id = "conflict", name = "Same label", key_data = second },
                    new { id = 2, name = "Gone", key_data = second, delete_time = 1 },
                    new { id = "bad", name = "Corrupt", key_data = "-----BEGIN RSA PRIVATE KEY-----\nnot-base64\n-----END RSA PRIVATE KEY-----" }
                },
                quick_commands = new[] { new { id = "tools", name = "Sample", commands = new[] { new { id = "item", command = "echo example" } } } }
            }));
        }
        Row("one","1","ids/example.pem"); Row("two","1"); Row("private","private"); Row("conflict","conflict");
        Row("password","old",auth:1); Row("outside","2","../../outside.pem"); Row("bad","bad");
        Row("linux","", @"ids\example.pem"); Row("deleted","2"); Row("manual","2");
        Directory.CreateDirectory(Path.Combine(folder,"ids"));
        File.WriteAllText(Path.Combine(folder,"ids","example.pem"),pem.ReplaceLineEndings("\r\n")+"\r\n");
        Catalog(pem);
        using var host = new WorkspaceHost(appDir);
        JsonElement Call(string method, object args)
        {
            var result = JsonSerializer.SerializeToElement(host.Handle(method, JsonSerializer.SerializeToElement(args,wire)), wire);
            var text = result.GetRawText();
            Check(!text.Contains("PRIVATE KEY") && !text.Contains("excluded-login") && !text.Contains("key_data") &&
                !text.Contains("fileDigest") && !text.Contains(phrase), "no key, password or digest on wire " + method);
            return result;
        }
        var workspace = Call("workspace.create", new { name = "Keys", password = "workspace-fixture-pass" }).GetProperty("id").GetString()!;
        var store = Path.Combine(appDir, workspace);
        var path = Path.Combine(store, "connections.apx");
        var keyPath = Path.Combine(store, "ssh-keys.apx");
        var commands = Path.Combine(store, "command-library.apx");
        JsonElement Preview(bool match = true, string? source = null) => Call("import.folder",
            new { path = source ?? folder, source = "FinalShell", matchKeys = match, previewCommands = match });
        static JsonElement Record(JsonElement p, string name) =>
            p.GetProperty("rows").EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);
        static Guid Token(JsonElement p, string name) => Record(p,name).GetProperty("keyToken").GetGuid();
        static string? Kind(JsonElement p, string name) => p.GetProperty("keyGroups").EnumerateArray()
            .Single(k => k.GetProperty("token").GetGuid() == Token(p,name)).GetProperty("kind").GetString();
        void Apply(JsonElement p, string[] names, object[] choices, bool include = false) => Call("import.apply", new
        {
            previewId = p.GetProperty("previewId"),
            indexes = names.Select(n => Record(p,n).GetProperty("index").GetInt32()).ToArray(),
            keyChoices = choices, includeCommands = include
        });

        var disabled = Preview(false);
        Check(disabled.GetProperty("keyGroups").ValueKind == JsonValueKind.Null, "metadata mode");
        Apply(disabled,["one","manual","deleted"],[]);
        var first = host.Workspace.Servers.Single(s => s.Name == "one");
        Call("server.save",new { id=first.Id, name="edited", notes="local only" });
        var detached = host.Workspace.Servers.Single(s => s.Name == "manual");
        Call("server.save",new { id=detached.Id, host="changed.example.org" });
        var deleted = host.Workspace.Servers.Single(s => s.Name == "deleted");
        Call("server.delete",new { id = deleted.Id });
        var p = Preview(source:conn);
        Check(p.GetProperty("duplicates").GetInt32()==2 && Record(p,"edited").GetProperty("repair").GetBoolean(),
            "only original matching target can be repaired");
        Check(Token(p,"two")==Token(p,"edited") && Kind(p,"edited")=="match","shared declared key");
        Check(Kind(p,"linux")=="match" && Kind(p,"outside")=="missing" && Kind(p,"conflict")=="conflict" &&
            Kind(p,"bad")=="invalid","relative Windows path, deleted entry, traversal, conflict and invalid format");
        Check(Kind(p,"private")=="locked","protected PEM requests a passphrase");
        Check(Record(p,"password").GetProperty("keyToken").ValueKind==JsonValueKind.Null &&
            !p.GetRawText().Contains("Unused") && !p.GetRawText().Contains("outside.pem"),"no unreferenced keys or paths");
        Check(!File.Exists(keyPath) && host.Keys.Entries.Count==0,"preview has no writes");
        var auto = new { token = Token(p,"two") };
        Reject(()=>Apply(p,["edited"],[]),"repair with no key");
        Reject(()=>Apply(p,["two"],[new {token=Token(p,"private"),passphrase=phrase}]),"key belonging to excluded row");
        Reject(()=>Apply(p,["conflict"],[new {token=Token(p,"conflict")}]),"ambiguous reference");
        Catalog(second);
        Reject(()=>Apply(p,["two"],[auto]),"changed key after preview");
        Catalog(pem);
        // Force the final profile write to fail after both optional libraries have committed.
        var prior = File.ReadAllBytes(path);
        string backup = path + ".bak";
        if (File.Exists(backup)) File.Delete(backup);
        Directory.CreateDirectory(backup);
        try { Reject(()=>Apply(p,["edited","two"],[auto],true),"blocked final write"); }
        finally { Directory.Delete(backup); }
        Check(!File.Exists(keyPath) && !File.Exists(commands) && File.ReadAllBytes(path).SequenceEqual(prior) &&
            host.Keys.Entries.Count==0 && host.Workspace.Servers.Count==2,"multi-store rollback");
        Apply(p,["edited","two","password"],[auto],true);
        var repaired = host.Workspace.Servers.Single(s=>s.Id==first.Id);
        var key = host.Keys.Entries.Values.Single();
        Check(repaired.ManagedKeyId==key.Id && repaired.Notes=="local only" && repaired.Name=="edited" &&
            repaired.ImportNote=="需设置网络" && repaired.RequiresProxy,"only missing-key note removed");
        Check(host.Workspace.Servers.Single(s=>s.Name=="two").ManagedKeyId==key.Id &&
            host.Workspace.DeletedServers.Single().ManagedKeyId==null && host.Workspace.Servers.Single(s=>s.Name=="manual").ManagedKeyId==null,
            "reused key and untouched trash or retargeted profile");
        using (host.Keys.Open(key.Id)) { }
        Check(File.Exists(commands) && !Encoding.UTF8.GetString(File.ReadAllBytes(keyPath)).Contains("PRIVATE KEY"),"encrypted storage");
        var again = Preview();
        Check(Kind(again,"linux")=="reuse" && !again.GetRawText().Contains("edited"),"repeated import preserves assigned keys");
        var locked = Token(again,"private");
        Reject(()=>Apply(again,["private"],[new { token=locked,passphrase="wrong-test-phrase" }]),"bad passphrase");
        Check(host.Keys.Entries.Count==1,"wrong passphrase has no side effects");
        Apply(again,["private","linux"],[new {token=locked,passphrase=phrase},new {token=Token(again,"linux")}]);
        Check(host.Keys.Entries.Count==2,"fingerprint reuse, encrypted import");
        var manual = Preview();
        File.Move(keyPath,keyPath+".moved");
        try
        {
            Reject(()=>Apply(manual,["conflict"],[new {token=Token(manual,"conflict"),keyId=key.Id}]),"missing on-disk key library");
            Check(!File.Exists(keyPath),"missing key library not replaced");
        }
        finally { File.Move(keyPath+".moved",keyPath); }
        var chosen = Token(manual,"outside");
        var picked = Call("import.key",new { previewId=manual.GetProperty("previewId"), token=chosen, path=fixture });
        Check(picked.GetProperty("kind").GetString()=="reuse","user-picked replacement");
        Apply(manual,["outside","bad","conflict"],[new {token=chosen},new {token=Token(manual,"conflict"),keyId=key.Id}]);
        Check(host.Workspace.Servers.Single(s=>s.Name=="conflict").ManagedKeyId==key.Id &&
            host.Workspace.Servers.Single(s=>s.Name=="bad").ManagedKeyId==null && host.Keys.Entries.Count==2,
            "manual choice and skipped key");
        Call("workspace.lock",new{});
        Call("workspace.unlock",new{id=workspace,password="workspace-fixture-pass"});
        foreach (var info in host.Keys.Entries.Values) using(host.Keys.Open(info.Id)) { }
        Check(host.Workspace.Servers.Count(s=>s.ManagedKeyId!=null)==6 && host.Keys.Entries.Count==2,"persisted bindings and key material");
        Console.WriteLine($"PASS {checks} isolated FinalShell key migration checks");
    }
}
