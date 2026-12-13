using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal partial class FileSyncWindow : Window
{
    internal const int ParallelLimit = 4;
    internal enum Outcome { Ready, Waiting, Running, Completed, Skipped, Failed, Cancelled }
    internal sealed class Row(SessionPane.SyncTarget target) : INotifyPropertyChanged
    {
        internal SessionPane.SyncTarget Target => target;
        public string Name => target.Position + target.Profile.Name;
        public string Address => $"{target.Profile.Username}@{target.Profile.Endpoint}";
        public bool Selected
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                PropertyChanged?.Invoke(this, new(nameof(Selected)));
            }
        }
        internal Outcome State { get; private set; }
        public string Status { get; private set; } = Ui.T("已连接");
        internal void Update(Outcome state, string status)
        {
            State = state;
            Status = status;
            PropertyChanged?.Invoke(this, new(nameof(Status)));
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed record Batch(FileInfo Source, string Destination, Row[] Rows, bool Replace);
    private readonly MainWindow main;
    private Row[] rows = [];
    private Batch? reviewed;
    private CancellationTokenSource? running;

    internal FileSyncWindow(MainWindow owner)
    {
        main = owner;
        Owner = owner;
        InitializeComponent();
        RefreshTargets();
        RemoteFolder.Text = rows.Select(r => r.Target.Remote.Home).Distinct().Take(2).ToArray()
            is [var home] ? home : "";
    }

    private void RefreshTargets()
    {
        rows = main.FileSyncTargets().Select(t => new Row(t)).ToArray();
        Targets.ItemsSource = rows;
        foreach (var row in rows)
            row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Row.Selected)) ShowSelection(); };
        ShowSelection();
    }

    private void ShowSelection()
    {
        int count = rows.Count(r => r.Selected);
        Review.IsEnabled = count > 0;
        Summary.Text = rows.Length == 0 ? Ui.T("请先连接 SSH，等 SFTP 就绪后刷新。") :
            Ui.F($"已选择 {count} / {rows.Length} 个目标");
    }

    private void BrowseClicked(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = Ui.T("选择文件…"), CheckFileExists = true, Multiselect = false };
        if (picker.ShowDialog(this) == true) SourcePath.Text = picker.FileName;
    }

    private void RefreshClicked(object sender, RoutedEventArgs e) => RefreshTargets();
    private void SelectAllClicked(object sender, RoutedEventArgs e) { foreach (var row in rows) row.Selected = true; }
    private void SelectNoneClicked(object sender, RoutedEventArgs e) { foreach (var row in rows) row.Selected = false; }

    private void ReviewClicked(object sender, RoutedEventArgs e)
    {
        if (reviewed != null || running != null) return;
        var chosen = rows.Where(r => r.Selected).ToArray();
        if (chosen.Length == 0) { ShowSelection(); return; }
        if (!File.Exists(SourcePath.Text)) { Summary.Text = Ui.T("请先选择一个可读的本地文件。"); return; }
        string folder = RemoteFolder.Text;
        if (!folder.StartsWith('/') || folder.Contains('\\') || folder.Any(char.IsControl) ||
            folder.Split('/').Any(p => p is "." or "..") || folder.Contains("//", StringComparison.Ordinal))
        {
            Summary.Text = Ui.T("请填写绝对路径，例如 /srv/data，不含 . 或 .. 路径段。");
            return;
        }
        if (chosen.Any(r => !r.Target.IsCurrent)) { Summary.Text = Ui.T("连接已变化，请刷新后重新选择。"); return; }
        try
        {
            var source = new FileInfo(SourcePath.Text);
            string destination = RemoteFiles.Combine(folder, source.Name);
            ReviewPaths.Text = $"{source.FullName}  ({source.Length:N0} B)\n→  {destination}";
            reviewed = new(source, destination, chosen, Overwrite.IsChecked == true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Summary.Text = error.Message;
            return;
        }
        ReviewHeading.Text = Ui.F($"请核对文件、远端路径和下方 {chosen.Length} 个目标。");
        Policy.Text = reviewed.Replace ? Ui.T("确认后将覆盖同名文件。") : Ui.T("同名文件将跳过，保留原文件。");
        Policy.Foreground = (System.Windows.Media.Brush)FindResource(reviewed.Replace ? "DangerBrush" : "SecondaryBrush");
        foreach (var row in chosen) row.Update(Outcome.Ready, Ui.T("待确认"));
        Targets.ItemsSource = chosen;
        Summary.Text = "";
        Setup.Visibility = SelectionBar.Visibility = CheckColumn.Visibility = Review.Visibility =
            CloseButton.Visibility = Overwrite.Visibility = Visibility.Collapsed;
        ReviewPanel.Visibility = Confirm.Visibility = Back.Visibility = Visibility.Visible;
        Back.Focus();
    }

    private void ShowSetup()
    {
        reviewed = null;
        Targets.ItemsSource = rows;
        ReviewPanel.Visibility = Confirm.Visibility = Back.Visibility = Stop.Visibility = Visibility.Collapsed;
        Setup.Visibility = SelectionBar.Visibility = CheckColumn.Visibility = Review.Visibility =
            CloseButton.Visibility = Overwrite.Visibility = Visibility.Visible;
        Overwrite.IsChecked = false;
        ShowSelection();
    }

    private void BackClicked(object sender, RoutedEventArgs e)
    {
        if (running != null) return;
        foreach (var row in rows.Where(r => r.State == Outcome.Ready))
            row.Update(Outcome.Ready, Ui.T(row.Target.IsCurrent ? "已连接" : "未连接"));
        ShowSetup();
    }

    private void PreventDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount > 1) e.Handled = true;
    }

    private async void ConfirmClicked(object sender, RoutedEventArgs e)
    {
        if (running != null || reviewed is not { } batch) return;
        using var work = new CancellationTokenSource();
        running = work;
        Confirm.Visibility = Back.Visibility = Visibility.Collapsed;
        Stop.Visibility = Visibility.Visible;
        Stop.IsEnabled = true;
        ReviewHeading.Text = Ui.F($"正在同步到 {batch.Rows.Length} 个目标");
        Summary.Text = Ui.T("取消只会停止未完成的任务。");
        var pending = new Queue<Row>(batch.Rows);
        foreach (var row in batch.Rows) row.Update(Outcome.Waiting, Ui.T("排队中"));
        async Task Worker()
        {
            // All queue and row mutations are on the dispatcher. Each worker awaits
            // its SFTP operation before claiming another row.
            while (pending.TryDequeue(out var row))
            {
                try
                {
                    work.Token.ThrowIfCancellationRequested();
                    row.Update(Outcome.Running, Ui.T("传输中"));
                    var progress = new Progress<long>(bytes =>
                    {
                        if (running == work && row.State == Outcome.Running && batch.Source.Length > 0)
                            row.Update(Outcome.Running, $"{Ui.T("传输中")}  {bytes * 100d / batch.Source.Length:0}%");
                    });
                    bool sent = await row.Target.UploadAsync(batch.Source, batch.Destination, batch.Replace, progress, work.Token);
                    if (sent) row.Update(Outcome.Completed, Ui.T("已完成"));
                    else row.Update(Outcome.Skipped, Ui.T("已跳过同名文件"));
                }
                catch (OperationCanceledException) when (work.IsCancellationRequested)
                { row.Update(Outcome.Cancelled, Ui.T("已取消")); }
                catch (Exception error)
                {
                    string message = error is OperationCanceledException ? Ui.T("连接已断开") : error.Message;
                    row.Update(Outcome.Failed, $"{Ui.T("失败")}  {message}");
                }
            }
        }
        string result;
        try
        {
            // Keep all transfers on the same local version, including later worker batches.
            using var hold = File.OpenRead(batch.Source.FullName);
            var now = new FileInfo(batch.Source.FullName);
            if (hold.Length != batch.Source.Length || now.LastWriteTimeUtc != batch.Source.LastWriteTimeUtc)
                throw new IOException(Ui.T("本地文件已变化，请重新确认。"));
            await Task.WhenAll(Enumerable.Range(0, Math.Min(ParallelLimit, pending.Count)).Select(_ => Worker()));
            int Count(Outcome state) => batch.Rows.Count(r => r.State == state);
            result = Ui.F($"完成 {Count(Outcome.Completed)}  ·  跳过 {Count(Outcome.Skipped)}  ·  失败 {Count(Outcome.Failed)}  ·  取消 {Count(Outcome.Cancelled)}");
        }
        catch (Exception error)
        {
            result = error.Message;
            foreach (var row in pending) row.Update(Outcome.Failed, result);
        }
        finally { running = null; ShowSetup(); }
        Summary.Text = result;
        Targets.SelectedItem = batch.Rows.FirstOrDefault(row => row.State == Outcome.Failed);
    }

    private void StopClicked(object sender, RoutedEventArgs e)
    {
        Stop.IsEnabled = false;
        Summary.Text = Ui.T("取消中");
        running?.Cancel();
    }

    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || running != null) return;
        e.Handled = true;
        if (reviewed != null) BackClicked(sender, e);
        else Close();
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (running == null) return;
        e.Cancel = true;
        StopClicked(this, new RoutedEventArgs());
    }

    private void CloseClicked(object sender, RoutedEventArgs e) => Close();
}
