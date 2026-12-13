using System.Text;
using System.Text.Json;
using ApexShell.Bridge;
using SshWorkbench.Core;

// Only synthetic metadata and the test runner's generated RSA fixture are used here.
internal static class Imports
{
    internal static void Run(string root, string pem)
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "imports")).FullName;
        var workspaces = Path.Combine(data, "workspaces");
        using var host = new WorkspaceHost(workspaces);
        var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new Exception("Import check failed: " + message);
            checks++;
        }
        void Reject(Action action)
        {
            try { action(); }
            catch (ArgumentException) { checks++; return; }
            throw new Exception("Unexpected import or key operation success.");
        }
        JsonElement Call(string method, object? args = null)
        {
            var result = JsonSerializer.SerializeToElement(host.Handle(method, JsonSerializer.SerializeToElement(args ?? new { }, wire)), wire);
            var text = result.GetRawText();
            Check(!text.Contains("never-copy") && !text.Contains("PRIVATE KEY") && !text.Contains("fileDigest") &&
                !text.Contains("passphrase"), "metadata-only response " + method);
            return result;
        }
        string Write(string file, string text, Encoding? encoding = null)
        {
            var path = Path.Combine(data, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, encoding ?? Encoding.UTF8);
            return path;
        }
        JsonElement Preview(string source, string path) => Call(Directory.Exists(path) ? "import.folder" : "import.preview",
            new { source, path });
        JsonElement Apply(JsonElement preview, params int[] indexes) =>
            Call("import.apply", new { previewId = preview.GetProperty("previewId"), indexes });
        var session = Call("workspace.create", new { name = "Import fixtures" });
        string workspace = session.GetProperty("id").GetString()!;
        var path = Path.Combine(workspaces, workspace, "connections.apx");
        var original = File.ReadAllBytes(path);
        var csv = Write("import.csv","名称,主机,端口,用户名,分组,协议,备注,密码,代理\n" +
            "\"测试,主机\",qa.example.org,22,user,亚洲/测试,SSH,仅供测试,never-copy,proxy\n" +
            "重复,QA.example.org,22,user,,SSH,,,\n桌面,other.example.org,,guest,办公,RDP,,,\n" +
            "错误,invalid.example.org,70000,,,SSH,,,\n不支持,ftp.example.org,21,,,FTP,,,");
        var first = Preview("Csv",csv);
        Check(first.GetProperty("rows").GetArrayLength() == 2 && first.GetProperty("duplicates").GetInt32() == 1 &&
            first.GetProperty("unsupported").GetInt32() == 1 && first.GetProperty("invalid").GetInt32() == 1, "preview counts");
        Reject(() => Apply(first));
        Reject(() => Apply(first, -1));
        Reject(() => Apply(first, 0, 0));
        Reject(() => Apply(first, 2));
        Check(Call("import.cancel", new { previewId = first.GetProperty("previewId") }).GetBoolean(), "cancel preview");
        Reject(() => Apply(first, 0));
        Check(original.SequenceEqual(File.ReadAllBytes(path)) && host.Workspace.Groups.Count == 0, "cancel made no writes");
        var retry = Preview("Csv",csv);
        Directory.CreateDirectory(path + ".bak");
        try
        {
            try { Apply(retry, 0); throw new Exception("Saving with a blocked backup should fail."); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Check(original.SequenceEqual(File.ReadAllBytes(path)) && host.Workspace.Servers.Count == 0 &&
                host.Workspace.Groups.Count == 0, "failed commit preserved workspace");
        }
        finally { Directory.Delete(path + ".bak"); }
        Apply(retry, 0);
        Reject(() => Apply(retry, 1));
        var server = host.Workspace.Servers.Single();
        Check(server is { Name: "测试,主机", Notes: "仅供测试", RequiresProxy: true, Route: null } &&
            host.Workspace.Groups.Count == 2 && host.Workspace.Groups[1].ParentId == host.Workspace.Groups[0].Id, "selective merge");
        Reject(server.ValidateForConnection);
        Call("server.delete",new { server.Id });
        var stale = Preview("Csv",csv);
        Check(stale.GetProperty("duplicates").GetInt32() == 2, "duplicates include trash");
        Call("group.save",new { name = "other" });
        Reject(() => Apply(stale,0));
        stale = Preview("Csv",csv);
        Call("workspace.lock");
        Call("workspace.unlock",new { id = workspace });
        Reject(() => Apply(stale,0));
        Reject(() => Preview("Unknown",csv));
        Reject(() => Preview("FinalShell",csv));
        Reject(() => Preview("Csv",data));
        Reject(() => Preview("OpenSsh",pem));
        var config = Write("config","Host example\n Hostname demo.example.org\n IdentityFile never-copy\n" +
            " ProxyCommand never-copy\nHost *\n User demo\nInclude never-copy");
        var ssh = Preview("OpenSsh",config);
        Check(ssh.GetProperty("warning").GetString()!.Length > 0, "unexpanded OpenSSH directives warned");
        Write("config","Host changed.example.org\n");
        Apply(ssh,0);
        Check(host.Workspace.Servers.Single() is { Host:"demo.example.org", Username:"demo", RequiresProxy:true,
            Authentication:AuthenticationKind.PrivateKey, KeyPath:null, ManagedKeyId:null }, "immutable metadata preview");
        Apply(Preview("PuTTY",Write("putty.reg","""
            [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\Sample%20SSH]
            "HostName"="pu.example.org"
            "UserName"="demo"
            "PortNumber"=dword:000008ae
            "Password"="never-copy"
            """,Encoding.Unicode)),0);
        Check(host.Workspace.Servers.Last() is { Name:"Sample SSH", Port:2222 }, "PuTTY registry export");
        Apply(Preview("WinScp",Write("sessions.ini","[Sessions\\ops%2Fdev]\nHostName=win.example.org\nUserName=demo\n" +
            "Password=never-copy\nNote=Ops%20note\nTunnel=1")),0);
        Check(host.Workspace.Servers.Last() is { Name:"dev", Notes:"Ops note", RequiresProxy:true }, "WinSCP metadata");
        var sessions = Path.Combine(data,"sessions");
        Write("sessions/a/b/desktop.rdp","full address:s:[2001:db8::42]:3391\nusername:s:demo\npassword 51:b:never-copy\n" +
            "gatewayhostname:s:gw.example.org\ndesktopwidth:i:1800\ndesktopheight:i:1200\nscreen mode id:i:2",Encoding.Unicode);
        Write("sessions/a/b/sample.xsh","[CONNECTION]\nHost=xs.example.org\nProtocol=SSH\nPort=23\nUserName=demo\nPassword=never-copy");
        Apply(Preview("RemoteDesktop",sessions),0);
        var desktop = host.Workspace.Servers.Last();
        Check(desktop is { Protocol:ProtocolKind.Rdp, Host:"2001:db8::42", Port:3391, RequiresProxy:true } &&
            desktop.RdpDisplay == new RdpDisplaySettings(1800,1200,true),"RDP gateway and display settings");
        Apply(Preview("Xshell",sessions),0);
        Check(host.Workspace.Servers.Last() is { Port:23, Name:"sample" } && host.Workspace.Servers.Last().GroupId == desktop.GroupId,
            "Xshell and RDP share nested groups");
        var fs = Path.Combine(data,"final");
        Write("final/conn/a/folder.json","""{"id":"1","name":"分部"}""");
        Write("final/conn/a/b/folder.json","""{"id":"2","name":"研发","parent_id":"1"}""");
        Write("final/conn/a/b/one_connect_config.json","""
            {"id":"test","name":"原始名称","host":"final.example.org","user_name":"demo","conection_type":100,
             "authentication_type":2,"proxy_id":"configured","terminal_encoding":"GBK","remark":"原始备注",
             "password":"never-copy","private_key_path":"never-copy","secret_key_id":"never-copy",
             "port_forwarding_list":[{"command":"never-copy"}],"parent_id":"2"}
            """);
        Write("final/conn/a/b/two_connect_config.json","""{"id":"rdp","host":"rdp.example.org","connection_type":101}""");
        Write("final/conn/backup/old_connect_config.json","""{"host":"never-copy.example.org"}""");
        Write("final/conn/other.json","""{"host":"never-copy.example.org"}""");
        Write("final/conn/gone_connect_config.json","""{"host":"never-copy.example.org","delete_time":1}""");
        Write("final/conn/bad_connect_config.json","{");
        var final = Preview("FinalShell",fs);
        Check(final.GetProperty("rows").GetArrayLength()==2 && final.GetProperty("invalid").GetInt32()==1 &&
            final.GetProperty("rows").EnumerateArray().All(row=>row.GetProperty("folder").GetString()=="分部/研发"),"FinalShell metadata scope");
        Apply(final,0,1);
        Check(host.Workspace.Servers.Single(s=>s.ImportId=="finalshell/server/test") is { Notes:"原始备注", RequiresProxy:true,
            Authentication:AuthenticationKind.PrivateKey, ManagedKeyId:null, KeyPath:null, Forwards:null, Encoding:"gb2312" },
            "FinalShell encoding and metadata only");
        Check(Preview("FinalShell",Path.Combine(fs,"conn")+Path.DirectorySeparatorChar).GetProperty("duplicates").GetInt32()==2,
            "FinalShell repeat import");
        Check(!JsonSerializer.Serialize(host.Workspace).Contains("never-copy") && host.Keys.Entries.Count == 0 &&
            !host.Credentials.PasswordStatus(host.Workspace.Servers).Values.Any(saved=>saved),"no external credentials");

        Call("key.import",new { path = pem, name = "Fixture" });
        var key = host.Keys.Entries.Values.Single();
        Call("key.rename",new { key.Id, name = "Renamed", path = "never-copy" });
        Check(host.Keys.Entries[key.Id] == key with { Name="Renamed" } && key.Fingerprint.Length==64,"rename preserved fingerprint");
        Call("server.save",new { name = "key test", host = "key.example.org", username = "demo",
            authentication = "privateKey", managedKeyId = key.Id });
        var linked = host.Workspace.Servers.Last().Id;
        Reject(() => Call("key.delete",new { key.Id }));
        var trash = Call("server.delete",new { id = linked });
        Check(trash.GetProperty("keys")[0].GetProperty("trashUsage").GetInt32()==1,"key reference in trash");
        Reject(() => Call("key.delete",new { key.Id }));
        Call("trash.restore",new { ids = new[] { linked } });
        Call("server.save",new { id = linked, authentication = "password", managedKeyId = (Guid?)null });
        Call("key.delete",new { key.Id });
        Reject(() => Call("key.delete",new { key.Id }));
        Call("workspace.lock");
        Call("workspace.unlock",new { id = workspace });
        Check(host.Keys.Entries.Count == 0 && File.Exists(pem) && host.Workspace.Servers.Count == 8,"persisted import and key removal");
        Console.WriteLine($"PASS {checks} isolated import and managed key checks.");
    }
}
