using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;

namespace SshWorkbench.Desktop;

internal partial class AboutWindow : Window
{
    internal Action<Uri> OpenBrowser { get; set; } = uri =>
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();

    internal AboutWindow()
    {
        InitializeComponent();
        Logo.Source = (Icon as BitmapFrame)?.Decoder?.Frames.MaxBy(frame => frame.PixelWidth) ?? Icon;
        var assembly = typeof(AboutWindow).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        VersionText.Text = version?.Split('+')[0] ?? assembly.GetName().Version?.ToString(3) ?? "—";
    }

    private void OpenLink(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            OpenBrowser(e.Uri);
            Fallback.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            Address.Text = e.Uri.AbsoluteUri;
            Fallback.Visibility = Visibility.Visible;
            Address.Focus();
            Address.SelectAll();
        }
    }
}
