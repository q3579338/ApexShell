using System.Windows;
using System.Windows.Controls;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal partial class PingWindow : Window
{
    private const int RemoteLimit = 4;
    private const int ParallelLimit = 3;
    private readonly MainWindow main;
    private readonly Func<PingSource[]> sources;
    private PingRow[] rows = [];
    private PingTarget? target;
    private CancellationTokenSource? running;
    // One monitor per app. Reopening it must not reset the sample interval.
    private static long nextRound;
    private int revision;
    private bool paused, refreshing, closed;

    internal PingWindow(MainWindow owner, Guid? preferred, Func<PingSource[]>? sourceProvider = null)
    {
        Owner = main = owner;
        ShowActivated = owner.ShowActivated;
        sources = sourceProvider ?? owner.PingSources;
        InitializeComponent();
        RefreshList(preferred);
        Ui.Changed += UpdateControls;
        Closed += (_, _) =>
        {
            closed = true;
            Ui.Changed -= UpdateControls;
            _ = running?.CancelAsync();
        };
    }

    private void RefreshList(Guid? preferred)
    {
        refreshing = true;
        Destination.ItemsSource = main.PingTargets();
        Destination.SelectedValue = preferred;
        refreshing = false;
        var previous = rows;
        rows = sources().Select(source =>
        {
            var row = previous.FirstOrDefault(r => ReferenceEquals(r.Source.Connection, source.Connection))
                ?? new PingRow(source, UpdateControls);
            row.Source = source;
            return row;
        }).ToArray();
        Points.ItemsSource = rows;
        SelectTarget();
    }

    private void RefreshClicked(object sender, RoutedEventArgs e)
    {
        if (running == null) RefreshList(target?.Id);
    }

    private void DestinationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!refreshing && running == null) SelectTarget();
    }

    private void SelectTarget()
    {
        var selected = Destination.SelectedItem as PingTarget;
        if (target?.Id != selected?.Id || target?.Host != selected?.Host)
        {
            paused = false;
            ResetStatistics();
        }
        target = selected;
        UpdateControls();
    }

    private string? TargetError()
    {
        if (target == null) return Destination.Items.Count == 0
            ? Ui.T("请在连接管理器中添加服务器，然后刷新列表。") : Ui.T("请选择一台已保存的服务器。");
        if (!main.HasPingTarget(target)) return Ui.T("目标已变化，请刷新列表并重新选择。");
        return PingProbe.Host(target.Host) == null ? Ui.T("目标地址无效") : null;
    }

    private void UpdateControls()
    {
        bool editable = running == null;
        int count = rows.Count(r => r.Selected && !r.Local);
        foreach (var row in rows) row.Refresh(editable, count >= RemoteLimit);
        Refresh.IsEnabled = Destination.IsEnabled = editable;
        var error = TargetError();
        StartPause.IsEnabled = editable ? error == null : running?.IsCancellationRequested != true;
        StartPause.Content = !editable ? Ui.T("暂停") : paused ? Ui.T("继续监控") : Ui.T("开始监控");
        Summary.Text = error ?? (!editable ? Ui.F($"监控中 · {count + 1} 个测点") :
            paused ? Ui.T("已暂停") : Ui.F($"本机 + {count} / {RemoteLimit} 个 SSH 测点"));
    }

    private async void StartPauseClicked(object sender, RoutedEventArgs e)
    {
        if (running is { } active)
        {
            StartPause.IsEnabled = false;
            await active.CancelAsync();
            return;
        }
        if (closed || TargetError() != null || target == null) { UpdateControls(); return; }
        using var stop = new CancellationTokenSource();
        running = stop;
        var selected = rows.Where(r => r.Selected).ToArray();
        Points.ItemsSource = selected;
        UpdateControls();
        try { await MonitorAsync(target, selected, stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            running = null;
            if (!closed)
            {
                paused = true;
                Points.ItemsSource = rows;
                UpdateControls();
            }
        }
    }

    private async Task MonitorAsync(PingTarget destination, PingRow[] selected, CancellationToken token)
    {
        var unavailable = new HashSet<PingRow>();
        while (!token.IsCancellationRequested)
        {
            // Pausing, resuming or clearing never accelerates the sampling schedule.
            long remaining = nextRound - Environment.TickCount64;
            if (remaining > 0) await Task.Delay(TimeSpan.FromMilliseconds(remaining), token);
            if (!main.HasPingTarget(destination)) return;
            int version = revision;
            foreach (var batch in selected.Chunk(ParallelLimit))
            {
                token.ThrowIfCancellationRequested();
                if (!main.HasPingTarget(destination)) return;
                nextRound = Environment.TickCount64 + 5000;
                await Task.WhenAll(batch.Select(MeasureAsync));
            }

            async Task MeasureAsync(PingRow row)
            {
                if (row.Last == null) unavailable.Remove(row);
                if (unavailable.Contains(row)) return;
                PingSample sample;
                try
                {
                    var source = row.Source;
                    sample = source.Blocked() is { } blocked ? new(blocked) :
                        await Task.Run(() => source.Measure(destination.Host, token), token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception) { sample = new(PingState.Unavailable); }
                if (closed || token.IsCancellationRequested || version != revision) return;
                row.Add(sample);
                // A missing tool or a denied command needs intervention. Retry on resume.
                if (sample.State is PingState.MissingPing or PingState.PermissionDenied or PingState.ExecFailed or
                    PingState.ExecDisabled or PingState.Disconnected) unavailable.Add(row);
            }
        }
    }

    private void ResetStatistics()
    {
        revision++;
        foreach (var row in rows) row.Reset();
    }

    private void ClearClicked(object sender, RoutedEventArgs e) => ResetStatistics();
    private void CloseClicked(object sender, RoutedEventArgs e) => Close();
}
