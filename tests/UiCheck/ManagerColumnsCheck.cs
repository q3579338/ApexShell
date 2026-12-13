using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static void CheckManagerColumns(MainWindow window, Window dialog, WorkspaceStore store,
        string destination, Action verifyHostColumn)
    {
        var placement = Path.Combine(store.DirectoryPath, "window" + WorkspaceFiles.Extension(store.Vault));
        var load = typeof(MainWindow).GetMethod("LoadPlacement", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var menu = window.ColumnHeaderBar.ContextMenu;
        var items = menu.Items.OfType<MenuItem>().ToArray();
        var port = items.Single(item => item.Tag is "2");
        var reset = items.Last();
        var grip = Visuals<Thumb>(window.ManagerColumns).Single(t => t.Tag is "0");
        if (!grip.IsVisible || !grip.IsHitTestVisible || grip.ActualWidth <= 0 || !port.IsCheckable)
            throw new Exception("Connection manager column actions are unavailable.");

        double[] Widths()
        {
            verifyHostColumn();
            var widths = window.ManagerColumns.ColumnDefinitions.Cast<ColumnDefinition>().Select(c => c.ActualWidth).ToArray();
            var host = Visuals<TextBlock>(window.ServerTree).First(t => t.Name == "HostCell" && t.IsVisible && t.Text.Length > 0);
            var row = (Grid)host.Parent;
            if (widths.Length != 5 || row.ColumnDefinitions.Count != widths.Length ||
                Enumerable.Range(0, widths.Length).Any(i => Math.Abs(row.ColumnDefinitions[i].ActualWidth - widths[i]) > 2))
                throw new Exception("Connection row widths disagree with the header.");
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            var portCell = row.Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 2);
            if (port.IsChecked != (widths[2] > 0) || portCell.IsVisible != port.IsChecked)
                throw new Exception("Port menu, column width and cell visibility disagree.");
            return widths;
        }
        void ShowPort(bool visible)
        {
            port.IsChecked = visible;
            port.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, port));
        }
        void Expect(double[] expected, string step)
        {
            var actual = Widths();
            if (actual.Zip(expected).Any(pair => Math.Abs(pair.First - pair.Second) > 2))
                throw new Exception($"Manager columns after {step}: [{string.Join(", ", actual)}], expected [{string.Join(", ", expected)}].");
        }
        void Reload(byte[] snapshot, double[] expected, string step)
        {
            // Replay the encrypted fixture file against a different in-memory layout.
            File.WriteAllBytes(placement, snapshot);
            load.Invoke(window, null);
            Expect(expected, step);
        }

        window.ColumnOptions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, window.ColumnOptions));
        if (!menu.IsOpen || menu.PlacementTarget != window.ColumnOptions)
            throw new Exception("Column chooser did not open at the header button.");
        menu.IsOpen = false;
        var defaults = Widths();
        grip.RaiseEvent(new DragDeltaEventArgs(24, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        grip.RaiseEvent(new DragCompletedEventArgs(24, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        var dragged = Widths();
        if (Math.Abs(dragged[0] - defaults[0] - 24) > 2) throw new Exception("Name column did not follow its divider.");
        var afterDrag = File.ReadAllBytes(placement);
        ShowPort(false);
        var hidden = Widths();
        if (hidden[2] != 0 || hidden[0] <= 0) throw new Exception("Hiding the port column failed.");
        var afterHide = File.ReadAllBytes(placement);
        Capture(dialog, Path.Combine(destination, "manager-columns-125.png"));
        ShowPort(true);
        Expect(dragged, "showing the port again");
        ShowPort(false);
        reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, reset));
        Expect(defaults, "reset");
        var afterReset = File.ReadAllBytes(placement);
        Reload(afterDrag, dragged, "reloading the drag");
        Reload(afterHide, hidden, "reloading the hidden port");
        Reload(afterReset, defaults, "reloading the reset");
        Console.WriteLine("PASS connection manager divider, hide/show port, row alignment, reset and saved layout reload.");
    }
}
