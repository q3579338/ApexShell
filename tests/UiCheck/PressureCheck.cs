using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckPressure(MainWindow first, ServerProfile host, Process fixture)
    {
        const int perWindow = 19, total = 3 * perWindow, rounds = 32;
        var windows = new[] { first, first.OpenWorkspaceWindow(), first.OpenWorkspaceWindow() };
        static SessionPane[] Panes(MainWindow w) => w.SessionTabs.Items.Cast<MainWindow.SessionTab>()
            .Where(t => t.Detail == null).Select(t => t.Pane).ToArray();
        var gaps = new List<double>();
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        var tick = Stopwatch.StartNew();
        timer.Tick += (_, _) => { gaps.Add(tick.Elapsed.TotalMilliseconds); tick.Restart(); };
        static double P95(List<double> values) => values.Order().ElementAt((int)(values.Count * .95));
        static void Memory(SessionPane pane, string stage)
        {
            using var process = Process.GetCurrentProcess();
            long web = 0, render = 0;
            var children = pane.TerminalWeb.CoreWebView2.Environment.GetProcessInfos().DistinctBy(p=>p.ProcessId).ToArray();
            var renderers = children.Where(p=>p.Kind == Microsoft.Web.WebView2.Core.CoreWebView2ProcessKind.Renderer).Select(p=>p.ProcessId).ToHashSet();
            foreach (var pid in children.Select(p=>p.ProcessId))
            {
                try { using var child = Process.GetProcessById(pid); web += child.PrivateMemorySize64; if (renderers.Contains(pid)) render += child.PrivateMemorySize64; }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
            }
            Console.WriteLine($"{stage} private MiB: app {process.PrivateMemorySize64 / 1048576}, WebView2 {web / 1048576}, managed heap {GC.GetTotalMemory(false) / 1048576}, renderers={renderers.Count} rendererMiB={render / 1048576} totalMiB={(process.PrivateMemorySize64+web)/1048576}.");
        }
        try
        {
            Console.WriteLine($"{typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion}, isolated SSH, {windows.Length} x {perWindow}, {rounds} rounds.");
            int active = 0, peak = 0;
            var completed = new int[windows.Length];
            await Task.WhenAll(windows.Select((window, i) => window.RunConnectionBatchAsync(Enumerable.Range(0, 8), async j =>
            {
                if (completed[i]++ != j) throw new Exception("Batch order changed.");
                peak = Math.Max(++active, peak);
                try { await Task.Delay(i == 0 && j == 0 ? 320 : 35); }
                finally { active--; }
            }))).WaitAsync(TimeSpan.FromSeconds(6));
            if (peak != MainWindow.MaxBatchStarts || active != 0 || completed.Any(n => n != 8))
                throw new Exception($"Startup bound failed, peak {peak}.");
            Console.WriteLine($"PASS three simultaneous producers, peak {peak} concurrent starts.");
            var watch = Stopwatch.StartNew();
            tick.Restart();
            timer.Start();
            var opening = Task.WhenAll(windows.Select(w => w.OpenServerBatchAsync(Enumerable.Repeat(host.Id, perWindow))));
            while (await Task.WhenAny(opening, Task.Delay(5000)) != opening)
            {
                var partial = windows.SelectMany(Panes).ToArray();
                Console.WriteLine($"After {watch.Elapsed.TotalSeconds:F1}s: {partial.Length} tabs, {partial.Count(p => p.ActiveShell != null)} active, {partial.Count(p => p.TerminalWeb.CoreWebView2 != null)} WebViews initialized.");
                if (watch.Elapsed.TotalSeconds > 60) throw new TimeoutException("Batch opening did not finish.");
            }
            await opening;
            var panes = windows.SelectMany(Panes).ToArray();
            timer.Stop();
            Console.WriteLine($"Started {panes.Length} tabs ({panes.Count(p => p.ActiveShell != null)} connected) in {watch.Elapsed.TotalSeconds:F2}s. UI tick gap p95 {P95(gaps):F1} max {gaps.Max():F1} ms.");
            if (panes.Length != total || panes.Any(p => p.ActiveShell == null))
                throw new Exception("Connection failed: " + string.Join(", ", panes.Where(p => p.ActiveShell == null).Select(p => p.ConnectionLabel)));
            if (gaps.Max() > 1500 || P95(gaps) > 300) throw new Exception("Startup UI stalled.");
            var source = Panes(first)[^1];
            Memory(source, "Before");
            source.ShowCommands();
            var panel = source.QuickCommands;
            panel.RightTarget.SelectedIndex = 1;
            await Task.Delay(800);
            var confirm = new List<double>();
            var switches = new List<double>();
            long[] sent = new long[rounds];
            var reads = Task.Run(async () =>
            {
                var next = new Dictionary<string, int>();
                var second = new List<long>();
                for (int i = 0; i < total * rounds; i++)
                {
                    var line = await fixture.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
                    if (line?.Split(' ') is not [var round, var id, var time] || !int.TryParse(round, out int r) ||
                        r >= rounds || next.GetValueOrDefault(id) != r) throw new Exception("Unknown, duplicate or unordered receipt.");
                    next[id] = r + 1;
                    if (r == 1) second.Add(long.Parse(time) - Volatile.Read(ref sent[r]));
                }
                if (next.Count != total || next.Any(x => x.Value != rounds)) throw new Exception("Missing PTY receipts.");
                second.Sort();
                return second;
            });
            gaps.Clear();
            tick.Restart();
            timer.Start();
            var elapsed = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++)
            {
                panel.Preview.Text = $"fixture-load-{i}";
                Click(panel, "SendEdited");
                var review = source.PendingReview ?? throw new Exception("Missing review.");
                if (review.OtherWindows.IsChecked == true) throw new Exception("Implicit cross-window scope.");
                review.OtherWindows.IsChecked = true;
                await first.Dispatcher.InvokeAsync(() => review.UpdateLayout(), DispatcherPriority.Background);
                if (review.Recipients.Text.Split('\n').Length != total) throw new Exception("Missing targets.");
                Volatile.Write(ref sent[i], DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                watch.Restart();
                Press(review.Confirm);
                confirm.Add(watch.Elapsed.TotalMilliseconds);
                var peer = windows[1 + i % 2];
                watch.Restart();
                peer.SessionTabs.SelectedIndex = i / 2;
                peer.UpdateLayout();
                switches.Add(watch.Elapsed.TotalMilliseconds);
                await Task.Delay(16);
            }
            var receipts = await reads;
            timer.Stop();
            Console.WriteLine($"Received {rounds * total} ordered commands in {elapsed.Elapsed.TotalSeconds:F2}s, slow fixture reader round 2 at {receipts[^1]} ms, other {total-1} by {receipts[^2]} ms.");
            Console.WriteLine($"UI 15 ms tick gap n={gaps.Count} p95 {P95(gaps):F1} max {gaps.Max():F1} ms; confirm p95 {P95(confirm):F1} max {confirm.Max():F1} ms; tab select/layout p95 {P95(switches):F1} max {switches.Max():F1} ms.");
            Memory(source, "After");
            if (receipts[^1] - receipts[^2] < 500 || gaps.Count < 20 || P95(gaps) > 150 || gaps.Max() > 1000 ||
                confirm.Max() > 300 || switches.Max() > 500) throw new Exception("Pressure limits exceeded.");
            var drain = Stopwatch.StartNew();
            foreach (var pane in panes)
            {
                const string verify = """
                    (() => {
                        const b = terminal.buffer.active;
                        // A delayed PTY can echo the next input while the previous command is running.
                        // Its prompt then prefixes the first output line of the following batch.
                        const raw = Array.from({length:b.length}, (_,i)=>b.getLine(i).translateToString(true));
                        const rows = raw.map(s=>s.replace(/^(?:demo@workspace:~\$ )+/,"")).filter(s=>s.startsWith("load-"));
                        const pad = n=>String(n).padStart(2,"0");
                        const diff=rows.findIndex((s,i)=>s !== "load-"+pad(i>>4)+"-"+pad(i%16)+" 中文");
                        return rows.length === 512 && diff < 0 || {count:rows.length, diff, mismatch:rows[diff], last:rows.at(-1), sample:raw.filter(s=>s.includes("load-01-00")).slice(0,1), cols:terminal.cols, length:b.length, parsedSequence};
                    })()
                    """;
                string state;
                // Read through the same explicit wake path as cross-tab search.
                while ((state = await pane.QueryTerminalAsync(verify) ?? "unavailable") != "true")
                {
                    if (state == "unavailable")
                        throw new Exception($"Buffer read failed on tab {Array.IndexOf(panes,pane)}, sleeping={pane.RendererSleeping}, elapsed={drain.Elapsed.TotalSeconds:F1}s.");
                    if (drain.Elapsed.TotalSeconds > 6)
                    {
                        Console.WriteLine("Failed on tab " + Array.IndexOf(panes,pane) + ": " + state);
                        foreach (var sample in panes.Where((_,i) => i % 7 == 0))
                            Console.WriteLine("Check " + Array.IndexOf(panes,sample) + ": " + await sample.QueryTerminalAsync(verify));
                        throw new Exception("Lost or unordered terminal output.");
                    }
                    await Task.Delay(100);
                }
            }
            Console.WriteLine($"PASS {total} independent SSH sessions, {rounds * total} ordered receipts, {total * rounds * 16} UTF-8 lines in xterm, {switches.Count} switches alongside broadcasts.");

            Memory(source, "Verified");
            await Task.Delay(9000);
            Console.WriteLine($"Idle: {panes.Count(p=>p.RendererSleeping)} suspended, {panes.Count(p=>p.ActiveShell!=null)} connected.");
            Memory(source,"Idle");
            // Hold all four start slots, invoke the real Close All handler and release them.
            var peerWindow = windows[2];
            int begun = 0;
            var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var full = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = peerWindow.RunConnectionBatchAsync(Enumerable.Range(0, 19), _ =>
            {
                if (++begun == MainWindow.MaxBatchStarts) full.TrySetResult();
                return hold.Task;
            });
            await full.Task.WaitAsync(TimeSpan.FromSeconds(5));
            peerWindow.SessionMenu.Tag = peerWindow.SessionTabs.SelectedItem;
            peerWindow.CloseEveryTab.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent, peerWindow.CloseEveryTab));
            hold.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
            if (begun != MainWindow.MaxBatchStarts || peerWindow.SessionTabs.Items.Count != 0 || source.ActiveShell == null)
                throw new Exception("Queued starts survived Close All or another window was affected.");
            Console.WriteLine("PASS Close All stopped pending starts in its window and preserved other windows.");
        }
        finally
        {
            timer.Stop();
            foreach (var w in windows) w.Close();
        }
    }
}
