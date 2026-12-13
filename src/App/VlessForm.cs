using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

// Only held for the editor lifetime. Never include the form or user ID in diagnostic strings.
internal sealed class VlessForm(string host, int port, string userId, Dictionary<string, string> options)
{
    internal string Host { get; } = host;
    internal int Port { get; } = port;
    internal string UserId { get; } = userId;
    internal Dictionary<string, string> Options { get; } = options;
    internal static VlessForm From(VlessNode node) => node.ForEditing();

    internal VlessNode ToNode()
    {
        string address = ServerProfile.NormalizeHost(Host);
        if (address.Contains(':')) address = $"[{address}]";
        if (Port is < 1 or > 65535) throw new ArgumentException(Ui.T("端口须在 1 到 65535 之间。"));
        string query = string.Join("&", Options.Select(p =>
            $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        return VlessNode.Parse($"vless://{Uri.EscapeDataString(UserId)}@{address}:{Port}?{query}");
    }
}
