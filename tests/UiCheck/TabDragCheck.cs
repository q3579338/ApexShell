using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SshWorkbench.Desktop;

internal static partial class Program
{
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetCapture();
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] private struct TabWindowRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out TabWindowRect rect);

    private static async Task CheckTabDrag(MainWindow window, SessionPane first, SessionPane second)
    {
        var list = window.SessionTabs;
        var terminal = list.Items.Cast<MainWindow.SessionTab>().Single(t => t.Pane == first && t.Detail == null);
        var other = list.Items.Cast<MainWindow.SessionTab>().Single(t => t.Pane == second && t.Detail == null);
        var shell = first.ActiveShell;
        var secondShell = second.ActiveShell;
        var browser = first.TerminalWeb.CoreWebView2;
        bool wasShowingCommands = first.QuickCommands.Visibility == Visibility.Visible;
        var hwnd = new WindowInteropHelper(window).Handle;
        list.SelectedItem = terminal;
        window.Activate();
        window.UpdateLayout();
        Point Header(MainWindow.SessionTab tab, double part = .35)
        {
            list.ScrollIntoView(tab);
            window.UpdateLayout();
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(tab);
            return row.TranslatePoint(new Point(row.ActualWidth * part, row.ActualHeight / 2), window);
        }
        // Post only to the verified private window. This never moves the system pointer.
        async Task MouseMessage(int message, Point logical, bool held = false)
        {
            var p = PresentationSource.FromVisual(window)!.CompositionTarget.TransformToDevice.Transform(logical);
            var coords = (int)Math.Round(p.X) & 0xffff | ((int)Math.Round(p.Y) & 0xffff) << 16;
            if (!PostMessageW(hwnd, message, held ? 1 : 0, coords)) throw new Exception("Private window rejected a mouse message.");
            await Task.Delay(30);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
        async Task Start(MainWindow.SessionTab tab)
        {
            var at = Header(tab);
            // Wake WPF's HWND input provider without consulting the interactive desktop's cursor.
            SetCapture(hwnd);
            if (GetCapture() != hwnd) throw new Exception("Private HWND did not acquire native capture.");
            await MouseMessage(0x200, at);
            await MouseMessage(0x201, at, true);
            if (!window.TabStrip.IsMouseCaptured || list.SelectedItem != tab) throw new Exception("The tab header did not capture its left press.");
        }
        async Task Drop(Point at)
        {
            await MouseMessage(0x200, at, true);
            await MouseMessage(0x202, at);
            if (window.TabStrip.IsMouseCaptured) throw new Exception("Tab drag retained the mouse after release.");
        }
        DetachedTabWindow? Floating(MainWindow.SessionTab tab) => Application.Current.Windows.OfType<DetachedTabWindow>().SingleOrDefault(w => w.Content == tab.View);
        async Task OpenDirectory(string path, int expectedFiles)
        {
            for (int i = 0; i < 180 && !first.FileToolbar.IsEnabled; i++) await Task.Delay(30);
            if (!first.FileToolbar.IsEnabled) throw new Exception("The SFTP channel did not become ready.");
            first.RemoteLocation.Text = path;
            first.RemoteLocation.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(first)!, Environment.TickCount, Key.Enter)
                { RoutedEvent = Keyboard.KeyDownEvent });
            for (int i = 0; i < 180 && (!first.FileToolbar.IsEnabled || first.FileGrid.Items.Count != expectedFiles); i++) await Task.Delay(30);
            if (!first.FileToolbar.IsEnabled || first.FileGrid.Items.Count != expectedFiles || first.RemoteLocation.Text != path)
                throw new Exception($"SFTP expected {path} with {expectedFiles} entries, saw {first.RemoteLocation.Text} with {first.FileGrid.Items.Count}: {first.FileStatus.Text}.");
        }
        var outside = window.TabStrip.TranslatePoint(new Point(100, window.TabStrip.ActualHeight + 70), window);
        var originalOrder = list.Items.Cast<MainWindow.SessionTab>().ToArray();
        try
        {
            if (list.Items.IndexOf(terminal) >= list.Items.IndexOf(other)) throw new Exception("Expected original order of test connections.");
            await Start(terminal);
            await Drop(Header(terminal) + new Vector(1, 0));
            await Start(terminal);
            await MouseMessage(0x200, outside, true);
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            await MouseMessage(0x202, outside);
            if (Floating(terminal) != null || !originalOrder.SequenceEqual(list.Items.Cast<MainWindow.SessionTab>()))
                throw new Exception("Click or cancelled drag changed the tabs.");

            await Start(terminal);
            await Drop(Header(other, .85));
            if (list.Items.IndexOf(terminal) != list.Items.IndexOf(other) + 1 || list.SelectedItem != terminal ||
                terminal.Index != list.Items.IndexOf(terminal) + 1) throw new Exception("Dropping after another tab did not reorder or renumber it.");

            first.QuickCommands.Preview.Text = "draft retained across tab drag";
            Click(first, "FilesMode");
            await OpenDirectory("/documents", 0);
            first.ShowMonitor(true);
            var detail = (MainWindow.SessionTab)list.SelectedItem;
            int slot = list.Items.IndexOf(terminal);
            await Start(terminal);
            await Drop(outside);
            var detached = Floating(terminal) ?? throw new Exception("Dragging out of the tab strip did not open a window.");
            if (detached.Owner != null || list.Items.Contains(terminal) || !list.Items.Contains(detail) ||
                shell != first.ActiveShell || secondShell != second.ActiveShell || browser != first.TerminalWeb.CoreWebView2)
                throw new Exception("Detach lost a session, a details tab or its renderer.");
            var dropPixels = window.PointToScreen(outside);
            var work = System.Windows.Forms.Screen.FromPoint(new((int)dropPixels.X, (int)dropPixels.Y)).WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(detached);
            if (!GetWindowRect(new WindowInteropHelper(detached).Handle, out var rect) ||
                Math.Abs(rect.Left - Math.Clamp(dropPixels.X - 64 * dpi.DpiScaleX, work.Left, Math.Max(work.Left, work.Right - (rect.Right - rect.Left)))) > 8 ||
                Math.Abs(rect.Top - Math.Clamp(dropPixels.Y - 14 * dpi.DpiScaleY, work.Top, Math.Max(work.Top, work.Bottom - (rect.Bottom - rect.Top)))) > 8)
                throw new Exception($"Detached window missed its drop position: {dropPixels}, window ({rect.Left},{rect.Top}) to ({rect.Right},{rect.Bottom}).");
            await first.TerminalWeb.ExecuteScriptAsync("terminal.paste('fixture-drag\\r')");
            for (int i = 0; i < 80 && await TerminalHas(first, "drag-input-received") != "true"; i++) await Task.Delay(25);
            if (await TerminalHas(first, "drag-input-received") != "true" || await TerminalHas(second, "drag-input-received") == "true")
                throw new Exception("The independent window did not deliver input to the original SSH channel.");
            window.WindowState = WindowState.Minimized;
            if (!detached.IsVisible || detached.WindowState == WindowState.Minimized) throw new Exception("Minimizing the main window hid the floating SSH session.");
            detached.Close();
            if (window.WindowState == WindowState.Minimized || list.Items.IndexOf(terminal) != slot || list.SelectedItem != terminal || first.ActiveShell != shell ||
                first.QuickCommands.Preview.Text != "draft retained across tab drag" || first.RemoteLocation.Text != "/documents" || first.FileGrid.Items.Count != 0)
                throw new Exception("Returning the tab lost its position, draft or SFTP listing.");
            if (await TerminalHas(first, "drag-input-received") != "true") throw new Exception("Returning lost terminal output.");
            await OpenDirectory("/", 2);

            await Start(detail);
            await Drop(outside);
            var detailWindow = Floating(detail) ?? throw new Exception("Process details did not detach.");
            first.ShowMonitor(true);
            if (list.Items.Contains(detail) || Floating(detail) != detailWindow) throw new Exception("Showing detached details duplicated the tab.");
            if (!window.RunWindowShortcut("close", sourceWindow: detailWindow) || Floating(detail) != null ||
                list.Items.Contains(detail) || first.ActiveShell != shell) throw new Exception("Closing detached details affected the SSH tab.");
            await Start(terminal);
            await Drop(Header(other, .15));
            if (!originalOrder.SequenceEqual(list.Items.Cast<MainWindow.SessionTab>())) throw new Exception("Leftward tab reordering failed.");
            async Task SwitchWithAlt(SessionPane from, string key, string code, int vk, MainWindow.SessionTab expected)
            {
                await BrowserKey(from, "rawKeyDown", key, code, vk, 1);
                await BrowserKey(from, "keyUp", key, code, vk, 1);
                for (int i = 0; i < 40 && list.SelectedItem != expected; i++) await Task.Delay(25);
                if (list.SelectedItem != expected) throw new Exception($"Alt+{key} did not select the expected tab.");
            }
            await SwitchWithAlt(first, "]", "BracketRight", 221, other);
            await SwitchWithAlt(second, "0", "Digit0", 48, terminal);
            int targetNumber = other.Index;
            if (targetNumber is < 1 or > 9) throw new Exception("Numbered tab outside the fixture range.");
            await SwitchWithAlt(first, targetNumber.ToString(), $"Digit{targetNumber}", 48 + targetNumber, other);
            var windows = new List<DetachedTabWindow>();
            foreach (var item in originalOrder)
            {
                await Start(item);
                await Drop(outside);
                windows.Add(Floating(item) ?? throw new Exception("An SSH tab could not be detached independently."));
            }
            if (list.Items.Count != 0 || !window.WelcomePanel.IsVisible) throw new Exception("Detaching the last tab did not leave the directory available.");
            foreach (var item in windows.AsEnumerable().Reverse()) item.Close();
            if (!originalOrder.SequenceEqual(list.Items.Cast<MainWindow.SessionTab>()) || first.ActiveShell != shell || second.ActiveShell != secondShell)
                throw new Exception("Returning the last detached sessions lost their channels or tab order.");
            Console.WriteLine("PASS tab header mouse press/move/release: click tolerance, Escape, reorder both ways, drop-positioned SSH and details windows, minimize/restore, original shell input, live SFTP subdirectory, editor draft, last tab, return order, detached close and Alt+0 / Alt+] / numbered tab shortcuts.");
        }
        finally
        {
            if (GetCapture() == hwnd) ReleaseCapture();
            foreach (var item in Application.Current.Windows.OfType<DetachedTabWindow>().Where(w => w.WorkspaceWindow == window).ToArray()) item.Close();
            list.SelectedItem = terminal;
            if (wasShowingCommands) first.ShowCommands();
        }
    }
}
