using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SshWorkbench.Desktop;

internal sealed class EchoBatch
{
    internal sealed record Recipient(WeakReference<SessionPane> Pane, string Name, int Window, int Tab, bool Sent);
    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal List<Recipient> Rows { get; } = [];
}

public partial class SessionPane
{
    internal Action<EchoBatch>? CompareBatch { get; set; }
    private bool comparing;
    private void FinishEcho()
    {
        if (!comparing) return;
        comparing = false;
        try { Post(new { type="echoFinish" }); }
        catch (Exception e) when (RendererError(e)) { }
    }

    private void MarkEcho(string id, string text)
    {
        comparing = true;
        try { Post(new { type="echoMark", id, input=text.Length <= 2048 && !text.Contains('\n') ? text.TrimEnd('\r') : null }); }
        catch (Exception e) when (RendererError(e)) { }
    }
}

public partial class MainWindow
{
    private EchoBatch? lastComparison;
    private SessionInsights? searchView, compareView;

    private void SearchSessionsClicked(object sender, RoutedEventArgs e)
    {
        if (searchView != null) { searchView.Activate(); return; }
        searchView = new SessionInsights(this, null);
        searchView.Closed += (_,_) => searchView = null;
        searchView.Show();
    }
    private void CompareSessionsClicked(object sender, RoutedEventArgs e)
    {
        var batch = group.Windows.Select(w=>w.lastComparison).FirstOrDefault(b=>b != null);
        if (batch == null)
        {
            MessageBox.Show(this, Ui.T("请先在群发确认区勾选「对比本次回显」。"), Ui.T("对比群发回显…"));
            return;
        }
        ShowBatch(batch);
    }
    private void ShowBatch(EchoBatch batch)
    {
        foreach (var w in group.Windows) w.lastComparison = batch;
        if (compareView?.Batch == batch) { compareView.Activate(); return; }
        compareView?.Close();
        compareView = new SessionInsights(this, batch);
        compareView.Closed += (_,_) => compareView = null;
        compareView.Show();
    }
    private async void SleepSessionsClicked(object sender, RoutedEventArgs e)
    {
        var panes = CommandSessions().Select(t=>t.Pane).Distinct().Where(p=>!p.IsVisible).ToArray();
        int count = 0;
        foreach (var chunk in panes.Chunk(4))
            count += (await Task.WhenAll(chunk.Select(p=>p.SleepRendererAsync()))).Count(ok=>ok);
        if (!exiting) ShowWorkStatus(Ui.F($"后台终端已休眠 {count} / {panes.Length}，有输出时自动唤醒。"));
    }

    internal bool JumpToPane(SessionPane pane)
    {
        if (Window.GetWindow(pane) is not Window host) return false;
        if (host is MainWindow owner)
        {
            var tab = owner.sessions.FirstOrDefault(t=>t.Detail == null && t.Pane == pane);
            if (tab == null) return false;
            owner.SessionTabs.SelectedItem = tab;
        }
        if (!host.IsVisible) host.Show();
        if (host.WindowState == WindowState.Minimized) host.WindowState = WindowState.Normal;
        host.Activate();
        pane.FocusTerminal();
        return true;
    }
}

internal partial class SessionInsights : Window
{
    internal sealed record Hit(int Row,int End,string Text);
    internal sealed record Output(string Text,string State);
    internal sealed record Item(WeakReference<SessionPane> Pane, string Source, int Line, string Text, string State, string Status)
    {
        public string Preview => Text.Split('\n',2)[0];
    }
    private readonly MainWindow home;
    internal EchoBatch? Batch { get; }
    private string searched = "";
    private bool ended;
    private int revision;

    internal SessionInsights(MainWindow owner,EchoBatch? batch)
    {
        home = owner;
        Owner = owner;
        Batch = batch;
        ShowActivated = owner.ShowActivated;
        ShowInTaskbar = false;
        InitializeComponent();
        Title = Ui.T(batch == null ? "搜索全部终端…" : "对比群发回显…");
        SourceColumn.Header = Ui.T("窗口 / 标签 · 连接");
        StatusColumn.Header = Ui.T(batch == null ? "缓冲区行号" : "分组 / 状态");
        LineColumn.Header = Ui.T(batch == null ? "匹配内容" : "回显首行");
        Go.Content = Ui.T(batch == null ? "查找" : "刷新");
        Query.Visibility = batch == null ? Visibility.Visible : Visibility.Collapsed;
        Hint.Visibility = batch == null ? Visibility.Collapsed : Visibility.Visible;
        Hint.Text = Ui.T("按相同回显分组。仅供对照，提示符识别不代表执行成功。");
        Summary.Text = Ui.T("搜索本工作区所有窗口的终端缓冲区，每个标签最多显示最近 25 个匹配行。");
        Closed += (_,_) => { ended = true; revision++; };
        Loaded += async (_,_) =>
        {
            if (batch == null) { Query.Focus(); return; }
            Summary.Text = Ui.T("正在等候各会话回显…");
            await Task.Delay(350);
            if (!ended && revision == 0) await RunAsync(true);
        };
    }

