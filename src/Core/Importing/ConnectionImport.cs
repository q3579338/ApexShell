using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace SshWorkbench.Core.Importing;

public enum ConnectionSource { FinalShell, OpenSsh, PuTTY, WinScp, Xshell, RemoteDesktop, Csv }
public sealed record ConnectionCandidate(string Name, string Host, int Port, string User, string Folder = "",
    ProtocolKind Protocol = ProtocolKind.Ssh, bool Key = false, bool Proxy = false, RdpDisplaySettings? RdpDisplay = null)
{
    public string Note => string.Join("、", new[] { Proxy ? "需设置网络" : "", Key ? "需选择私钥" : "",
        User == "" && Protocol == ProtocolKind.Ssh ? "需填用户名" : "" }.Where(s => s.Length > 0));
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
    private static string SourceId(ConnectionSource source, ConnectionCandidate r) => $"client/{source}/" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Identity(r))));

    public static ConnectionPreview Read(ConnectionSource source, string path, Workspace current)
    {
        var rows = new List<ConnectionCandidate>();
        int invalid = 0, unsupported = 0, duplicates = 0;
        string warning = "";
        var existing = current.Servers.Concat(current.DeletedServers).ToArray();
        var logins = existing.Select(Login).ToHashSet();
        var ids = existing.Select(p => p.ImportId).ToHashSet();
        void Add(ConnectionCandidate row)
        {
            try
            {
                if (row.Port is < 1 or > 65535 || row.Host.Length > 255 || row.User.Length > 256 ||
                    row.Name.Length > 256 || row.Folder.Length > 1024 || Parts(row.Folder).Length > 32 ||
                    (row.Name + row.Host + row.User + row.Folder).Any(char.IsControl))
                    throw new ArgumentException();
                var host = ServerProfile.NormalizeHost(row.Host);
                row = row with { Host = host, Name = string.IsNullOrWhiteSpace(row.Name) ? host : row.Name.Trim(),
                    Folder = string.Join('/', Parts(row.Folder)), User = row.User.Trim() };
                if (ids.Contains(SourceId(source,row)) || !logins.Add(Identity(row))) { duplicates++; return; }
                rows.Add(row);
                if (rows.Count > 10000) throw new InvalidDataException(CoreMessages.T("一次最多预览 10000 条连接。"));
            }
            catch (ArgumentException) { invalid++; }
        }
        var directory = Directory.Exists(path);
        if (directory && source is not (ConnectionSource.Xshell or ConnectionSource.RemoteDesktop))
            throw new InvalidDataException(CoreMessages.T("请选择配置文件。"));
        var files = directory ? Directory.EnumerateFiles(path, source == ConnectionSource.Xshell ? "*.xsh" : "*.rdp",
            new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 24, AttributesToSkip = FileAttributes.ReparsePoint,
                MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true }).Order(IgnoreCase) : Enumerable.Repeat(path,1);
        long bytes = 0;
        foreach (string file in files)
        {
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
                row.Key ? AuthenticationKind.PrivateKey : AuthenticationKind.Password, ImportId:id,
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
            user = Find("user","username","用户名"), folder = Find("group","folder","分组"), protocol = Find("protocol","协议");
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
                add(new(Get(name),Get(host),Port(Get(port),desktop ? 3389 : 22),Get(user),Get(folder),
                    desktop ? ProtocolKind.Rdp : ProtocolKind.Ssh));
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
                case "full address" or "username" or "server port" or "gatewayhostname":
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
            Proxy:Set(entries.GetValueOrDefault("gatewayhostname","")), RdpDisplay:display));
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
            if (source == ConnectionSource.WinScp) { host = Uri.UnescapeDataString(host); user = Uri.UnescapeDataString(user); }
            add(new(name, host, Port(Get("PortNumber") is { Length: > 0 } configured ? configured : Get("Port")), user, group,
                Key:Set(Get("PublicKeyFile")) || Set(Get("UserKey")) || Set(Get("PrivateKeyFile")),
                Proxy:Set(Get("ProxyMethod")) || Set(Get("Tunnel")) || Set(Get("Proxy")) || Set(Get("ProxyName"))));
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
                "publickeyfile" or "privatekeyfile" or "userkey" or "proxymethod" or "proxyname" or "tunnel" or "proxy")) continue;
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
