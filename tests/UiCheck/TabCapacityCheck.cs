using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    // Opt-in diagnostic on the isolated desktop using TabLatencyCase's disposable loopback server.
    private static async Task CheckTabCapacity(MainWindow window, ServerProfile profile, MethodInfo create)
    {
        var close = typeof(MainWindow).GetMethod("CloseTab", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var collected = new List<WeakReference>();
        var tabs = window.SessionTabs;
        MainWindow.SessionTab At(int i) => (MainWindow.SessionTab)tabs.Items[i];
        async Task Grow(int size)
        {
            while (tabs.Items.Count < size)
            {
                var pane = (SessionPane)create.Invoke(window, [profile])!;
                await pane.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(12));
                if (pane.ActiveShell == null) throw new IOException("No live shell: " + pane.ConnectionLabel);
            }
            await Task.Delay(650);
        }
        void Shrink()
        {
            tabs.SelectedIndex = 0;
            while (tabs.Items.Count > 2)
            {
                var tab = At(tabs.Items.Count - 1);
                collected.Add(new WeakReference(tab.Pane));
                close.Invoke(window, [tab]);
            }
            window.UpdateLayout();
        }
        void Snapshot(string label)
        {
            const double mb = 1048576;
            using var main = Process.GetCurrentProcess();
            long child = 0;
            int count = 0;
            var env = At(0).Pane.TerminalWeb.CoreWebView2.Environment;
            foreach (var pid in env.GetProcessInfos().Select(info => info.ProcessId).Distinct())
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    child += process.PrivateMemorySize64;
                    count++;
                }
                catch (ArgumentException) { } // Process exited during sampling.
                catch (InvalidOperationException) { }
            }
            if (count == 0) throw new IOException("No WebView2 processes found.");
            long host = main.PrivateMemorySize64;
            Console.WriteLine($"{label} tabs={tabs.Items.Count} privateMiB={(child+host)/mb:F1} host={host/mb:F1} web={child/mb:F1} webProcesses={count} managed={GC.GetTotalMemory(false)/mb:F1} handles={main.HandleCount} closedStillAlive={collected.Count(x=>x.IsAlive)}/{collected.Count}");
        }
        async Task Switch(bool stream)
        {
            int n = tabs.Items.Count;
            if (stream)
                for (int i = 0; i < n; i++) At(i).Pane.ActiveShell!.Send("fixture-stream\r");
            var times = new List<double>();
            for (int i = 0; i < n + 40; i++)
            {
                var target = At(i % n);
                var browser = target.Pane.TerminalWeb.CoreWebView2;
                var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Painted(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
                {
                    using var envelope = JsonDocument.Parse(args.WebMessageAsJson);
                    if (envelope.RootElement.TryGetProperty("type", out var t) && t.GetString()=="capacityPaint") frame.TrySetResult();
                }
                browser.WebMessageReceived += Painted;
                try
                {
                    var watch = Stopwatch.StartNew();
                    tabs.SelectedItem = target;
                    window.UpdateLayout();
                    await browser.ExecuteScriptAsync("requestAnimationFrame(()=>chrome.webview.postMessage({type:'capacityPaint'}))");
                    await frame.Task.WaitAsync(TimeSpan.FromSeconds(4));
                    if (!target.Pane.IsVisible || target.Pane.ActiveShell == null) throw new Exception("Missing shell.");
                    if (i >= n) times.Add(watch.Elapsed.TotalMilliseconds);
                }
                finally { browser.WebMessageReceived -= Painted; }
            }
            times.Sort();
            Console.WriteLine($"frameMs tabs={n} samples={times.Count} median={(times[19]+times[20])/2:F1} p95={times[37]:F1} max={times[^1]:F1} burst={stream}");
            if (stream)
            {
                for (int i = 0; i < n; i++)
                {
                    var pane = At(i).Pane;
                    for (int j=0; j<100 && await TerminalHas(pane,"stream-finished")!="true"; j++) await Task.Delay(30);
                    if (await TerminalHas(pane,"stream-finished")!="true") throw new IOException($"Stream {i} did not finish.");
                }
            }
        }
        Console.WriteLine($"ApexShell {typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion} / loopback / private commit includes WebView2");
        await Grow(2);
        await Switch(false);
        Snapshot("initial");
        await Grow(10);
        await Switch(false);
        Snapshot("mid");
        for (int round = 1; round <= 3; round++)
        {
            await Grow(20);
            Snapshot($"open{round}");
            await Switch(true);
            Snapshot($"stream{round}");
            Shrink();
            await Task.Delay(2200);
            Snapshot($"idle{round}");
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(700);
            Snapshot($"gc{round}");
        }
        await Switch(false);
        // Give pending WebView2 callbacks and WPF cleanup time to drain after the final close.
        for (int i = 1; i <= 3; i++)
        {
            await Task.Delay(5000);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Snapshot($"settled{i*5}s");
        }
        if (collected.Any(w => w.IsAlive)) throw new Exception("Closed terminal panes are still rooted.");
        Console.WriteLine($"PASS all {collected.Count} closed panes reclaimed.");
    }
}
