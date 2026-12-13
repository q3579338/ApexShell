using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal sealed record PingTarget(Guid Id, string Name, string Host)
{
    public string Label => $"{Name}    {Host}";
}

internal sealed record PingSource(object? Connection, string Name, string Address, Func<PingState?> Blocked,
    Func<string, CancellationToken, Task<PingSample>> Measure);

internal sealed class PingRow(PingSource source, Action selectionChanged) : INotifyPropertyChanged
{
    private const int HistoryLimit = 30;
    private readonly Queue<PingSample> history = new();
    private double total, minimum, maximum;
    internal PingSource Source { get; set; } = source;
    internal long Sent { get; private set; }
    internal long Lost { get; private set; }
    internal PingSample? Last { get; private set; }
    internal int Retained => history.Count;
    internal bool Local => Source.Connection == null;
    public string Name => Local ? Ui.T("本机") : Source.Name;
    public string Address => Local ? "ICMP" : Source.Address;
    public bool CanSelect { get; private set; }
    public bool Selected
    {
        get;
        set
        {
            if (field == value || !CanSelect) return;
            field = value;
            selectionChanged();
        }
    } = source.Connection == null;

    public string Status => (Source.Blocked() ?? (Selected ? Last?.State : null)) switch
    {
        PingState.Reply => Ui.T("响应正常"),
        PingState.NoReply => Ui.T("回复超时"),
        PingState.Unreachable => Ui.T("目标不可达"),
        PingState.InvalidHost => Ui.T("目标地址无效"),
        PingState.ResolveFailed => Ui.T("域名解析失败"),
        PingState.MissingPing => Ui.T("远端缺少 ping"),
        PingState.PermissionDenied => Ui.T("无 ICMP 权限"),
        PingState.ExecDisabled => Ui.T("Exec 已禁用"),
        PingState.Disconnected => Ui.T("连接已断开"),
        PingState.TimedOut => Ui.T("测点执行超时"),
        PingState.ExecFailed => Ui.T("远端执行失败"),
        PingState.Unavailable => Ui.T("测点不可用"),
        _ => Selected ? Ui.T("等待采样") : Ui.T("未选择")
    };

    public string Current => Last is { State: PingState.Reply } sample && Selected && Source.Blocked() == null
        ? Format(sample.Milliseconds) : "—";
    public string Minimum => Sent == Lost ? "—" : Format(minimum);
    public string Maximum => Sent == Lost ? "—" : Format(maximum);
    public string Average => Sent == Lost ? "—" : Format(total / (Sent - Lost));
    public string Loss => Sent == 0 ? "—" : $"{100d * Lost / Sent:0.#}%";
    public string Counts => Ui.F($"已发送 {Sent} 个，丢失 {Lost} 个");
    public ImageSource? Trend { get; private set; }
    private static string Format(double value) => value.ToString(value < 1 ? "0.###" : value < 100 ? "0.##" : "0.#");
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Refresh(bool editable, bool atLimit)
    {
        CanSelect = editable && !Local && (Selected || !atLimit && Source.Blocked() == null);
        PropertyChanged?.Invoke(this, new(null));
    }

    internal void Reset()
    {
        Last = null;
        Sent = Lost = 0;
        total = minimum = maximum = 0;
        history.Clear();
        Trend = null;
        PropertyChanged?.Invoke(this, new(null));
    }

    internal void Add(PingSample sample)
    {
        Last = sample;
        if (sample.State == PingState.Reply)
        {
            minimum = Sent == Lost ? sample.Milliseconds : Math.Min(minimum, sample.Milliseconds);
            maximum = Math.Max(maximum, sample.Milliseconds);
            total += sample.Milliseconds;
            Sent++;
        }
        else if (sample.State == PingState.NoReply) { Lost++; Sent++; }
        history.Enqueue(sample);
        if (history.Count > HistoryLimit) history.Dequeue();
        Trend = DrawTrend();
        PropertyChanged?.Invoke(this, new(null));
    }

    private DrawingImage DrawTrend()
    {
        var drawing = new DrawingGroup();
        var peak = Math.Max(1, history.Max(s => s.Milliseconds));
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, HistoryLimit * 5, 27));
            int x = (HistoryLimit - history.Count) * 5;
            foreach (var point in history)
            {
                var (brush, height) = point.State switch
                {
                    PingState.Reply => ("AccentBrush", Math.Max(3, 27 * point.Milliseconds / peak)),
                    PingState.NoReply => ("DangerBrush", 27d),
                    _ => ("TertiaryBrush", 3d)
                };
                dc.DrawRectangle((Brush)Application.Current.FindResource(brush), null, new Rect(x, 27 - height, 4, height));
                x += 5;
            }
        }
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
