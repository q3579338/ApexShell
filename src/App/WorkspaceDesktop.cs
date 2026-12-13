using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms.Integration;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

// The Windows RDP control accepts a password in memory. Keep the normal mstsc
// launcher for connections without a password in the portable workspace.
internal sealed class WorkspaceDesktop : Window
{
    private sealed class ClientControl() : System.Windows.Forms.AxHost("A0C63C30-F08D-4AB4-907C-34905D770C7D")
    {
        internal object Client => GetOcx() ?? throw new InvalidOperationException();
    }

    private static readonly Guid Events = new("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6");
    private const int Disconnected = 4;
    private readonly ClientControl control = new();
    private readonly WindowsFormsHost host = new();
    private object? client;
    private bool subscribed;

    internal WorkspaceDesktop(ServerProfile server)
    {
        Title = $"{server.Name} · {Ui.T("远程桌面")} — ApexShell";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(area.Width, (server.RdpDisplay?.Width ?? 1280) + 16);
        Height = Math.Min(area.Height, (server.RdpDisplay?.Height ?? 800) + 40);
        Background = System.Windows.Media.Brushes.Black;
        Content = host;
        host.Child = control;
        Closed += (_, _) => Release();
    }

    internal static bool TryOpen(ServerProfile server, string password)
    {
        WorkspaceDesktop? window = null;
        try
        {
            window = new(server);
            window.Show();
            window.Prepare(server, password);
            window.Connect();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            window?.Close();
            // COM details may contain user-supplied data.
            return false;
        }
    }

    internal object Prepare(ServerProfile server, string password)
    {
        server.ValidateForConnection();
        if (server.Protocol != ProtocolKind.Rdp || string.IsNullOrWhiteSpace(server.Username) || string.IsNullOrEmpty(password))
            throw new ArgumentException();
        UpdateLayout();
        control.CreateControl();
        client = control.Client;
        dynamic rdp = client;
        dynamic settings = rdp.AdvancedSettings9;
        rdp.Server = server.Host;
        int separator = server.Username.IndexOf('\\');
        if (separator > 0)
        {
            rdp.Domain = server.Username[..separator];
            rdp.UserName = server.Username[(separator + 1)..];
        }
        else rdp.UserName = server.Username;
        settings.RDPPort = server.Port;
        settings.EnableCredSspSupport = true;
        settings.AuthenticationLevel = (uint)2;
        settings.RedirectClipboard = true;
        settings.SmartSizing = true;
        settings.DisplayConnectionBar = true;
        var monitor = System.Windows.Forms.Screen.FromControl(control).Bounds;
        rdp.DesktopWidth = server.RdpDisplay?.Width ?? Math.Clamp(monitor.Width, 200, 8192);
        rdp.DesktopHeight = server.RdpDisplay?.Height ?? Math.Clamp(monitor.Height, 200, 8192);
        rdp.ColorDepth = 32;
        rdp.FullScreen = server.RdpDisplay?.FullScreen == true;
        ComEventsHelper.Combine(client, Events, Disconnected, (Action<int>)OnDisconnected);
        subscribed = true;
        settings.ClearTextPassword = password;
        return client;
    }

    private void Connect()
    {
        ((dynamic)client!).Connect();
        control.Focus();
    }

    private void OnDisconnected(int reason)
    {
        // Dispose after returning to the control, never from its COM callback.
        Dispatcher.BeginInvoke(() =>
        {
            if (client == null || !IsVisible) return;
            if (reason is not (1 or 2 or 3))
                MessageBox.Show(this, Ui.F($"远程桌面连接已断开（代码 {reason}）。请检查网络、用户名和密码。"),
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
        });
    }

    private void Release()
    {
        object? active = client;
        client = null;
        if (active != null)
        {
            try
            {
                if (subscribed) ComEventsHelper.Remove(active, Events, Disconnected, (Action<int>)OnDisconnected);
                dynamic rdp = active;
                if (rdp.Connected != 0) rdp.Disconnect();
            }
            catch (Exception ex) when (ex is COMException or InvalidComObjectException) { }
        }
        host.Dispose();
    }
}
