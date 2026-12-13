using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class ResourceSidebar : UserControl
{
    private SessionPane? pane;
    private SystemSnapshot? previous;
    private string? nic;
    private bool byMemory;
    private Func<string>? hintText;
    private Func<string>? cpuText;
    private bool clipboardBusy;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private CancellationTokenSource? polling;
    private TerminalSession? boundShell;
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(3);

    public ResourceSidebar()
    {
        InitializeComponent();
        timer.Tick += async (_, _) => await PollAsync();
        IsVisibleChanged += (_, _) => Restart();
        Loaded += (_, _) => { Ui.Changed += RefreshLanguage; RefreshLanguage(); };
        Unloaded += (_, _) => { Ui.Changed -= RefreshLanguage; Stop(); };
    }

    private void RefreshLanguage()
    {
        if (hintText != null) Hint.Text = hintText();
        if (pane?.Profile.EnableExecChannel == false) Hint.ToolTip = SessionPane.ExecChannelDisabledMessage;
        if (cpuText != null) Cpu.Text = cpuText();
        if (previous != null) UpdateUptime(previous);
        if (string.IsNullOrEmpty(nic)) Nic.Content = Ui.T("总计") + "  ▾";
        if (clipboardBusy) CopyAddress.ToolTip = Ui.T("剪贴板正忙，请重试");
    }

    private void SetHint(Func<string> text)
    {
        hintText = text;
        Hint.Text = text();
    }

    internal void Bind(SessionPane? selected)
    {
        var shell = selected?.ActiveShell;
        if (pane == selected && boundShell == shell) return;
        pane = selected;
        boundShell = shell;
        bool active = shell != null;
        bool monitoringEnabled = selected?.Profile.EnableExecChannel != false;
        Lamp.Fill = (Brush)FindResource(active ? "SuccessBrush" : "InactiveLamp");
        Address.Text = selected?.Profile.Host ?? "—";
        CopyAddress.IsEnabled = selected is not null;
        More.IsEnabled = ProcessButton.IsEnabled = active && monitoringEnabled;
        ClearSamples();
        SetHint(() => !monitoringEnabled ? Ui.T("Exec Channel 已关闭") : active ? Ui.T("正在采样…") : Ui.T("等待连接"));
        Hint.Visibility = Visibility.Visible;
        Hint.ToolTip = monitoringEnabled ? null : SessionPane.ExecChannelDisabledMessage;
        if (monitoringEnabled && shell?.LastSystemSample is { } sample) RenderSnapshot(sample);
        Restart();
    }

    private void ClearSamples()
    {
        previous = null;
        nic = null;
        Nic.Content = Ui.T("总计") + "  ▾";
        Traffic.Clear();
        Latency.Clear();
        Up.Text = "↑ —";
        Down.Text = "↓ —";
        Delay.Text = "— ms";
        cpuText = null;
        Uptime.Text = Load.Text = Cpu.Text = Ram.Text = Swap.Text = "—";
        RamSize.Text = SwapSize.Text = "";
        CpuBar.Value = RamBar.Value = SwapBar.Value = 0;
        TaskList.ItemsSource = Mounts.ItemsSource = null;
    }

    private void Stop()
    {
        timer.Stop();
        polling?.Cancel();
        polling?.Dispose();
        polling = null;
    }

    private void Restart()
    {
        Stop();
        if (!IsVisible || pane is not { Profile.EnableExecChannel: true, ActiveShell: not null }) return;
        polling = new();
        var age = previous == null ? SampleInterval : DateTime.UtcNow - previous.Sampled;
        bool due = age >= SampleInterval;
        timer.Interval = !due && age > TimeSpan.Zero ? SampleInterval - age : SampleInterval;
        timer.Start();
        if (due) _ = PollAsync();
    }

    private CancellationTokenSource? inFlight;
    private async Task PollAsync()
    {
        if (pane is not { Profile.EnableExecChannel: true, ActiveShell: { } shell } ||
            polling is not { } source || source == inFlight) return;
        inFlight = source;
        try
        {
            var watch = Stopwatch.StartNew();
            var sample = await shell.ReadSystemAsync(source.Token);
            if (source != polling) return;
            RenderSnapshot(sample, watch.Elapsed.TotalMilliseconds);
            timer.Interval = SampleInterval;
        }
        catch (Exception ex)
        {
            if (source != polling) return;
            ClearSamples();
            SetHint(() => Ui.T("监控暂不可用"));
            Hint.ToolTip = ex.Message;
            Hint.Visibility = Visibility.Visible;
            TaskList.ItemsSource = null;
            timer.Interval = TimeSpan.FromSeconds(20);
        }
        finally { if (inFlight == source) inFlight = null; }
    }
    private static string Size(double bytes) => bytes switch
    {
        >= 1099511627776 => $"{bytes / 1099511627776:0.#}T",
        >= 1073741824 => $"{bytes / 1073741824:0.#}G",
        >= 1048576 => $"{bytes / 1048576:0.#}M",
        >= 1024 => $"{bytes / 1024:0.#}K",
        _ => $"{Math.Max(0, bytes):0}"
    };

    internal void RenderSnapshot(SystemSnapshot sample, double? elapsedMs = null)
    {
        void Gauge(ProgressBar bar, TextBlock label, long used, long total)
        {
            bar.Value = total <= 0 ? 0 : Math.Clamp(100.0 * used / total, 0, 100);
            label.Text = total < 0 ? "—" : $"{bar.Value:0}%";
        }
        UpdateUptime(sample);
        Load.Text = string.Join(", ", sample.Load.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Gauge(RamBar, Ram, sample.MemoryBytes - sample.AvailableBytes, sample.MemoryBytes);
        Gauge(SwapBar, Swap, sample.SwapTotal - sample.SwapFree, sample.SwapTotal);
        RamSize.Text = $"{Size(sample.MemoryBytes - sample.AvailableBytes)}/{Size(sample.MemoryBytes)}";
        SwapSize.Text = sample.SwapTotal < 0 ? "" : $"{Size(sample.SwapTotal - sample.SwapFree)}/{Size(sample.SwapTotal)}";
        if (nic is null || (nic.Length > 0 && sample.Interfaces?.Any(x => x.Name == nic) != true))
            SelectNic(sample.Interfaces?.OrderByDescending(x => x.Received + x.Sent).FirstOrDefault()?.Name ?? "");
        if (elapsedMs is { } ms)
        {
            Delay.Text = $"{ms:0}ms";
            Latency.Push(ms);
        }
        cpuText = previous == null ? () => Ui.T("采样中…") : sample.Total <= previous.Total ? () => Ui.T("等待新数据") : null;
        if (cpuText != null) { Cpu.Text = cpuText(); CpuBar.Value = 0; }
        if (previous is { } last && sample.Total > last.Total)
        {
            var total = sample.Total - last.Total;
            Gauge(CpuBar, Cpu, total - sample.Idle + last.Idle, total);
            var seconds = Math.Max(0.01, (sample.Sampled - last.Sampled).TotalSeconds);
            var now = Counters(sample);
            var old = Counters(last);
            if (now is not null && old is not null)
            {
                double rx = Math.Max(0, (now.Received - old.Received) / seconds);
                double tx = Math.Max(0, (now.Sent - old.Sent) / seconds);
                Down.Text = "↓" + Size(rx);
                Up.Text = "↑" + Size(tx);
                Traffic.Push(rx, tx);
            }
        }
        previous = sample;
        Hint.Visibility = sample.Processes.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        SetHint(() => Ui.T("无进程数据"));
        ShowProcesses();
        var disks = sample.Mounts is { Count: > 0 } mounts ? mounts : new[] { new MountInfo("/", sample.DiskBytes, sample.DiskBytes - sample.DiskUsed) };
        Mounts.ItemsSource = disks.Select((d, i) => new { Alternate = i % 2 == 1, d.Name, Space = $"{Size(d.Free)}/{Size(d.Capacity)}",
            Used = d.Capacity == 0 ? 0 : 93 * Math.Clamp(1d - (double)d.Free / d.Capacity, 0, 1) }).ToArray();
    }

    private void UpdateUptime(SystemSnapshot sample)
    {
        if (sample.Uptime < 0) return;
        long hours = sample.Uptime / 3600;
        Uptime.Text = (hours >= 24 ? Ui.F($"{hours/24}天 ") : "") + $"{hours%24}:{sample.Uptime/60%60:00}";
    }

    private NetworkCounters? Counters(SystemSnapshot sample) => string.IsNullOrEmpty(nic)
        ? new("", sample.Received, sample.Sent) : sample.Interfaces?.FirstOrDefault(x => x.Name == nic);

    private void SelectNic(string name)
    {
        nic = name;
        Nic.Content = (name.Length == 0 ? Ui.T("总计") : name) + "  ▾";
        Traffic.Clear();
        Up.Text = "↑ —";
        Down.Text = "↓ —";
    }

    private void ChooseNic(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = Nic, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var name in new[] { "" }.Concat(previous?.Interfaces?.Select(i => i.Name) ?? []))
        {
            var item = new MenuItem { Header = name.Length == 0 ? Ui.T("总计") : name, IsChecked = name == nic };
            item.Click += (_, _) => SelectNic(name);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ShowProcesses()
    {
        if (previous is not { } sample) return;
        double Memory(ProcessInfo p) => p.ResidentBytes >= 0 ? p.ResidentBytes : p.Memory / 100 * sample.MemoryBytes;
        TaskList.ItemsSource = sample.Processes.OrderByDescending(p => byMemory ? Memory(p) : p.Cpu).Take(4).Select((p, i) => new
        {
            Alternate = i % 2 == 1, Process = p, p.Name, Memory = Size(Memory(p)), Cpu = $"{p.Cpu:0.#}",
            MemoryWidth = 55 * Math.Clamp(Memory(p) / Math.Max(1, sample.MemoryBytes), 0, 1),
            CpuWidth = 43 * Math.Clamp(p.Cpu / 100, 0, 1)
        }).ToArray();
    }

    internal bool SortByMemory
    {
        get => byMemory;
        set
        {
            if (byMemory == value) return;
            byMemory = value;
            CpuSort.Style = (Style)FindResource(byMemory ? "Column" : "SortedColumn");
            MemorySort.Style = (Style)FindResource(byMemory ? "SortedColumn" : "Column");
            ShowProcesses();
        }
    }

    private void SortClicked(object sender, RoutedEventArgs e) => SortByMemory = sender == MemorySort;

    private void CopyClicked(object sender, RoutedEventArgs e)
    {
        try { if (pane is not null) Clipboard.SetText(pane.Profile.Host); }
        catch (System.Runtime.InteropServices.COMException) { clipboardBusy = true; CopyAddress.ToolTip = Ui.T("剪贴板正忙，请重试"); }
    }
    private void TaskListClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProcessInfo process }) { e.Handled = true; pane?.ShowMonitor(true, process); }
    }
    private void ProcessesClicked(object sender, RoutedEventArgs e) => pane?.ShowMonitor(true);
    private void DetailsClicked(object sender, RoutedEventArgs e) => pane?.ShowMonitor();
}

