using System.Drawing;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using System.Windows.Media;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    // Construct the actual Windows RDP control on the isolated desktop.
    // Never call Connect or use a real endpoint or account in this check.
    private static void CheckDesktopControl()
    {
        static Size CheckFill(WindowsFormsHost host, AxHost control)
        {
            var dpi = VisualTreeHelper.GetDpi(host);
            var client = control.ClientSize;
            double width = host.ActualWidth * dpi.DpiScaleX, height = host.ActualHeight * dpi.DpiScaleY;
            if (!control.IsHandleCreated || client.Width <= 0 || client.Height <= 0 ||
                Math.Abs(client.Width - width) > 2 || Math.Abs(client.Height - height) > 2 ||
                Math.Abs(control.Left) > 2 || Math.Abs(control.Top) > 2)
                throw new Exception($"RDP client {client} at {control.Location} did not fill the {width:F1}x{height:F1} pixel host.");
            return client;
        }

        foreach (var display in new RdpDisplaySettings?[]
            { null, new(), new(1536, 960), new(1536, 960, true), new(1601, 997), new(FullScreen: true) })
        {
            bool full = display?.FullScreen == true;
            var profile = new ServerProfile(Guid.NewGuid(), "Desktop", "desktop.invalid", 3397,
                full ? @"EXAMPLE\demo" : "demo@example.invalid", Protocol: ProtocolKind.Rdp, RdpDisplay: display);
            var window = new WorkspaceDesktop(profile)
                { ShowActivated = false, ShowInTaskbar = false, Width = 913, Height = 641 };
            try
            {
                window.Show();
                dynamic rdp = window.Prepare(profile, Guid.NewGuid().ToString("N"));
                dynamic options = rdp.AdvancedSettings9;
                if (rdp.Connected != 0 || rdp.Server != profile.Host || options.RDPPort != profile.Port ||
                    rdp.UserName != (full ? "demo" : profile.Username) || (full && rdp.Domain != "EXAMPLE") ||
                    !options.EnableCredSspSupport || options.AuthenticationLevel != 2)
                    throw new Exception("RDP control did not retain target or authentication settings offline.");

                var host = Visuals<WindowsFormsHost>(window).Single();
                if (host.Child is not AxHost control) throw new Exception("Missing Windows RDP ActiveX control.");
                var client = CheckFill(host, control);
                var monitor = Screen.FromControl(control).Bounds.Size;
                var expected = display is { Width: int width, Height: int height }
                    ? new Size(width, height) : full ? monitor : client;
                if (rdp.DesktopWidth != expected.Width || rdp.DesktopHeight != expected.Height ||
                    options.SmartSizing != (expected != (full ? monitor : client)))
                    throw new Exception($"RDP {display} expected {expected}, got {rdp.DesktopWidth}x{rdp.DesktopHeight}, " +
                        $"SmartSizing={options.SmartSizing}, client={client}, monitor={monitor}.");

                if (full) continue;
                window.Width = 707;
                window.Height = 503;
                window.UpdateLayout();
                var smaller = CheckFill(host, control);
                if (smaller.Width >= client.Width || smaller.Height >= client.Height || rdp.Connected != 0)
                    throw new Exception($"Offline RDP client did not shrink from {client} to {smaller}.");
                if (display?.Width != null && (rdp.DesktopWidth != expected.Width || rdp.DesktopHeight != expected.Height ||
                    !options.SmartSizing))
                    throw new Exception($"Resizing the RDP window changed the fixed desktop {expected} or disabled scaling.");
            }
            finally { window.Close(); }
        }
        Console.WriteLine("PASS Windows RDP control prepared offline with synthetic credentials, custom port, domain, UPN, client pixels, full screen, fixed and custom sizes, SmartSizing and resize.");
    }
}
