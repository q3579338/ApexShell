using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace SshWorkbench.Desktop;

internal sealed class DetachedTabWindow : Window
{
    internal MainWindow WorkspaceWindow { get; }

    internal DetachedTabWindow(MainWindow main, MainWindow.SessionTab tab, Point? dropPoint)
    {
        WorkspaceWindow = main;
        Icon = main.Icon;
        Title = Ui.F($"{tab.Name}  ·  ApexShell  ·  关闭窗口返回标签");
        Width = 980;
        Height = 680;
        MinWidth = 480;
        MinHeight = 360;
        Content = tab.View;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var anchor = dropPoint ?? main.PointToScreen(new Point(main.ActualWidth / 2, main.ActualHeight / 2));
        SourceInitialized += (_, _) => PlaceOnMonitor(anchor, dropPoint.HasValue);
    }

    private void PlaceOnMonitor(Point anchor, bool atPointer)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var pixel = new System.Drawing.Point((int)Math.Round(anchor.X), (int)Math.Round(anchor.Y));
        var work = System.Windows.Forms.Screen.FromPoint(pixel).WorkingArea;
        var size = new Size(Width, Height);
        // Move the HWND onto the target monitor first so WPF receives its per-monitor DPI.
        const uint keepZAndFocus = 0x0004 | 0x0010;
        SetWindowPos(handle, IntPtr.Zero, work.Left, work.Top, 0, 0, keepZAndFocus | 0x0001);
        var dpi = VisualTreeHelper.GetDpi(this);
        int width = Math.Min(work.Width, (int)Math.Round(size.Width * dpi.DpiScaleX));
        int height = Math.Min(work.Height, (int)Math.Round(size.Height * dpi.DpiScaleY));
        int left = pixel.X - (atPointer ? (int)(64 * dpi.DpiScaleX) : width / 2);
        int top = pixel.Y - (atPointer ? (int)(14 * dpi.DpiScaleY) : height / 2);
        SetWindowPos(handle, IntPtr.Zero, Math.Clamp(left, work.Left, work.Right - width),
            Math.Clamp(top, work.Top, work.Bottom - height), width, height, keepZAndFocus);
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
