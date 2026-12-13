using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SshWorkbench.Desktop;

// A single layout drives the header and every row, including nested folders.
public sealed class ManagerColumnLayout : INotifyPropertyChanged
{
    private static readonly double[] Minimum = [94, 96, 43, 64, 66];
    private static readonly double[] Defaults = [.39, .16, .025, .18, .245];
    private double available;
    private double minimum;
    private double spare;
    private double visibleShare;
    internal double[] Shares { get; private set; } = [.. Defaults];
    internal int Hidden { get; private set; }
    public GridLength[] Widths { get; } = new GridLength[5];
    public Visibility[] Cells { get; } = new Visibility[5];
    public Visibility[] Dividers { get; } = new Visibility[4];
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Restore(double[]? shares, int hidden)
    {
        Shares = shares is { Length: 5 } && shares.All(v => double.IsFinite(v) && v is >= 0 and <= 1.001)
            && Math.Abs(shares.Sum() - 1) < .001 ? [.. shares] : [.. Defaults];
        Hidden = hidden & 0b11110; // The tree label stays visible.
        Arrange(available);
    }

    internal void Arrange(double width)
    {
        available = width;
        minimum = 0;
        visibleShare = 0;
        int last = 0;
        for (int i = 0; i < Shares.Length; i++)
        {
            Cells[i] = (Hidden & (1 << i)) == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (Cells[i] == Visibility.Collapsed) continue;
            minimum += Minimum[i];
            visibleShare += Shares[i];
            last = i;
        }

        spare = Math.Max(0, width - minimum);
        for (int i = 0; i < Dividers.Length; i++)
            Dividers[i] = i < last ? Cells[i] : Visibility.Collapsed;
        UpdateWidths();
        PropertyChanged?.Invoke(this, new(nameof(Cells)));
        PropertyChanged?.Invoke(this, new(nameof(Dividers)));
    }

    private void UpdateWidths()
    {
        // Star sizing lets WPF shrink the header before SizeChanged recomputes the minimums.
        for (int i = 0; i < Shares.Length; i++)
        {
            double ratio = visibleShare > 0 ? Shares[i] / visibleShare : Minimum[i] / minimum;
            Widths[i] = Cells[i] == Visibility.Collapsed || available <= 0 ? new GridLength(0)
                : new GridLength(Minimum[i] + spare * ratio, GridUnitType.Star);
        }
        PropertyChanged?.Invoke(this, new(nameof(Widths)));
    }

    // Transfer spare space across the divider, skipping hidden and minimum-width columns.
    internal void Drag(int divider, double delta)
    {
        if (spare <= 0 || delta == 0 || Dividers[divider] != Visibility.Visible) return;
        if (visibleShare < 1e-8)
        {
            // All spare space belonged to columns that have since been hidden.
            for (int i = 0; i < Shares.Length; i++)
                Shares[i] = Cells[i] == Visibility.Visible ? .5 * Minimum[i] / minimum : .5 * Shares[i] / (1 - visibleShare);
            visibleShare = .5;
        }
        int next = divider + 1;
        while (Cells[next] == Visibility.Collapsed) next++;
        int target = delta > 0 ? divider : next;
        int step = delta > 0 ? 1 : -1;
        double remaining = Math.Abs(delta) * visibleShare / spare;
        for (int i = target + step; i >= 0 && i < Shares.Length && remaining > 0; i += step)
        {
            if (Cells[i] == Visibility.Collapsed) continue;
            double amount = Math.Min(remaining, Shares[i]);
            Shares[i] -= amount;
            Shares[target] += amount;
            remaining -= amount;
        }
        UpdateWidths();
    }
}

public partial class MainWindow
{
    private ManagerColumnLayout ConnectionColumns => (ManagerColumnLayout)ConnectionTreePanel.Resources["ManagerLayout"];

    private void ColumnsSizeChanged(object sender, SizeChangedEventArgs e)
        => ConnectionColumns.Arrange(e.NewSize.Width);

    private void ColumnDragged(object sender, DragDeltaEventArgs e)
        => ConnectionColumns.Drag(Grid.GetColumn((Thumb)sender), e.HorizontalChange);

    private void ColumnDragFinished(object sender, DragCompletedEventArgs e) => SavePlacement();

    private void ColumnOptionsClicked(object sender, RoutedEventArgs e)
    {
        var menu = ColumnHeaderBar.ContextMenu;
        menu.PlacementTarget = (Button)sender;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ColumnMenuOpened(object sender, RoutedEventArgs e)
    {
        foreach (var item in ((ContextMenu)sender).Items.OfType<MenuItem>())
            if (item.Tag is string id)
                item.IsChecked = ConnectionColumns.Cells[int.Parse(id)] == Visibility.Visible;
    }

    private void ColumnMenuClosed(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        menu.ClearValue(ContextMenu.PlacementTargetProperty);
        menu.ClearValue(ContextMenu.PlacementProperty);
    }

    private void ColumnVisibilityClicked(object sender, RoutedEventArgs e)
    {
        var item = (MenuItem)sender;
        int bit = 1 << int.Parse((string)item.Tag);
        var layout = ConnectionColumns;
        layout.Restore(layout.Shares, item.IsChecked ? layout.Hidden & ~bit : layout.Hidden | bit);
        SavePlacement();
    }

    private void ResetColumnsClicked(object sender, RoutedEventArgs e)
    {
        ConnectionColumns.Restore(null, 0);
        SavePlacement();
    }
}