public sealed class SampleChart : FrameworkElement
{
    private readonly Queue<(double Value, double? Sent)> samples = new();
    private static readonly Pen GridLine = new(new SolidColorBrush(Color.FromRgb(193, 193, 193)), .8)
        { DashStyle = new DashStyle(new double[] { 1, 4 }, 0) };
    private static readonly Pen Baseline = new(new SolidColorBrush(Color.FromRgb(182, 206, 214)), .8);
    private static readonly Brush AxisText = new SolidColorBrush(Color.FromRgb(25, 25, 25));
    // Over white: #FDCEB6 sent, #BED4BE received, #BDB089 overlapping, #C2D8F1 latency.
    private static readonly Brush Upload = new SolidColorBrush(Color.FromArgb(100, 250, 130, 70));
    private static readonly Brush Download = new SolidColorBrush(Color.FromArgb(70, 20, 100, 20));
    private static readonly Brush Latency = new SolidColorBrush(Color.FromArgb(80, 60, 130, 210));

    public SampleChart() => RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);

    internal (double, double?)[] Export() => samples.ToArray();
    internal void Restore((double, double?)[] values)
    {
        samples.Clear();
        foreach (var value in values) samples.Enqueue(value);
        InvalidateVisual();
    }
    internal void Clear() { samples.Clear(); InvalidateVisual(); }
    internal void Push(double value, double? sent = null)
    {
        samples.Enqueue((value, sent));
        if (samples.Count > 96) samples.Dequeue();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight - 1;
        if (w < 50 || h < 10) return;
        bool traffic = samples.Count > 0 && samples.Peek().Sent.HasValue;
        double max = samples.Count == 0 ? 1 : Math.Max(1, samples.Max(s => Math.Max(s.Value, s.Sent ?? 0)));
        double min = traffic || samples.Count == 0 ? 0 : Math.Max(0, samples.Min(s => s.Value) * .88);
        double range = Math.Max(1, max - min);
        double step = (w - 33) / 96;
        var dpi = VisualTreeHelper.GetDpi(this);
        double x = w - step * samples.Count;
        double barWidth = step + .5 / dpi.DpiScaleX;
        foreach (var s in samples)
        {
            void Bar(double n, Brush brush)
            {
                double height = Math.Clamp((n-min)/range, 0, 1) * h;
                dc.DrawRectangle(brush, null, new Rect(x, h-height, barWidth, height));
            }
            if (s.Sent is { } sent) Bar(sent, Upload);
            Bar(s.Value, traffic ? Download : Latency);
            x += step;
        }
        for (int i = 0; i < 3; i++)
        {
            double y = h * i / 3;
            dc.DrawLine(GridLine, new Point(33, y + .5), new Point(w, y + .5));
            if (samples.Count == 0 || (i > 0 && h < 42)) continue;
            double v = max - range * i / 3;
            string label = traffic ? v >= 1073741824 ? $"{v/1073741824:0.#}G" : v >= 1048576 ? $"{v/1048576:0.#}M" : $"{v/1024:0}K" : $"{v:0.#}";
            var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 11.5, AxisText, dpi.PixelsPerDip);
            dc.DrawText(text, new Point(2, y - 1));
        }
        dc.DrawLine(Baseline, new Point(0,h), new Point(w,h));
    }
}
