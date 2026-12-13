using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace SshWorkbench.Core.Importing;

public enum ConnectionSource { FinalShell, OpenSsh, PuTTY, WinScp, Xshell, RemoteDesktop, Csv }
public sealed record ConnectionCandidate(string Name, string Host, int Port, string User, string Folder = "",
    ProtocolKind Protocol = ProtocolKind.Ssh, bool Key = false, bool Proxy = false, RdpDisplaySettings? RdpDisplay = null)
{
    public string? Notes { get; init; }
    public string Encoding { get; init; } = "utf-8";
    internal string? Origin { get; init; }
    internal string? KeyReference { get; init; }
    internal ReferencedKeyFile? KeyFile { get; init; }
    internal Guid? RepairId { get; init; }
    internal bool HasForwards { get; init; }
    public string Note => string.Join("、", new[] { Proxy ? "需设置网络" : "", Key ? "需选择私钥" : "",
        User == "" && Protocol == ProtocolKind.Ssh ? "需填用户名" : "", HasForwards ? "需重设端口转发" : "" }.Where(s => s.Length > 0));
}

public sealed record ConnectionPreview(List<ConnectionCandidate> Rows, int Invalid, int Unsupported, int Duplicates, string Warning);

// Only connection metadata is translated. Never run imported commands or follow referenced files.
public static class ConnectionImport
{
    public const string Template = "名称,主机,端口,用户名,分组,协议\r\n示例,example.org,22,demo,开发/测试,SSH\r\n";
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private static string[] Parts(string path) => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static string Identity(ConnectionCandidate r) => string.Join("\n", r.Protocol, r.Host.ToLowerInvariant(), r.Port, r.User);
    private static string Login(ServerProfile p) => Identity(new(p.Name,p.Host,p.Port,p.Username,Protocol:p.Protocol));
    private static string SourceId(ConnectionSource source, ConnectionCandidate r) => r.Origin ?? $"client/{source}/" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Identity(r))));

    public static ConnectionPreview Read(ConnectionSource source, string path, Workspace current, bool includeKeyRepairs = false)
    {
        var rows = new List<ConnectionCandidate>();
        int invalid = 0, unsupported = 0, duplicates = 0;
        string warning = "";
        var existing = current.Servers.Concat(current.DeletedServers).ToArray();
        var logins = existing.Select(Login).ToHashSet();
        var ids = existing.Select(p => p.ImportId).ToHashSet();
        var repairs = new Dictionary<string, ServerProfile>();
        if (includeKeyRepairs && source == ConnectionSource.FinalShell)
        {
            foreach (var entry in existing.Where(s => s.ImportId != null).GroupBy(s => s.ImportId!))
                if (entry.Count() == 1 && entry.First() is { Authentication: AuthenticationKind.PrivateKey, ManagedKeyId: null } profile &&
                    string.IsNullOrWhiteSpace(profile.KeyPath) && !current.DeletedServers.Contains(profile))
                    repairs.Add(entry.Key, profile);
        }
        void Add(ConnectionCandidate row)
        {
            try
            {
                if (row.Port is < 1 or > 65535 || row.Host.Length > 255 || row.User.Length > 256 ||
                    row.Name.Length > 256 || row.Folder.Length > 1024 || Parts(row.Folder).Length > 32 ||
                    row.Notes is { Length: > 4096 } || row.Notes?.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) == true ||
                    (row.Name + row.Host + row.User + row.Folder).Any(char.IsControl))
                    throw new ArgumentException();
                var host = ServerProfile.NormalizeHost(row.Host);
                row = row with { Host = host, Name = string.IsNullOrWhiteSpace(row.Name) ? host : row.Name.Trim(),
                    Folder = string.Join('/', Parts(row.Folder)), User = row.User.Trim() };
                var id = SourceId(source, row);
                if (row.Key && repairs.Remove(id, out var target) && Login(target) == Identity(row))
                {
                    // A repair can only fill an empty key assignment on the original, unchanged login.
                    row = row with { RepairId = target.Id, Name = target.Name, Notes = target.Notes };
                }
                else if (ids.Contains(id) || !logins.Add(Identity(row))) { duplicates++; return; }
                ids.Add(id);
                rows.Add(row);
                if (rows.Count > 10000) throw new InvalidDataException(CoreMessages.T("一次最多预览 10000 条连接。"));
            }
            catch (ArgumentException) { invalid++; }
        }
        var directory = Directory.Exists(path);
        if (source == ConnectionSource.FinalShell)
        {
            if (!directory) throw new InvalidDataException(CoreMessages.T("请使用 FinalShell 文件夹导入。"));
            FinalShell(path, Add, ref invalid, ref unsupported);
            return new(rows,invalid,unsupported,duplicates,warning);
        }
        if (directory && source is not (ConnectionSource.Xshell or ConnectionSource.RemoteDesktop))
            throw new InvalidDataException(CoreMessages.T("请选择配置文件。"));
        var files = directory ? Directory.EnumerateFiles(path, source == ConnectionSource.Xshell ? "*.xsh" : "*.rdp",
            new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 24, AttributesToSkip = FileAttributes.ReparsePoint,
                MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true }).Take(20001).Order(IgnoreCase) : Enumerable.Repeat(path,1);
        long bytes = 0;
        int count = 0;
        foreach (string file in files)
        {
            if (++count > 20000) throw new InvalidDataException(CoreMessages.T("配置文件过多，请分批导入。"));
            try
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > 8_388_608) { invalid++; continue; }
                if ((bytes += info.Length) > 67_108_864) throw new InvalidDataException(CoreMessages.T("文件总量超过 64 MB，请分批导入。"));
                var text = ReadText(file);
                string folder = directory ? Path.GetDirectoryName(Path.GetRelativePath(path,file)) ?? "" : "";
                string name = Path.GetFileNameWithoutExtension(file);
                switch (source)
                {
                    case ConnectionSource.OpenSsh: OpenSsh(text, Add, out warning); break;
                    case ConnectionSource.Csv: Csv(text, Add, ref invalid, ref unsupported); break;
                    case ConnectionSource.RemoteDesktop: Rdp(text, name, folder, Add); break;
                    case ConnectionSource.Xshell:
                    case ConnectionSource.PuTTY:
                    case ConnectionSource.WinScp:
                        Sessions(source,text,name,folder,Add,ref unsupported); break;
                    default: throw new InvalidDataException(CoreMessages.T("请使用 FinalShell 文件夹导入。"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or FormatException)
            { invalid++; }
        }
        return new(rows,invalid,unsupported,duplicates,warning);
    }

    public static Workspace Merge(Workspace current, ConnectionSource source, IEnumerable<ConnectionCandidate> chosen)
    {
        var next = current.Copy();
        var existing = next.Servers.Concat(next.DeletedServers).ToArray();
        var logins = existing.Select(Login).ToHashSet();
        var ids = existing.Select(p => p.ImportId).ToHashSet();
        var groups = next.Groups.GroupBy(g => (g.ParentId, g.Name.ToUpperInvariant())).ToDictionary(g => g.Key,g => g.First().Id);
        foreach (var row in chosen)
        {
            var id = SourceId(source,row);
            if (ids.Contains(id) || !logins.Add(Identity(row))) continue;
            ids.Add(id);
            Guid? parent = null;
            foreach (string name in Parts(row.Folder))
            {
                var key = (parent,name.ToUpperInvariant());
                if (!groups.TryGetValue(key,out var group))
                {
                    group = Guid.NewGuid();
                    next.Groups.Add(new(group,name,parent));
                    groups[key] = group;
                }
                parent = group;
            }
            next.Servers.Add(new(Guid.NewGuid(), row.Name, row.Host, row.Port, row.User, parent,
                row.Key ? AuthenticationKind.PrivateKey : AuthenticationKind.Password, ImportId:id, Encoding:row.Encoding, Notes:row.Notes,
                ImportNote:row.Note.Length == 0 ? null : row.Note, RequiresProxy:row.Proxy, Protocol:row.Protocol, RdpDisplay:row.RdpDisplay));
        }
        return next;
    }

    private static string ReadText(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        if (data.Length > 1 && data[0] == 0xff && data[1] == 0xfe) return Encoding.Unicode.GetString(data,2,data.Length-2);
        if (data.Length > 1 && data[0] == 0xfe && data[1] == 0xff) return Encoding.BigEndianUnicode.GetString(data,2,data.Length-2);
        try { return new UTF8Encoding(false,true).GetString(data).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetString(data); }
    }
    private static int Port(string value, int fallback = 22) => string.IsNullOrWhiteSpace(value) ? fallback :
        int.TryParse(value, out var number) ? number : -1;
    private static bool Set(string val) => val.Length > 0 && val != "0" && !IgnoreCase.Equals(val,"none");

    // This parser records opaque references. Only the optional FinalShell migration resolves them.
    private static void FinalShell(string root, Action<ConnectionCandidate> add, ref int invalid, ref int unsupported)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var conn = Path.Combine(root, "conn");
        if (Directory.Exists(conn)) root = conn;
        if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException(CoreMessages.T("请选择真实的 FinalShell 连接目录。"));
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint,
            MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true };
        IEnumerable<string> Configs(string directory, int depth)
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.json", options))
            {
                var name = Path.GetFileName(file);
                if (name.ToLowerInvariant() is "folder.json" or "folder_config.json" or "connect_config.json" ||
                    name.EndsWith("_folder.json",StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith("_folder_config.json",StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith("_connect_config.json",StringComparison.OrdinalIgnoreCase)) yield return file;
            }
            if (depth >= 24) yield break;
            foreach (var sub in Directory.EnumerateDirectories(directory, "*", options))
            {
                if (Path.GetFileName(sub).ToLowerInvariant() is "backup" or "deleted" or "sync" or "temp" or "jre" or
                    "theme" or "lib-run" or "update" or "secret" or "keys") continue;
                foreach (var file in Configs(sub,depth+1)) yield return file;
            }
        }
        var folders = new Dictionary<string,(string Name,string Parent,string Path)>();
        var physical = new Dictionary<string,string?>();
        var entries = new List<(ConnectionCandidate Row,string Parent,string Path,long Order)>();
        int count = 0;
        long total = 0;
        foreach (var file in Configs(root,0).Take(20001).Order(IgnoreCase))
        {
            if (++count > 20000) throw new InvalidDataException(CoreMessages.T("配置文件过多，请分批导入。"));
            try
            {
                var info = new FileInfo(file);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length > 2_000_000) { invalid++; continue; }
                if ((total += info.Length) > 67_108_864) throw new InvalidDataException(CoreMessages.T("文件总量超过 64 MB，请分批导入。"));
                using var stream = info.OpenRead();
                using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true });
                var obj = doc.RootElement;
                if (obj.ValueKind != JsonValueKind.Object) { invalid++; continue; }
                string Get(params string[] names)
                {
                    foreach (var field in names)
                    {
                        if (!obj.TryGetProperty(field, out var value)) continue;
                        if (value.ValueKind == JsonValueKind.String) return value.GetString()!.Trim();
                        if (value.ValueKind == JsonValueKind.Number) return value.GetRawText();
                    }
                    return "";
                }
                if (long.TryParse(Get("delete_time"),out var deleted) && deleted > 0) continue;
                string id = Get("id"), name = Get("name"), parent = Get("parent_id");
                if (id.Length == 0) id = "file/" + Path.GetRelativePath(root,file).Replace('\\','/');
                if (id.Length > 1024 || parent.Length > 1024 || name.Length > 256 || id.Any(char.IsControl))
                { invalid++; continue; }
                var location = Path.GetDirectoryName(file)!;
                if (!file.EndsWith("connect_config.json",StringComparison.OrdinalIgnoreCase))
                {
                    if (name.Length == 0 || !folders.TryAdd(id,(name,parent,location))) { invalid++; continue; }
                    if (!physical.TryAdd(location,name)) physical[location] = null;
                    continue;
                }
                var protocol = Get("conection_type","connection_type","protocol").ToLowerInvariant();
                if (protocol is not ("" or "100" or "101" or "ssh" or "rdp")) { unsupported++; continue; }
                bool rdp = protocol is "101" or "rdp";
                bool NetworkReference(string key) => Get(key).ToLowerInvariant() is not ("" or "0" or "-1" or "null" or "none" or "false")
                    || obj.TryGetProperty(key,out var flag) && flag.ValueKind == JsonValueKind.True;
                bool useKey = !rdp && Get("authentication_type") == "2";
                var keyId = Get("secret_key_id");
                var reference = keyId is "" or "0" or "-1" or "null" ? "connection/" + id : "key/" + keyId;
                var keyPath = Get("private_key_path", "key_path", "identity_file");
                var row = new ConnectionCandidate(name, Get("host","hostname"), Port(Get("port"),rdp ? 3389 : 22),
                    Get("user_name","username","user"), Protocol:rdp ? ProtocolKind.Rdp : ProtocolKind.Ssh,
                    Key:useKey, Proxy:NetworkReference("proxy_id") ||
                        NetworkReference("proxy_enabled") || NetworkReference("proxy_host") || NetworkReference("jump_server_id"))
                {
                    Origin = "finalshell/server/" + id,
                    KeyReference = useKey ? reference : null,
                    KeyFile = useKey && keyPath.Length > 0 ? new(reference, name, keyPath, location) : null,
                    Encoding = TerminalEncodings.CanonicalName(Get("terminal_encoding")),
                    Notes = Get("remark","notes","note","description","comment","memo") is { Length: > 0 } note ? note : null,
                    HasForwards = obj.TryGetProperty("port_forwarding_list",out var list) &&
                        list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0
                };
                long.TryParse(Get("order"),out var order);
                entries.Add((row,parent,location,order));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            { invalid++; }
        }
        var ambiguous = entries.GroupBy(e => e.Row.Origin).Where(g => g.Count() > 1 && g.Any(e => e.Row.Key))
            .Select(g => g.Key).ToHashSet();
        foreach (var entry in entries.OrderBy(x => x.Order).ThenBy(x => x.Row.Name))
        {
            if (ambiguous.Contains(entry.Row.Origin)) { invalid++; continue; }
            var parts = new Stack<string>();
            var seen = new HashSet<string>();
            var parent = entry.Parent;
            var location = entry.Path;
            while (folders.TryGetValue(parent, out var folder) && seen.Add(parent) && parts.Count < 32)
            {
                parts.Push(folder.Name);
                parent = folder.Parent;
                location = folder.Path == root ? root : Path.GetDirectoryName(folder.Path)!;
            }
            if (folders.ContainsKey(parent)) { invalid++; continue; } // Cyclic or excessively deep parent chain.
            while (location != root)
            {
                parts.Push(physical.GetValueOrDefault(location) ?? Path.GetFileName(location));
                location = Path.GetDirectoryName(location)!;
            }
            add(entry.Row with { Folder = string.Join('/',parts) });
        }
    }

    private static void OpenSsh(string text, Action<ConnectionCandidate> add, out string warning)
    {
        // Respect the first supplied value, including Host * defaults above or below literal entries.
        var global = new Dictionary<string,string>(IgnoreCase);
        var hosts = new Dictionary<string,Dictionary<string,string>>(IgnoreCase);
        List<Dictionary<string,string>> current = [global];
        bool partial = false;
        foreach (string line in text.Split('\n'))
        {
            var s = line.Trim();
            if (s.Length == 0 || s.StartsWith('#')) continue;
            int i = s.IndexOfAny([' ', '\t', '=']);
            if (i < 0) continue;
            string key = s[..i].ToLowerInvariant(), value = s[i..].TrimStart(' ', '\t', '=').Split('#',2)[0].Trim().Trim('"');
            if (key == "include") { partial = true; continue; }
            if (key == "match") { partial = true; current.Clear(); continue; }
            if (key == "host")
            {
                current.Clear();
                if (value == "*") { current.Add(global); current.AddRange(hosts.Values); continue; }
                foreach (var alias in value.Split([' ','\t'],StringSplitOptions.RemoveEmptyEntries))
                {
                    if (alias.IndexOfAny(['*','?','!']) >= 0) { partial = true; continue; }
                    if (hosts.Count > 10000) throw new InvalidDataException(CoreMessages.T("Host 列表过大，请分批导入。"));
                    if (!hosts.TryGetValue(alias, out var config)) hosts.Add(alias,config = new(global,IgnoreCase));
                    current.Add(config);
                }
                continue;
            }
            if (key is "user" or "hostname" or "port" or "identityfile" or "proxyjump" or "proxycommand")
                foreach (var options in current) options.TryAdd(key,value);
        }
        foreach (var (alias,options) in hosts)
        {
            string Get(string key) => options.GetValueOrDefault(key,"");
            add(new(alias,options.GetValueOrDefault("hostname",alias).Replace("%h",alias), Port(Get("port")),Get("user"),
                Key:Set(Get("identityfile")),Proxy:partial || Set(Get("proxyjump")) || Set(Get("proxycommand"))));
        }
        warning = partial ? "未展开 Include、Match 或复杂匹配规则，请在连接前核对网络设置。" : "";
    }

    private static void Csv(string text, Action<ConnectionCandidate> add, ref int invalid, ref int unsupported)
    {
        using var parser = new TextFieldParser(new StringReader(text)) { HasFieldsEnclosedInQuotes = true };
        parser.SetDelimiters(",");
        var titles = parser.ReadFields() ?? [];
        int Find(params string[] names) => Array.FindIndex(titles, t => names.Contains(t.Trim(),IgnoreCase));
        int host = Find("host","hostname","ip","主机","地址","主机地址"), name = Find("name","名称"), port = Find("port","端口"),
            user = Find("user","username","用户名"), folder = Find("group","folder","分组"), protocol = Find("protocol","协议"),
            notes = Find("note","notes","description","comment","备注","说明"), encoding = Find("encoding","编码","终端编码"),
            key = Find("requireskey","需私钥");
        var proxies = Enumerable.Range(0,titles.Length).Where(i => titles[i].Trim().ToLowerInvariant() is
            "proxy" or "proxyhost" or "proxyjump" or "proxycommand" or "gateway" or "route" or "requiresproxy" or
            "代理" or "代理服务器" or "网关" or "跳板机" or "网络路径").ToArray();
        if (host < 0) throw new InvalidDataException(CoreMessages.T("CSV 首行需要“主机”或 Host 列，可先保存示例模板。"));
        while (!parser.EndOfData)
        {
            try
            {
                var values = parser.ReadFields() ?? [];
                string Get(int i) => i >= 0 && i < values.Length ? values[i] : "";
                string kind = Get(protocol).ToUpperInvariant();
                if (kind is not ("" or "SSH" or "SSH2" or "SFTP" or "RDP")) { unsupported++; continue; }
                bool desktop = kind == "RDP";
                bool Enabled(int i) => Set(Get(i)) && Get(i).ToLowerInvariant() is not ("false" or "no" or "direct" or "直连" or "否");
                add(new(Get(name),Get(host),Port(Get(port),desktop ? 3389 : 22),Get(user),Get(folder),
                    desktop ? ProtocolKind.Rdp : ProtocolKind.Ssh, Key:!desktop && Enabled(key), Proxy:proxies.Any(Enabled))
                {
                    Notes = Get(notes) is { Length: > 0 } note ? note : null,
                    Encoding = TerminalEncodings.CanonicalName(Get(encoding))
                });
            }
            catch (MalformedLineException) { invalid++; }
        }
    }

    private static void Rdp(string text, string name, string folder, Action<ConnectionCandidate> add)
    {
        var entries = new Dictionary<string,string>(IgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Trim().Split(':', 3);
            if (parts.Length != 3) continue;
            switch (parts[0].ToLowerInvariant())
            {
                case "full address" or "username" or "server port" or "gatewayhostname" or "gatewayusagemethod":
                    entries.Add(parts[0], parts[2]);
                    break;
                case "desktopwidth" or "desktopheight" or "screen mode id":
                    if (parts[1].Equals("i", StringComparison.OrdinalIgnoreCase))
                        entries[parts[0]] = parts[2].Trim();
                    break;
            }
        }
        string host = entries.GetValueOrDefault("full address","");
        string port = entries.GetValueOrDefault("server port","");
        if (host.Contains(':') && (host.StartsWith('[') ? host.Contains("]:") : host.Count(c => c == ':') == 1))
        {
            int colon = host.LastIndexOf(':');
            port = host[(colon+1)..]; host = host[..colon];
        }
        bool fullScreen = entries.GetValueOrDefault("screen mode id") == "2";
        RdpDisplaySettings? display = fullScreen ? new(FullScreen:true) : null;
        if (int.TryParse(entries.GetValueOrDefault("desktopwidth"), out int width) &&
            int.TryParse(entries.GetValueOrDefault("desktopheight"), out int height) &&
            RdpDisplaySettings.IsValidSize(width, height))
            display = new(width, height, fullScreen);
        add(new(name,host,Port(port,3389),entries.GetValueOrDefault("username",""),folder,ProtocolKind.Rdp,
            Proxy:Set(entries.GetValueOrDefault("gatewayhostname","")) || entries.GetValueOrDefault("gatewayusagemethod") is "1" or "2" or "3",
            RdpDisplay:display));
    }

    private static void Sessions(ConnectionSource source, string text, string filename, string folder,
        Action<ConnectionCandidate> add, ref int unsupported)
    {
        const string prefix = @"HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\";
        var settings = new Dictionary<string,string>(IgnoreCase);
        string name = filename, group = folder;
        bool xs = source == ConnectionSource.Xshell, putty = source == ConnectionSource.PuTTY;
        bool active = xs;
        int skipped = 0;
        void Finish()
        {
            if (!active || IgnoreCase.Equals(name,"Default Settings")) return;
            string Get(string key) => settings.GetValueOrDefault(key,"");
            var protocol = Get("Protocol").ToLowerInvariant();
            if (protocol is not ("" or "ssh" or "ssh2" or "sftp" or "scp") || Get("FSProtocol") is not ("" or "0" or "1" or "2"))
            { skipped++; return; }
            var host = Get(xs ? "Host" : "HostName");
            var user = Get("UserName");
            var note = new[] { "note", "notes", "description", "comment" }.Select(Get).FirstOrDefault(n => n.Length > 0);
            if (source == ConnectionSource.WinScp) { host = Uri.UnescapeDataString(host); user = Uri.UnescapeDataString(user); }
            add(new(name, host, Port(Get("PortNumber") is { Length: > 0 } configured ? configured : Get("Port")), user, group,
                Key:Set(Get("PublicKeyFile")) || Set(Get("UserKey")) || Set(Get("PrivateKeyFile")),
                Proxy:Set(Get("ProxyMethod")) || Set(Get("Tunnel")) || Set(Get("Proxy")) || Set(Get("ProxyName")))
            { Notes = source == ConnectionSource.WinScp && note != null ? Uri.UnescapeDataString(note) : note });
        }
        foreach (string line in text.Split('\n'))
        {
            string s = line.Trim();
            if (s.StartsWith('[') && s.EndsWith(']'))
            {
                if (xs) continue;
                Finish(); settings.Clear();
                var section = s[1..^1];
                var start = putty ? prefix : @"Sessions\";
                active = section.StartsWith(start,StringComparison.OrdinalIgnoreCase);
                if (!active) continue;
                var parts = Parts(Uri.UnescapeDataString(section[start.Length..]).TrimStart('\uFEFF'));
                name = parts.LastOrDefault() ?? "";
                group = string.Join('/',parts.SkipLast(1));
                continue;
            }
            int split = s.IndexOf('=');
            if (!active || split <= 0) continue;
            var key = s[..split].Trim().Trim('"').ToLowerInvariant();
            if (key is not ("host" or "hostname" or "port" or "portnumber" or "protocol" or "fsprotocol" or "username" or
                "publickeyfile" or "privatekeyfile" or "userkey" or "proxymethod" or "proxyname" or "tunnel" or "proxy" or
                "note" or "notes" or "description" or "comment")) continue;
            var value = s[(split+1)..].Trim().Trim('"');
            if (putty && value.StartsWith("dword:",StringComparison.OrdinalIgnoreCase))
                value = int.TryParse(value[6..],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out int n) ? n.ToString() : "-1";
            else if (putty) value = value.Replace(@"\\",@"\");
            settings[key] = value;
        }
        Finish();
        unsupported += skipped;
    }
}
