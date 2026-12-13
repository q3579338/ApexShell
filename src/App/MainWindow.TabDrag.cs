using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private SessionTab? pressedTab;
    private Point tabPressPoint;
    private bool draggingTab;

    private void TabPressed(object sender, MouseButtonEventArgs e)
    {
        if (OnRowButton(e.OriginalSource) || e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(SessionTabs, source) is not ListBoxItem { DataContext: SessionTab tab } row) return;
        row.Focus();
        SessionTabs.SelectedItem = tab;
        if (!TabStrip.CaptureMouse()) return;
        pressedTab = tab;
        tabPressPoint = e.GetPosition(TabStrip);
        e.Handled = true;
    }

    private bool IsTabDrag(Point point) =>
        Math.Abs(point.X - tabPressPoint.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(point.Y - tabPressPoint.Y) >= SystemParameters.MinimumVerticalDragDistance;

    private bool OverTabStrip(Point point)
    {
        var bounds = new Rect(TabStrip.RenderSize);
        bounds.Inflate(SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance);
        return bounds.Contains(point);
    }

    private int InsertionSlot(Point point, out double edge)
    {
        double x = TabStrip.TranslatePoint(point, SessionTabs).X;
        edge = 0;
        for (int i = 0; i < sessions.Count; i++)
        {
            if (SessionTabs.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem row) continue;
            double left = row.TranslatePoint(new Point(), SessionTabs).X;
            if (x < left + row.ActualWidth / 2) { edge = left; return i; }
            edge = left + row.ActualWidth;
        }
        return sessions.Count;
    }

    private void TabPointerMoved(object sender, MouseEventArgs e)
    {
        if (pressedTab is null) return;
        var point = e.GetPosition(TabStrip);
        if (!draggingTab && !IsTabDrag(point)) return;
        draggingTab = true;
        bool overStrip = OverTabStrip(point);
        TabStrip.Cursor = overStrip ? Cursors.ScrollWE : Cursors.SizeAll;
        TabInsertionMark.Visibility = overStrip ? Visibility.Visible : Visibility.Collapsed;
        if (overStrip)
        {
            InsertionSlot(point, out double edge);
            TabInsertionOffset.X = Math.Clamp(edge, 0, Math.Max(0, SessionTabs.ActualWidth - TabInsertionMark.Width));
        }
        e.Handled = true;
    }

    private void TabReleased(object sender, MouseButtonEventArgs e)
    {
        if (pressedTab is not { } tab) return;
        var point = e.GetPosition(TabStrip);
        bool dragged = draggingTab || IsTabDrag(point);
        CancelTabDrag();
        e.Handled = true;
        if (!sessions.Contains(tab)) return;
        if (dragged && !OverTabStrip(point))
        {
            Detach(tab, TabStrip.PointToScreen(point));
            return;
        }
        if (dragged)
        {
            int from = sessions.IndexOf(tab);
            int slot = InsertionSlot(point, out _);
            int to = slot > from ? slot - 1 : slot;
            if (to != from) sessions.Move(from, to);
            SessionTabs.SelectedItem = tab;
            SessionTabs.ScrollIntoView(tab);
        }
        if (tab.Detail is null) tab.Pane.FocusTerminal();
    }

    private void TabCaptureLost(object sender, MouseEventArgs e)
    {
        if (pressedTab is not null && !TabStrip.IsMouseCaptured) CancelTabDrag();
    }

    private void CancelTabDrag()
    {
        pressedTab = null;
        draggingTab = false;
        TabInsertionMark.Visibility = Visibility.Collapsed;
        TabStrip.ClearValue(CursorProperty);
        if (TabStrip.IsMouseCaptured) TabStrip.ReleaseMouseCapture();
    }
}
