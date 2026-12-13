using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal sealed class VlessNode
{
    public string Host { get; }
    public int Port { get; }
    internal JsonObject Outbound { get; }
    private readonly string link;

    private VlessNode(string link, string host, int port, JsonObject outbound) =>
        (this.link, Host, Port, Outbound) = (link, host, port, outbound);

    internal RouteSettings Protect(PortableVault? vault = null)
    {
        var bytes = Encoding.UTF8.GetBytes(link);
        try
        {
            var sealedNode = WorkspaceFiles.Protect(bytes, "vless-node", vault);
            return new RouteSettings(RouteKind.Vless, Host, Port, ProtectedNode: Convert.ToBase64String(sealedNode));
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static VlessNode Load(RouteSettings route, PortableVault? vault = null)
    {
        try
        {
            var bytes = WorkspaceFiles.Unprotect(Convert.FromBase64String(route.ProtectedNode ?? ""), "vless-node", vault);
            try { return Parse(Encoding.UTF8.GetString(bytes)); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        { throw new ArgumentException(Ui.T("当前 Windows 用户无法读取这个 VLESS 节点，请在代理设置中重新粘贴链接。")); }
    }

    private static Dictionary<string, string> ReadOptions(Uri uri)
    {
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(parts[0]);
            var content = parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : "";
            if (!query.TryAdd(key, content) || content.Any(char.IsControl)) throw new ArgumentException(Ui.T("节点参数重复或含有无效字符。"));
        }
        return query;
    }

    internal VlessForm ForEditing()
    {
        var uri = new Uri(link);
        return new VlessForm(Host, Port, Uri.UnescapeDataString(uri.UserInfo), ReadOptions(uri));
    }

    internal static VlessNode Parse(string value)
    {
        var link = value.Trim();
        if (link.Length is 0 or > 16384 || link.Any(char.IsControl) ||
            !Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != "vless" ||
            uri.Port is < 1 or > 65535 || uri.AbsolutePath is not ("" or "/"))
            throw new ArgumentException(Ui.T("请粘贴包含节点地址和端口的 vless:// 分享链接。"));
        var host = ServerProfile.NormalizeHost(uri.IdnHost);
        string id = Uri.UnescapeDataString(uri.UserInfo);
        if (string.IsNullOrWhiteSpace(id) || id.Any(char.IsControl) || id.Contains(':') ||
            (!Guid.TryParseExact(id, "D", out _) && Encoding.UTF8.GetByteCount(id) > 30))
            throw new ArgumentException(Ui.T("VLESS 节点的用户标识无效。"));
        var query = ReadOptions(uri);
        string Take(string key, string fallback = "") => query.Remove(key, out var v) && v.Length > 0 ? v : fallback;
        string network = Take("type", "tcp").ToLowerInvariant();
        string security = Take("security", "none").ToLowerInvariant();
        string flow = Take("flow");
        string encoding = Take("encryption", "none");
        if (network is "tcp" or "raw") network = "raw";
        if (network is not ("raw" or "ws" or "grpc" or "xhttp" or "httpupgrade"))
            throw new ArgumentException(Ui.T("此链接的传输类型暂不支持。可使用本机代理软件的 SOCKS5 端口。"));
        if (security is not ("none" or "tls" or "reality") || Take("headerType", "none") != "none")
            throw new ArgumentException(Ui.T("此链接的安全或传输头设置暂不支持。"));
        if (flow is not ("" or "xtls-rprx-vision" or "xtls-rprx-vision-udp443") || flow.Length > 0 && network != "raw")
            throw new ArgumentException(Ui.T("节点的 flow 与传输类型不匹配。"));
        var stream = new JsonObject { ["network"] = network, ["security"] = security };
        if (security is "tls" or "reality")
        {
            string sni = Take("sni", host);
            string fp = Take("fp", security == "reality" ? "chrome" : "");
            var tls = new JsonObject { ["serverName"] = sni };
            if (fp.Length != 0) tls["fingerprint"] = fp;
            if (security == "reality")
            {
                if (network is "ws" or "httpupgrade") throw new ArgumentException(Ui.T("REALITY 与此传输类型不兼容。"));
                string pbk = Take("pbk");
                if (pbk.Length == 0) throw new ArgumentException(Ui.T("REALITY 节点缺少 pbk 参数。"));
                tls["password"] = pbk;
                tls["shortId"] = Take("sid");
                if (Take("spx") is { Length: > 0 } spider) tls["spiderX"] = spider;
                if (Take("pqv") is { Length: > 0 } verify) tls["mldsa65Verify"] = verify;
            }
            else
            {
                if (Take("allowInsecure", "0") is not ("0" or "false")) throw new ArgumentException(Ui.T("该链接要求跳过 TLS 证书校验。请选择可校验证书的节点。"));
                if (Take("alpn") is { Length: > 0 } alpn)
                    tls["alpn"] = new JsonArray(alpn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
            }
            stream[security + "Settings"] = tls;
        }
        if (network is "ws" or "httpupgrade" or "xhttp")
        {
            var http = new JsonObject { ["path"] = Take("path", "/"), ["host"] = Take("host") };
            if (network == "xhttp") http["mode"] = Take("mode", "auto");
            stream[network + "Settings"] = http;
        }
        else if (network == "grpc")
        {
            string mode = Take("mode", "gun");
            if (mode is not ("gun" or "multi")) throw new ArgumentException(Ui.T("此 gRPC 模式暂不支持。"));
            stream["grpcSettings"] = new JsonObject { ["serviceName"] = Take("serviceName"), ["authority"] = Take("authority"), ["multiMode"] = mode == "multi" };
        }
        if (query.Count != 0) throw new ArgumentException(Ui.T("此链接含有尚未支持的附加参数。也可以使用本机代理软件的 SOCKS5 入口。"));
        var settings = new JsonObject { ["address"] = host, ["port"] = uri.Port, ["id"] = id, ["encryption"] = encoding, ["flow"] = flow };
        return new(link, host, uri.Port, new JsonObject { ["protocol"] = "vless", ["settings"] = settings, ["streamSettings"] = stream });
    }
}