    private static string Label(int window,int tab,string name) => $"{window} / {(tab < 0 ? "↗" : "")}{Math.Abs(tab)} · {name}";
    private async void RunClicked(object sender,RoutedEventArgs args) => await RunAsync();
    private async void QueryKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await RunAsync(); }
    }

    internal async Task RunAsync(bool auto = false)
    {
        if (ended || !Go.IsEnabled) return;
        int version = ++revision;
        searched = Query.Text;
        if (Batch == null && searched.Length == 0) { GridRows.ItemsSource=null; Summary.Text=Ui.T("请输入搜索内容。"); return; }
        Go.IsEnabled = Query.IsEnabled = false;
        try
        {
            var targets = Batch?.Rows.ToArray() ?? home.CommandSessions().Select(t=>
                new EchoBatch.Recipient(new(t.Pane),t.Pane.Profile.Name,t.WindowNumber,t.Tab,true)).ToArray();
            var rows = new List<Item>();
            int unavailable = 0;
            string js = Batch == null ? $"findInBuffer({JsonSerializer.Serialize(searched)})" :
                $"readEcho({JsonSerializer.Serialize(Batch.Id)})";
            foreach (var group in targets.Chunk(4))
            {
                var values = await Task.WhenAll(group.Select(t=> t.Sent && t.Pane.TryGetTarget(out var pane) ?
                    pane.QueryTerminalAsync(js) : Task.FromResult<string?>(null)));
                if (ended) return;
                for(int i=0; i<group.Length; i++)
                {
                    var t = group[i];
                    string label = Label(t.Window,t.Tab,t.Name);
                    string json = values[i] ?? "null";
                    if (Batch == null)
                    {
                        if (JsonSerializer.Deserialize<Hit[]>(json) is not { } hits) { unavailable++; continue; }
                        foreach (var h in hits)
                            rows.Add(new(t.Pane,label,h.End,h.Text,"hit",(h.Row+1).ToString()));
                    }
                    else
                    {
                        var echo = JsonSerializer.Deserialize<Output>(json);
                        string state = !t.Sent ? "skipped" : echo?.State ?? "missing";
                        string status = Ui.T(state switch {
                            "skipped"=>"未发送", "live"=>"未识别结束", "partial"=>"仅部分回显", "prompt"=>"已识别提示符", _=>"回显不可用" });
                        rows.Add(new(t.Pane,label,-1,echo?.Text ?? "",state,status));
                    }
                }
            }
            if (ended) return;
            int selected = Math.Max(0,GridRows.SelectedIndex);
            if (Batch != null)
            {
                var groups = rows.Where(r=>r.State=="prompt").GroupBy(r=>r.Text,StringComparer.Ordinal)
                    .OrderByDescending(g=>g.Count()).Select((g,i)=>(g.Key,Number:i+1)).ToDictionary(x=>x.Key,x=>x.Number);
                for(int i=0;i<rows.Count;i++)
                    if (rows[i].State=="prompt") rows[i]=rows[i] with { Status=Ui.F($"第 {groups[rows[i].Text]} 组") };
                int other = rows.Count(r=>r.State!="prompt");
                Summary.Text=Ui.F($"共 {rows.Count} 个会话，{groups.Count} 组回显，{other} 个未分组。");
            }
            else Summary.Text=Ui.F($"搜索了 {targets.Length} 个终端，匹配 {rows.Count} 行，{unavailable} 个终端不可用。");
            GridRows.ItemsSource = rows;
            if (rows.Count>0) GridRows.SelectedIndex = Math.Min(selected,rows.Count-1);
            if (auto && rows.Any(r=>r.State is "live" or "missing"))
            {
                Go.IsEnabled = true;
                await Task.Delay(1400);
                if (!ended && revision == version) await RunAsync();
            }
        }
        catch (JsonException) { Summary.Text=Ui.T("回显不可用"); }
        finally { if (revision == version) Go.IsEnabled=Query.IsEnabled=true; }
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        var row = GridRows.SelectedItem as Item;
        Open.IsEnabled = row != null;
        Details.Text = row?.Text ?? "";
        Details.ScrollToHome();
    }
    private async void JumpClicked(object sender,RoutedEventArgs e) => await JumpAsync();
    private async void DoubleClicked(object sender,MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(GridRows,d) is DataGridRow)
            await JumpAsync();
    }
    private async void RowKey(object sender,KeyEventArgs e) { if(e.Key==Key.Enter){e.Handled=true;await JumpAsync();} }
    private void OnKey(object sender,KeyEventArgs e) { if(e.Key==Key.Escape){e.Handled=true;Close();} }
    internal async Task JumpAsync()
    {
        if (GridRows.SelectedItem is not Item item || !item.Pane.TryGetTarget(out var pane) || !home.JumpToPane(pane))
        { Summary.Text=Ui.T("终端已关闭。"); return; }
        if (Batch == null && await pane.QueryTerminalAsync($"findInBuffer({JsonSerializer.Serialize(searched)},{item.Line},{JsonSerializer.Serialize(item.Text)})") != "true")
        { Summary.Text=Ui.T("终端内容已变化，请重新搜索。"); return; }
        if (!ended) Close();
    }
}
