using System.IO;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckPingAsync(MainWindow owner, string destination)
    {
        if (owner.ShowActivated) throw new Exception("The Ping check requires an isolated owner.");
        var targets = owner.PingTargets();
        if (targets.Length < 2) throw new Exception("Ping fixtures require two saved profiles.");
        foreach (var value in new[] { "", "-c", "bad name", "a;echo", "a'b", "host\n", "$(bad)", "x|y",
            "1.2.3.4/24", "[::1]:22", "1.2.3.4:22", "255.255.255.255", "224.0.0.1", "ff02::1", "::", "a..b" })
            if (PingProbe.Host(value) != null) throw new Exception("Unexpected Ping target acceptance.");
        if (PingProbe.Host("[::1]") != "::1" || PingProbe.Host("127.0.0.1") != "127.0.0.1" ||
            PingProbe.Host("a-1.example.") != "a-1.example.") throw new Exception("Valid Ping target rejected.");

        const string loss = "1 packets transmitted, 0 received, 100% packet loss, time 0ms";
        if (PingProbe.Parse(0, "64 bytes from example: icmp_seq=1 ttl=64 time=1.23 ms", "") != new PingSample(PingState.Reply, 1.23) ||
            PingProbe.Parse(1, loss, "").State != PingState.NoReply ||
            PingProbe.Parse(1, "1 packets transmitted, 0 packets received, 100% packet loss", "").State != PingState.NoReply ||
            PingProbe.Parse(1, loss, "Operation not permitted").State != PingState.PermissionDenied ||
            PingProbe.Parse(1, "Destination Host Unreachable\n" + loss, "").State != PingState.Unreachable ||
            PingProbe.Parse(2, "", "Name or service not known").State != PingState.ResolveFailed ||
            PingProbe.Parse(127, "", "").State != PingState.MissingPing ||
            PingProbe.Parse(null, loss, "").State != PingState.ExecFailed ||
            PingProbe.Parse(0, "time 0ms", "").State != PingState.ExecFailed)
            throw new Exception("Ping confused an unavailable source with packet loss.");

        // Exercise the actual toolbox, but never start a real local or remote probe.
        Click(owner, "ToolsButton");
        Click(owner, "PingTool");
        var opened = owner.OwnedWindows.OfType<PingWindow>().Single();
        try
        {
            if (opened.ShowActivated || opened.Destination.IsEditable || opened.Destination.Items.Count != targets.Length ||
                opened.Points.Items.OfType<PingRow>().Any(r => r.Last != null || r.Selected != r.Local))
                throw new Exception("Ping opened with an editable target, auto-start or preselected SSH origin.");
        }
        finally { opened.Close(); }

        int active = 0, calls = 0, peak = 0, wrong = 0;
        var gate = new object();
        PingSource Simulate(int index, PingState? blocked = null) => new(index == 0 ? null : new object(),
            $"1 / {index} · NODE-{index:00}", $"192.0.2.{index}:22", () => blocked, async (host, token) =>
        {
            lock (gate)
            {
                calls++;
                if (host != targets[0].Host || index > 4) wrong++;
                peak = Math.Max(peak, ++active);
            }
            try
            {
                await Task.Delay(30, token);
                return index switch
                {
                    0 => new(PingState.Reply, 18),
                    1 => new(PingState.Reply, 37),
                    2 => new(PingState.NoReply),
                    3 => new(PingState.MissingPing),
                    _ => new(PingState.TimedOut)
                };
            }
            finally { lock (gate) active--; }
        });
        PingSource[] fake = [Simulate(0), Simulate(1), Simulate(2), Simulate(3), Simulate(4), Simulate(5),
            Simulate(6, PingState.ExecDisabled), Simulate(7, PingState.Disconnected)];
        var stats = new PingRow(fake[0], () => { });
        stats.Add(new(PingState.Reply, 10));
        stats.Add(new(PingState.Reply, 20));
        stats.Add(new(PingState.NoReply));
        stats.Add(new(PingState.TimedOut));
        if (stats.Sent != 3 || stats.Lost != 1 || stats.Minimum != "10" || stats.Average != "15" ||
            stats.Maximum != "20" || stats.Current != "—") throw new Exception("Incorrect Ping latency statistics.");
        for (int i = 0; i < 60; i++) stats.Add(new(PingState.Unavailable));
        if (stats.Retained != 30 || stats.Sent != 3 || stats.Trend == null) throw new Exception("Ping history is not bounded.");

        var oldLanguage = Ui.Language;
        var view = new PingWindow(owner, targets[0].Id, () => fake);
        try
        {
            view.Show();
            var rows = view.Points.Items.Cast<PingRow>().ToArray();
            if (!view.StartPause.IsEnabled || rows[6].CanSelect || rows[7].CanSelect ||
                rows[6].Status == rows[7].Status || rows[0].CanSelect) throw new Exception("Ping source availability failed.");
            foreach (var row in rows.Skip(1)) row.Selected = true;
            if (rows.Count(r => r.Selected) != 5 || rows[5].Selected) throw new Exception("Ping source cap failed.");
            for (int i = 0; i < 25; i++)
                for (int point = 0; point < 3; point++)
                    rows[point].Add(new(PingState.Reply, 12 + 20 * point + (i + point * 3) % 7));
            Click(view, "StartPause");
            await WaitFor(() => rows[3].Last != null && rows[4].Last != null);
            if (calls != 5 || peak > 3 || wrong != 0 || view.Destination.IsEnabled || view.Refresh.IsEnabled ||
                rows[2].Lost != 1 || rows[3].Sent != 0 || rows[4].Sent != 0 || rows[4].Last?.State != PingState.TimedOut)
                throw new Exception("Ping selection, target lock, concurrency or loss accounting failed.");
            foreach (var code in new[] { "zh-CN", "zh-TW", "en" })
            {
                Ui.SetLanguage(code);
                view.UpdateLayout();
                if (view.Title != Ui.T("多地点 Ping") || !Equals(view.StartPause.Content, Ui.T("暂停")) ||
                    rows[3].Status != Ui.T("远端缺少 ping")) throw new Exception("Ping language refresh failed.");
                Capture(view, Path.Combine(destination, $"ping-{code}.png"));
            }
            Click(view, "StartPause");
            await WaitFor(() => view.Destination.IsEnabled);
            if (rows[2].Lost != 1 || !rows[1].Selected) throw new Exception("Pause erased Ping results.");
            Click(view, "Clear");
            if (rows.Any(r => r.Last != null || r.Sent != 0 || r.Lost != 0 || r.Trend != null || r.Loss != "—"))
                throw new Exception("Clear left stale Ping results.");
            rows[0].Add(new(PingState.Reply, 7));
            view.Destination.SelectedValue = targets[1].Id;
            if (rows[0].Sent != 0) throw new Exception("Ping mixed results for different targets.");
        }
        finally { view.Close(); Ui.SetLanguage(oldLanguage); }

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new PingSource(null, "", "", () => null, async (_, token) =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { if (token.IsCancellationRequested) cancelled.TrySetResult(); }
            return new(PingState.NoReply);
        });
        var closing = new PingWindow(owner, targets[0].Id, () => [waiting]);
        try
        {
            closing.Show();
            Click(closing, "StartPause");
            await started.Task.WaitAsync(TimeSpan.FromSeconds(8));
        }
        finally { closing.Close(); }
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Console.WriteLine("PASS Ping: saved targets, bounded simulated sources, ICMP results, pause/clear, language switching and close cancellation. No network requests.");

        static async Task WaitFor(Func<bool> success)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            while (!success()) await Task.Delay(15, stop.Token);
        }
    }
}
