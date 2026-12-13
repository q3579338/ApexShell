using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    // Construct the actual Windows RDP control on the isolated desktop.
    // Never call Connect or use a real endpoint or account in this check.
    private static void CheckDesktopControl()
    {
        foreach (bool full in new[] { false, true })
        {
            var profile = new ServerProfile(Guid.NewGuid(), "Desktop", "desktop.invalid", 3397,
                full ? @"EXAMPLE\demo" : "demo@example.invalid", Protocol: ProtocolKind.Rdp,
                RdpDisplay: new(1536, 960, full));
            var window = new WorkspaceDesktop(profile) { ShowActivated = false, ShowInTaskbar = false };
            try
            {
                window.Show();
                dynamic rdp = window.Prepare(profile, Guid.NewGuid().ToString("N"));
                dynamic options = rdp.AdvancedSettings9;
                if (rdp.Connected != 0 || rdp.Server != profile.Host || options.RDPPort != profile.Port ||
                    rdp.UserName != (full ? "demo" : profile.Username) || (full && rdp.Domain != "EXAMPLE") ||
                    !options.EnableCredSspSupport || options.AuthenticationLevel != 2 ||
                    rdp.DesktopWidth != 1536 || rdp.DesktopHeight != 960 || !options.SmartSizing)
                    throw new Exception("RDP control did not retain target, display or authentication settings.");
            }
            finally { window.Close(); }
        }
        Console.WriteLine("PASS Windows RDP control prepared offline with synthetic credentials, custom port, display, domain and UPN.");
    }
}
