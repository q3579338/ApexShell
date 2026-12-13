using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class MonitorPanel : UserControl, IDisposable
{
    private readonly Func<CancellationToken, Task<SystemSnapshot>> readSystem;
    private readonly Func<ProcessInfo, CancellationToken, Task> terminate;
    private readonly string host;
    private readonly CancellationTokenSource stop;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private SystemSnapshot? last;
    private ProcessInfo? pendingFocus;
    private bool busy;
    private bool hasCpuSample;
    private Func<string>? statusText;

    public MonitorPanel(string name, TerminalSession session, CancellationToken token)
        : this(name, session.ReadSystemAsync, session.TerminateAsync, token, () => session.LastSystemSample) { }

    internal MonitorPanel(string name, Func<CancellationToken, Task<SystemSnapshot>> readSystem,
        Func<ProcessInfo, CancellationToken, Task> terminate, CancellationToken token, Func<SystemSnapshot?>? cached = null)
    {
        this.readSystem = readSystem;
        this.terminate = terminate;
        host = name;
        stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        InitializeComponent();
        Ui.Changed += RefreshLanguage;
        timer.Tick += async (_, _) => { if (AutoRefresh.IsChecked == true) await RefreshAsync(); };
        IsVisibleChanged += async (_, _) =>
        {
            if (!IsVisible || stop.IsCancellationRequested) { timer.Stop(); return; }
            timer.Start();
            if (cached?.Invoke() is { } available)
            {
                ApplySnapshot(available);
                if (DateTime.UtcNow - available.Sampled < timer.Interval) return;
            }
            await RefreshAsync();
        };
    }

    private void RefreshLanguage()
    {
        if (hasCpuSample) CpuHint.Text = Ui.T("全部逻辑核心");
        if (statusText != null) Status.Text = statusText();
    }

    private void SetStatus(Func<string> text)
    {
        statusText = text;
        Status.Text = text();
    }

    public bool ProcessesOnly
    {
        get => Summary.Visibility == Visibility.Collapsed;
        set => Summary.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
    }

    public void Dispose()
    {
        Ui.Changed -= RefreshLanguage;
        timer.Stop();
        stop.Cancel();
        stop.Dispose();
    }

    private static string Bytes(double n) => n switch
    {
        >= 1073741824 => $"{n / 1073741824:0.#} GiB",
        >= 1048576 => $"{n / 1048576:0.#} MiB",
        >= 1024 => $"{n / 1024:0.#} KiB",
        _ => $"{Math.Max(0, n):0} B"
    };
    private static string Percent(long used, long total) => total > 0 ? $"{Math.Clamp(100.0 * used / total, 0, 100):0.#}%" : "—";

    private async Task RefreshAsync()
    {
        if (busy || stop.IsCancellationRequested) return;
        busy = true;
        try
        {
            var next = await readSystem(stop.Token);
            if (!stop.IsCancellationRequested) ApplySnapshot(next);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            string message = ex.Message;
            SetStatus(() => Ui.F($"读取失败，请检查 Linux 的 /proc、ps、df 和执行权限。{message}"));
        }
        finally { busy = false; }
    }

    private void ApplySnapshot(SystemSnapshot next)
    {
        if (last != null && next.Sampled <= last.Sampled) return;
        if (last is { } previous && next.Total > previous.Total)
        {
            long total = next.Total - previous.Total;
            Cpu.Text = Percent(total - (next.Idle - previous.Idle), total);
            hasCpuSample = true;
            CpuHint.Text = Ui.T("全部逻辑核心");
            double seconds = Math.Max(.001, (next.Sampled - previous.Sampled).TotalSeconds);
            Network.Text = "↓ " + Bytes((next.Received - previous.Received) / seconds) + "/s";
            NetworkHint.Text = "↑ " + Bytes((next.Sent - previous.Sent) / seconds) + "/s";
        }
        Memory.Text = Percent(next.MemoryBytes - next.AvailableBytes, next.MemoryBytes);
        MemoryHint.Text = $"{Bytes(next.MemoryBytes - next.AvailableBytes)} / {Bytes(next.MemoryBytes)}";
        Disk.Text = Percent(next.DiskUsed, next.DiskBytes);
        DiskHint.Text = $"{Bytes(next.DiskUsed)} / {Bytes(next.DiskBytes)}";
        last = next;
        FilterProcesses();
        SetStatus(() => Ui.F($"更新于 {next.Sampled.ToLocalTime():HH:mm:ss}    ·    {next.Processes.Count} 个进程（按 CPU 取前 1000 项）    ·    按名称或 PID 筛选"));
        if (pendingFocus is { } focus) FocusProcess(focus);
    }

    internal void FocusProcess(ProcessInfo focus)
    {
        pendingFocus = last == null ? focus : null;
        if (last == null) return;
        if (Filter.Text.Length > 0) Filter.Clear();
        if (last.Processes.FirstOrDefault(row => row.Id == focus.Id && row.StartTime == focus.StartTime) is not { } match) return;
        Processes.SelectedItem = match;
        Processes.ScrollIntoView(match);
    }

    private void FilterProcesses()
    {
        if (last is null) return;
        var selected = Processes.SelectedItem as ProcessInfo;
        string filter = Filter.Text.Trim();
        var rows = last.Processes.Where(x => x.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            x.Id.ToString().Contains(filter, StringComparison.Ordinal)).ToArray();
        var sort = Processes.Items.SortDescriptions.ToArray();
        Processes.ItemsSource = rows;
        Processes.Items.SortDescriptions.Clear();
        foreach (var order in sort) Processes.Items.SortDescriptions.Add(order);
        if (selected is not null) Processes.SelectedItem = rows.FirstOrDefault(x => x.Id == selected.Id && x.StartTime == selected.StartTime);
    }

    private void FilterChanged(object sender, TextChangedEventArgs e) => FilterProcesses();
    private void ProcessSelected(object sender, SelectionChangedEventArgs e) => Terminate.IsEnabled = Processes.SelectedItem is ProcessInfo { Id: > 1 };
    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void TerminateClicked(object sender, RoutedEventArgs e)
    {
        if (Processes.SelectedItem is not ProcessInfo { Id: > 1 } row || stop.IsCancellationRequested) return;
        if (Dialogs.ConfirmChoice(Window.GetWindow(this), Ui.F($"向 {host} 上的 {row.Name}（PID {row.Id}）发送终止信号？\n这可能会中断正在运行的服务。"),
            Ui.T("确认结束进程"), MessageBoxImage.Warning) != MessageBoxResult.Yes || stop.IsCancellationRequested) return;
        Terminate.IsEnabled = false;
        try
        {
            await terminate(row, stop.Token);
            await RefreshAsync();
            SetStatus(() => Ui.F($"已向 {row.Name}（PID {row.Id}）发出 SIGTERM，请稍后确认退出状态。"));
        }
        catch (Exception ex)
        {
            string message = ex.Message;
            SetStatus(() => Ui.F($"无法结束进程。{message}"));
        }
        finally { Terminate.IsEnabled = Processes.SelectedItem is ProcessInfo { Id: > 1 }; }
    }
}
