using System.Windows;

namespace SshWorkbench.Desktop;

public partial class TransferQueueWindow : Window
{
    private readonly TransferQueue queue;
    internal TransferQueueWindow(string name, TransferQueue queue)
    {
        this.queue = queue;
        InitializeComponent();
        void RefreshTitle() => Title = Ui.F($"传输队列  ·  {name}");
        RefreshTitle();
        Ui.Changed += RefreshTitle;
        Closed += (_, _) => Ui.Changed -= RefreshTitle;
        Rows.ItemsSource = queue.Rows;
        if (Rows.Items.Count > 0) Rows.SelectedIndex = 0;
    }

    private TransferItem[] Selected => Rows.SelectedItems.Cast<TransferItem>().ToArray();
    private void PauseClicked(object sender, RoutedEventArgs e) => Array.ForEach(Selected, queue.Pause);
    private void ResumeClicked(object sender, RoutedEventArgs e) => Array.ForEach(Selected.OrderBy(x => x.Order).ToArray(), queue.Resume);
    private void PauseAllClicked(object sender, RoutedEventArgs e) => Array.ForEach(queue.Rows.ToArray(), queue.Pause);
    private void ResumeAllClicked(object sender, RoutedEventArgs e) => Array.ForEach(queue.Rows.ToArray(), queue.Resume);
    private void ClearClicked(object sender, RoutedEventArgs e) => queue.Clear();

    private void CancelClicked(object sender, RoutedEventArgs e)
    {
        var rows = Selected;
        if (rows.Length == 0 || Dialogs.ConfirmChoice(this, Ui.F($"取消选中的 {rows.Length} 项并删除对应的续传临时文件？已完成的文件会保留。"),
            Ui.T("取消任务"), MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        Array.ForEach(rows, queue.Cancel);
    }
}
