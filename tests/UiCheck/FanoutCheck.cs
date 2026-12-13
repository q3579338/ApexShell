using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckFanout(MainWindow first, ServerProfile profile,
        Process fixture, string destination)
    {
        var version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Console.WriteLine($"ApexShell {version}, loopback SSH PTYs, identical profile on every tab.");
        static SessionPane[] Panes(MainWindow w) => w.SessionTabs.Items.Cast<MainWindow.SessionTab>()
            .Where(t => t.Detail == null).Select(t => t.Pane).ToArray();
        async Task Open(MainWindow w, int count)
        {
            for (int i = 0; i < count; i++) await w.OpenServerAsync(profile).WaitAsync(TimeSpan.FromSeconds(15));
            if (Panes(w).Length != count || Panes(w).Any(p => p.ActiveShell == null)) throw new Exception("Missing SSH tab.");
        }
        var gaps = new List<double>();
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        var clock = new Stopwatch();
        timer.Tick += (_, _) => { gaps.Add(clock.Elapsed.TotalMilliseconds); clock.Restart(); };
        void StartTiming() { gaps.Clear(); clock.Restart(); timer.Start(); }
        void StopTiming()
        {
            timer.Stop();
            var sorted = gaps.Order().ToArray();
            Console.WriteLine($"15 ms UI input timer: {sorted.Length} ticks, p95 gap {sorted[(int)(sorted.Length * .95)]:F1} ms, max gap {sorted[^1]:F1} ms.");
        }
        try
        {
            await Open(first, 20);
            var origin = Panes(first)[^1];
            var panel = origin.QuickCommands;
            var tools = (LocalTools)typeof(SessionPane).GetField("tools", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(origin)!;
            var snippets = new[] { 3, 9, 11 }.ToDictionary(i => i,
                i => tools.SetSnippet(new SavedCommand($"测试群发 {i}", $"fixture-fanout-{i}", GroupId: tools.SelectedGroup)));
            origin.ShowCommands();
            panel.RightTarget.SelectedIndex = 1;
            panel.LeftTarget.SelectedIndex = 1;
            await Task.Delay(700);
            var local = new HashSet<string>();
            var global = new HashSet<string>();
            async Task Round(int batch, int count, bool other = false, bool cancel = false, bool left = false)
            {
                string command = $"fixture-fanout-{batch}";
                if (left)
                {
                    panel.Entries.SelectedItem = snippets[batch];
                    if (!panel.SendSelected.IsEnabled) throw new Exception("Left send disabled.");
                }
                else panel.Preview.Text = command;
                long start = 0;
                var watch = Stopwatch.StartNew();
                double prompt = 0, enqueue = 0;
                var confirmation = first.Dispatcher.InvokeAsync(() =>
                {
                    var review = origin.PendingReview ?? throw new Exception("No review.");
                    prompt = watch.Elapsed.TotalMilliseconds;
                    if (review.OtherWindows.IsChecked == true) throw new Exception("Cross-window opt-in leaked.");
                    if (other) review.OtherWindows.IsChecked = true;
                    if (!review.Heading.Text.Contains($"{count} 个 SSH 会话") ||
                        review.Recipients.Text.Split('\n').Length != count || review.Command.Text != command)
                        throw new Exception("Wrong preview.");
                    if (cancel) { Press(review.Cancel); return; }
                    if (batch == 9)
                    {
                        review.UpdateLayout();
                        foreach (var control in new FrameworkElement[] { review.OtherWindows, review.Confirm, review.Cancel, review.Command, review.Recipients })
                        {
                            var bounds = control.TransformToAncestor(review).TransformBounds(new Rect(control.RenderSize));
                            if (!control.IsVisible || bounds.Top < 0 || bounds.Bottom > review.ActualHeight + 1 || bounds.Height < 10)
                                throw new Exception("Review clipped: " + control.Name);
                        }
                        CaptureElement(review, Path.Combine(destination, "broadcast.png"));
                    }
                    start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    watch.Restart();
                    Press(review.Confirm);
                    enqueue = watch.Elapsed.TotalMilliseconds;
                }, DispatcherPriority.ApplicationIdle);
                Click(panel, left ? "SendSelected" : "SendEdited");
                await confirmation;
                if (cancel) return;
                var ids = new HashSet<string>();
                long last = 0;
                for (int i = 0; i < count; i++)
                {
                    var line = await fixture.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
                    if (line?.Split(' ') is not [var round, var id, var at] || int.Parse(round) != batch || !ids.Add(id))
                        throw new Exception($"Duplicate, out-of-order or cancelled send at {batch}.");
                    if (batch == 17 && i == 19)
                    {
                        long slow = long.Parse(at) - start;
                        Console.WriteLine($"19 readers ready within {last} ms, delayed PTY read at {slow} ms.");
                        if (slow - last < 500) throw new Exception("Could not isolate slow reader.");
                    }
                    last = Math.Max(last, long.Parse(at) - start);
                }
                if (batch == 1) local = ids;
                if (batch == 9) global = ids;
                if (other ? !global.SetEquals(ids) || !ids.IsSupersetOf(local) : !local.SetEquals(ids))
                    throw new Exception("Changed session identities.");
                Console.WriteLine($"Batch {batch} {(left ? "left" : "right")}: {count} unique receipts, dialog {prompt:F1} ms, confirm-to-return {enqueue:F1} ms, last server receipt {last} ms.");
            }
            await Round(1, 20);
            StartTiming();
            for (int i = 2; i <= 6; i++) await Round(i, 20, left: i == 3);
            await Task.Delay(1100);
            StopTiming();
            foreach (var pane in Panes(first))
                if (await TerminalHas(pane, "received-round-6!") != "true" ||
                    await pane.TerminalWeb.ExecuteScriptAsync("""
                        (() => {
                            const b = terminal.buffer.active;
                            const lines = Array.from({length:b.length}, (_,i) => b.getLine(i).translateToString(true))
                                .filter(s => s.startsWith('fanout-output-'));
                            return lines.length === 240 && lines.every((s,i) => s === 'fanout-output-' + String(i).padStart(3,'0'));
                        })()
                        """) != "true") throw new Exception("Background output did not drain in order.");
            Console.WriteLine("PASS 20 sessions x 6 rounds, 4,800 output lines with end markers in every terminal.");
            var second = first.OpenWorkspaceWindow();
            await Open(second, 5);
            await Task.Delay(500);
            await Round(7, 25, true, cancel: true);
            await Round(8, 20);
            await Round(9, 25, true, left: true);
            await Round(10, 25, true);
            await Round(11, 20, left: true);
            await Task.Delay(500);
            foreach (var pane in Panes(second))
                if (await TerminalHas(pane, "received-round-10!") != "true" || await TerminalHas(pane, "received-round-11!") == "true")
                    throw new Exception("Unexpected cross-window output.");
            Console.WriteLine("PASS 20+5 SSH tabs, cancelled round absent, scope resets, both Send buttons.");

            panel.Preview.Text = "fixture-fanout-12";
            Click(panel, "SendEdited");
            var cancelled = origin.PendingReview ?? throw new Exception("Missing pending review.");
            first.SessionTabs.SelectedIndex = 0;
            first.UpdateLayout();
            if (origin.PendingReview != null || !panel.IsEnabled) throw new Exception("Hidden review still armed.");
            first.SessionTabs.SelectedIndex = first.SessionTabs.Items.Count - 1;
            first.UpdateLayout();
            Press(cancelled.Confirm);
            panel.Preview.Text = "fixture-fanout-13";
            Click(panel, "SendEdited");
            var review = origin.PendingReview ?? throw new Exception("Missing reconnect review.");
            review.OtherWindows.IsChecked = true;
            var replacement = Panes(second)[0];
            replacement.Disconnect();
            await replacement.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (replacement.ActiveShell == null) throw new Exception("Replacement failed.");
            Press(review.Confirm);
            Press(review.Confirm);
            var retained = new HashSet<string>();
            for (int i = 0; i < 24; i++)
            {
                var line = await fixture.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
                if (line?.Split(' ') is not ["13", var id, _] || !retained.Add(id) || !global.Contains(id))
                    throw new Exception("Stale or duplicate broadcast.");
            }
            await Round(14, 20);
            if (await TerminalHas(replacement, "received-round-13!") == "true") throw new Exception("Sent to reconnected shell.");
            Console.WriteLine("PASS hidden review cancelled, changed session skipped, stale second confirmation ignored.");
            await origin.TerminalWeb.ExecuteScriptAsync("terminal.paste('x'.repeat(1048577))");
            await Task.Delay(250);
            if (await origin.TerminalWeb.ExecuteScriptAsync("document.getElementById('control-status').textContent.includes('未发送')") != "true")
                throw new Exception("Oversized paste did not report rejection.");
            await Round(15, 20);
            Console.WriteLine("PASS rejected oversized terminal paste without sending a prefix.");
            var detached = first.SessionTabs.Items.Cast<MainWindow.SessionTab>().First();
            typeof(MainWindow).GetMethod("Detach", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(first, [detached, null]);
            first.SessionTabs.SelectedItem = first.SessionTabs.Items.Cast<MainWindow.SessionTab>().Single(t => t.Pane == origin);
            first.UpdateLayout();
            await Round(16, 20);
            Console.WriteLine("PASS detached tab still receives its original window's broadcast once.");
            await Round(17, 20);
            Console.WriteLine("PASS one slow fixture reader did not delay the 19 other PTYs.");
        }
        finally
        {
            timer.Stop();
            foreach (var w in Application.Current.Windows.OfType<MainWindow>().ToArray()) w.Close();
        }
    }
}
