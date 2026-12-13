using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private sealed record SoakSample(double Seconds, double Host, double Web, double Working,
        double Managed, int Handles, int WebHandles);

    private static async Task CheckSoak(MainWindow first, ServerProfile profile, Process fixture)
    {
        const int perWindow = 19, total = 3 * perWindow;
        int rowsPerRound = 4;
        if (Environment.GetEnvironmentVariable("APEXSHELL_SOAK_ROWS") is { Length: > 0 } rowsValue &&
            (!int.TryParse(rowsValue, out rowsPerRound) || rowsPerRound is < 1 or > 128))
            throw new ArgumentException("Invalid APEXSHELL_SOAK_ROWS");
        var windows = new List<MainWindow> { first };
        var clock = new Stopwatch();
        var tick = new Stopwatch();
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        var gaps = new List<double>();
        var confirms = new List<double>();
        var switches = new List<double>();
        var replies = new List<double>();
        var samples = new List<SoakSample>();
        var closed = new List<WeakReference>();
        timer.Tick += (_, _) => { gaps.Add(tick.Elapsed.TotalMilliseconds); tick.Restart(); };

        static MainWindow.SessionTab Tab(MainWindow w, int i) => (MainWindow.SessionTab)w.SessionTabs.Items[i];
        static string Timing(List<double> times)
        {
            if (times.Count == 0) return "-";
            times.Sort();
            string result = $"{times[(int)(times.Count * .95)]:F1}/{times[^1]:F1}";
            times.Clear();
            return result;
        }
        async Task<SoakSample> Snapshot(string stage, int count, int rounds)
        {
            var targets = first.CommandSessions().ToArray();
            int active = targets.Count(t => t.Pane.ActiveShell != null);
            if (active != count || targets.Length != count) throw new IOException($"{stage}: {active}/{count} live SSH tabs.");
            double at = clock.Elapsed.TotalSeconds;
            var pids = Tab(first, 0).Pane.TerminalWeb.CoreWebView2.Environment.GetProcessInfos()
                .Select(info => info.ProcessId).Distinct().ToArray();
            // Never launch an external process monitor or block the dispatcher while reading OS counters.
            var web = await Task.Run(() =>
            {
                long bytes = 0, resident = 0;
                int processes = 0, handles = 0;
                foreach (int pid in pids)
                {
                    try
                    {
                        using var child = Process.GetProcessById(pid);
                        long memory = child.PrivateMemorySize64, working = child.WorkingSet64;
                        handles += child.HandleCount;
                        bytes += memory;
                        resident += working;
                        processes++;
                    }
                    catch (Exception e) when (e is ArgumentException or InvalidOperationException) { } // Exited.
                }
                return (bytes, resident, processes, handles);
            });
            if (web.processes == 0) throw new IOException("Missing WebView2 process data.");
            using var host = Process.GetCurrentProcess();
            const double mb = 1048576;
            double working = host.WorkingSet64 / mb;
            var s = new SoakSample(at, host.PrivateMemorySize64 / mb, web.bytes / mb,
                working + web.resident / mb, GC.GetTotalMemory(false) / mb, host.HandleCount, web.handles);
            Console.WriteLine($"SOAK {stage} t={at:F1}s rounds={rounds} live={active} privateMiB={s.Host+s.Web:F1} " +
                $"host={s.Host:F1} web={s.Web:F1} workingMiB={s.Working:F1} hostWS={working:F1} webWS={web.resident/mb:F1} " +
                $"managedMiB={s.Managed:F1} hostHandles={s.Handles} webHandles={s.WebHandles} webProcesses={web.processes} " +
                $"gen2={GC.CollectionCount(2)} closedStillAlive={closed.Count(x => x.IsAlive)}/{closed.Count} " +
                $"ms(p95/max) tick15={Timing(gaps)} confirm={Timing(confirms)} selectLayout={Timing(switches)} lastReceipt={Timing(replies)}");
            return s;
        }

        async Task<HashSet<int>> Receipts(int round, int count, Stopwatch watch)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var ids = new HashSet<int>();
            while (ids.Count < count)
            {
                var line = await fixture.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                if (line?.Split(' ') is not ["soak", var batch, var id] || !int.TryParse(batch, out int n) ||
                    n != round || !int.TryParse(id, out int shell) || shell <= 0 || !ids.Add(shell))
                    throw new IOException($"Duplicate, missing or unordered PTY receipt at round {round}, {ids.Count}/{count}.");
            }
            watch.Stop();
            return ids;
        }

        async Task<HashSet<int>> Broadcast(int round, int count)
        {
            var source = Tab(first, first.SessionTabs.Items.Count - 1).Pane;
            var panel = source.QuickCommands;
            panel.Preview.Text = $"fixture-soak-{round}";
            Click(panel, "SendEdited");
            var review = source.PendingReview ?? throw new IOException("Missing broadcast review.");
            if (review.OtherWindows.IsChecked == true) throw new IOException("Implicit cross-window scope.");
            if (count == total) review.OtherWindows.IsChecked = true;
            await first.Dispatcher.InvokeAsync(() => review.UpdateLayout(), DispatcherPriority.Background);
            if (review.Recipients.Text.Split('\n').Length != count || review.Command.Text != panel.Preview.Text)
                throw new IOException($"Wrong broadcast preview at round {round}.");
            var receiptTime = Stopwatch.StartNew();
            var reads = Receipts(round, count, receiptTime);
            var watch = Stopwatch.StartNew();
            Press(review.Confirm);
            confirms.Add(watch.Elapsed.TotalMilliseconds);
            if (count == total)
            {
                var peer = windows[1 + round % 2];
                int index = round / 2 % perWindow;
                watch.Restart();
                peer.SessionTabs.SelectedIndex = index;
                peer.UpdateLayout();
                switches.Add(watch.Elapsed.TotalMilliseconds);
                if (!Tab(peer, index).Pane.IsVisible) throw new IOException("Switched terminal is hidden.");
            }
            var ids = await reads;
            replies.Add(receiptTime.Elapsed.TotalMilliseconds);
            return ids;
        }

        // Keep only numbers across the shrink phase. Retaining a single pane can root its whole window.
        var identities = new int[total];
        var verified = Enumerable.Repeat(-1, total).ToArray();
        async Task Verify(int tab, int round, bool reduced = false)
        {
            var pane = reduced ? Tab(first, tab - (perWindow - 2)).Pane :
                Tab(windows[tab / perWindow], tab % perWindow).Pane;
            // Include the previous batch as an anchor. Read only the tail, even after scrollback rolls over.
            string script = $$"""
                (() => {
                    const b = terminal.buffer.active, from = {{Math.Max(0, verified[tab])}}, end = {{round}};
                    const batch = {{rowsPerRound}}, need = (end-from+1)*batch, rows = [];
                    // Once the test has written more than an entire history, check retention on every tab.
                    if ((end+1)*batch > terminal.rows + 6000 &&
                        (terminal.options.scrollback !== 6000 || b.baseY !== 6000))
                        return {limit:terminal.options.scrollback, retained:b.baseY};
                    for (let i = b.length-1; i >= 0 && rows.length < need; --i) {
                        const row = b.getLine(i).translateToString(true);
                        if (row.startsWith("soak:")) rows.push(row);
                    }
                    if (rows.length !== need) return {found:rows.length, need};
                    const id = Number(rows[0].split(":")[1]);
                    for (let i = 0; i < need; ++i) {
                        const expected = "soak:"+id+":"+(end-Math.floor(i/batch))+":"+(batch-1-i%batch)+" 中文";
                        if (rows[i] !== expected) return {offset:i, expected, actual:rows[i]};
                    }
                    return id;
                })()
                """;
            var wait = Stopwatch.StartNew();
            while (true)
            {
                var result = await pane.QueryTerminalAsync(script);
                if (int.TryParse(result, out int id) && id > 0)
                {
                    if (identities[tab] != 0 && identities[tab] != id) throw new IOException($"PTY changed on tab {tab}.");
                    identities[tab] = id;
                    verified[tab] = round;
                    return;
                }
                if (result == null || wait.Elapsed.TotalSeconds > 6)
                    throw new IOException($"Missing or unordered xterm output on tab {tab}, round {round}: {result ?? "unavailable"}");
                await Task.Delay(80);
            }
        }

        void Shrink()
        {
            var close = typeof(MainWindow).GetMethod("CloseTab", BindingFlags.Instance | BindingFlags.NonPublic)!;
            foreach (var w in windows)
            {
                int keep = w == first ? 2 : 0;
                while (w.SessionTabs.Items.Count > keep)
                {
                    var tab = Tab(w, 0);
                    closed.Add(new WeakReference(tab.Pane));
                    close.Invoke(w, [tab]);
                    if (tab.Pane.ActiveShell != null || w.SessionTabs.Items.Contains(tab))
                        throw new IOException("Close did not remove the SSH tab.");
                }
                if (w != first) w.Close();
            }
            windows.RemoveRange(1, windows.Count - 1);
            first.UpdateLayout();
        }

        try
        {
            int seconds = 1800;
            if (Environment.GetEnvironmentVariable("APEXSHELL_SOAK_SECONDS") is { Length: > 0 } value &&
                (!int.TryParse(value, out seconds) || seconds <= 0)) throw new ArgumentException("Invalid APEXSHELL_SOAK_SECONDS.");
            if (profile.Host != "127.0.0.1" || first.SessionTabs.Items.Count != 0)
                throw new IOException("Soak requires a fresh loopback workspace.");
            Console.WriteLine($"ApexShell {typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion} " +
                $"loopback soak 3x{perWindow}, target {seconds}s, {rowsPerRound} UTF-8 rows/PTY/round, natural GC.");
            windows.Add(first.OpenWorkspaceWindow());
            windows.Add(first.OpenWorkspaceWindow());
            await Task.WhenAll(windows.Select(w => w.OpenServerBatchAsync(Enumerable.Repeat(profile.Id, perWindow))))
                .WaitAsync(TimeSpan.FromSeconds(90));
            if (windows.Any(w => w.SessionTabs.Items.Count != perWindow)) throw new IOException("Missing soak tabs.");
            first.SessionTabs.SelectedIndex = perWindow - 1;
            Tab(first, perWindow - 1).Pane.ShowCommands();
            Tab(first, perWindow - 1).Pane.QuickCommands.RightTarget.SelectedIndex = 1;
            await Task.Delay(700);
            await Snapshot("ready", total, 0);
            int rounds = 0;
            double interval = Math.Min(2, seconds / 10.0), sampleEvery = Math.Min(15, seconds / 15.0);
            double nextSample = 0;
            clock.Restart();
            tick.Restart();
            timer.Start();
            do
            {
                double started = clock.Elapsed.TotalSeconds;
                var ids = await Broadcast(rounds, total);
                if (rounds == 0) await Task.WhenAll(Enumerable.Range(0, total).Select(i => Verify(i, rounds)));
                else await Task.WhenAll(Verify(rounds % perWindow, rounds),
                    Verify((1 + rounds % 2) * perWindow + rounds / 2 % perWindow, rounds));
                if (!ids.SetEquals(identities)) throw new IOException($"Changed SSH recipient set at round {rounds}.");
                rounds++;
                if (clock.Elapsed.TotalSeconds >= nextSample)
                {
                    samples.Add(await Snapshot("load", total, rounds));
                    nextSample = clock.Elapsed.TotalSeconds + sampleEvery;
                }
                double delay = Math.Min(seconds, started + interval) - clock.Elapsed.TotalSeconds;
                if (delay > 0) await Task.Delay(TimeSpan.FromSeconds(delay));
            } while (clock.Elapsed.TotalSeconds < seconds);
            await Task.WhenAll(Enumerable.Range(0, total).Select(i => Verify(i, rounds - 1)));
            timer.Stop();
            var end = await Snapshot("end", total, rounds);
            samples.Add(end);
            // Exclude the first quarter from the steady-state comparison. Avoid inferring a leak from a peak.
            foreach (var group in samples.Where(s => s.Seconds >= seconds / 4.0)
                .GroupBy(s => Math.Min(3, (int)(4 * s.Seconds / seconds))))
            {
                Console.WriteLine($"SOAK steady {group.Key}/3 n={group.Count()} mean privateMiB={group.Average(s => s.Host+s.Web):F1} " +
                    $"host={group.Average(s => s.Host):F1} web={group.Average(s => s.Web):F1} workingMiB={group.Average(s => s.Working):F1} " +
                    $"managedMiB={group.Average(s => s.Managed):F1} hostHandles={group.Average(s => s.Handles):F1} webHandles={group.Average(s => s.WebHandles):F1}");
            }
            Shrink();
            var survivors = await Broadcast(rounds, 2);
            if (closed.Count != total - 2 || !survivors.SetEquals(identities.Skip(perWindow - 2).Take(2)))
                throw new IOException("Unexpected surviving SSH sessions.");
            await Task.WhenAll(Verify(perWindow - 2, rounds, true), Verify(perWindow - 1, rounds, true));
            await Snapshot("shrunk", 2, rounds + 1);
            await Task.Delay(3000);
            await Snapshot("settling", 2, rounds + 1);
            await Task.Delay(7000);
            var settled = await Snapshot("settled", 2, rounds + 1);
            Console.WriteLine($"SOAK reclaimed privateMiB={end.Host+end.Web-settled.Host-settled.Web:F1} workingMiB={end.Working-settled.Working:F1} " +
                $"hostHandles={end.Handles-settled.Handles} webHandles={end.WebHandles-settled.WebHandles}");
            // Separate retention probe, only after all natural-memory and recovery measurements.
            for (int i = 0; i < 3 && closed.Any(reference => reference.IsAlive); i++)
            {
                await first.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Run(() =>
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                });
                await Task.Delay(350);
            }
            await Snapshot("afterForcedGC", 2, rounds + 1);
            Console.WriteLine($"PASS {total} loopback SSH tabs for {end.Seconds:F1}s, {rounds} broadcasts and switches, " +
                $"{(long)rounds*total} ordered receipts, {(long)rounds*total*rowsPerRound} verified xterm rows, 2 surviving tabs rechecked.");
        }
        finally
        {
            timer.Stop();
            foreach (var window in windows) window.Close();
        }
    }
}
