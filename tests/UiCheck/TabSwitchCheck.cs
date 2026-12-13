using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckTabSwitches(MainWindow window, SessionPane first, SessionPane second)
    {
        var tabs = new[] { first, second }.Select(p => window.SessionTabs.Items.Cast<MainWindow.SessionTab>()
            .Single(t => t.Detail == null && t.Pane == p)).ToArray();
        var shells = tabs.Select(t => t.Pane.ActiveShell).ToArray();
        var layoutTimes = new List<double>();
        var frameTimes = new List<double>();
        int sizes = 0, warmupSizes = 0;
        var browsers = tabs.Select(t => t.Pane.TerminalWeb.CoreWebView2).ToArray();
        TaskCompletionSource? frame = null;
        int expected = -1;
        void Received(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            using var envelope = JsonDocument.Parse(args.WebMessageAsJson);
            if (!envelope.RootElement.TryGetProperty("type", out var type)) return;
            if (type.GetString() == "resize") sizes++;
            if (type.GetString() == "testPaint" && envelope.RootElement.GetProperty("n").GetInt32() == expected) frame?.TrySetResult();
        }
        foreach (var web in browsers) web.WebMessageReceived += Received;
        try
        {
            for (int i = 0; i < 22; i++)
            {
                var target = tabs[i % 2];
                expected = i;
                frame = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var watch = Stopwatch.StartNew();
                window.SessionTabs.SelectedItem = target;
                window.UpdateLayout();
                double layout = watch.Elapsed.TotalMilliseconds;
                await browsers[i % 2].ExecuteScriptAsync($"requestAnimationFrame(() => chrome.webview.postMessage({{type:'testPaint',n:{i}}}));");
                await frame.Task.WaitAsync(TimeSpan.FromSeconds(3));
                if (i == 1) warmupSizes = sizes;
                if (i >= 2) { layoutTimes.Add(layout); frameTimes.Add(watch.Elapsed.TotalMilliseconds); }
                if (!ReferenceEquals(target.Pane.ActiveShell, shells[i % 2]) || !target.Pane.IsVisible || tabs[1 - i % 2].Pane.IsVisible)
                    throw new Exception("A switch lost a live SSH shell or showed a different tab.");
            }
        }
        finally { foreach (var web in browsers) web.WebMessageReceived -= Received; }
        if (sizes != warmupSizes) throw new Exception("An unchanged viewport emitted a resize while switching.");
        Console.WriteLine($"PASS 20 live SSH tab switches after 2 warmups; WPF selection and layout median {layoutTimes.Order().Skip(9).Take(2).Average():F1} ms, p95 {layoutTimes.Order().ElementAt(18):F1} ms; browser frame acknowledgement median {frameTimes.Order().Skip(9).Take(2).Average():F1} ms, p95 {frameTimes.Order().ElementAt(18):F1} ms; resize messages across 22 switches {sizes}.");
        await CheckViewportResize(window, second);
        await CheckBusyTabs(window, tabs);
        await CheckOutputBackpressure(first);
    }

    private static async Task CheckOutputBackpressure(SessionPane pane)
    {
        if (pane.IsVisible) throw new Exception("Expected a background PTY for the burst check.");
        var web = pane.TerminalWeb;
        // Hold actual xterm writes. The browser can receive messages, but the host
        // must stop sending until the parser callbacks run.
        await web.ExecuteScriptAsync("""
            (() => {
                const write = terminal.write;
                const held = [];
                const probe = window.burstProbe = { count: 0, bytes: 0, release() {
                    terminal.write = write;
                    delete window.burstProbe;
                    for (const [data, callback] of held) write.call(terminal, data, callback);
                }};
                terminal.write = function(data, callback) {
                    if (!(data instanceof Uint8Array)) return write.call(this, data, callback);
                    held.push([data, callback]);
                    probe.count++;
                    probe.bytes += data.length;
                };
            })()
            """);
        int[] held;
        try
        {
            pane.ActiveShell!.Send("fixture-burst\r");
            const string full = "burstProbe.count >= 8 || burstProbe.bytes > 104 * 1024";
            for (int i = 0; i < 100 && await web.ExecuteScriptAsync(full) != "true"; i++) await Task.Delay(30);
            if (await web.ExecuteScriptAsync(full) != "true") throw new Exception("Burst never filled the output window.");
            await Task.Delay(180);
            held = JsonSerializer.Deserialize<int[]>(await web.ExecuteScriptAsync("[burstProbe.count,burstProbe.bytes]"))!;
            if (held[0] > 8 || held[1] > 128 * 1024)
                throw new Exception($"Unacknowledged output exceeded its window: {held[0]} chunks, {held[1]} bytes.");
        }
        finally { await web.ExecuteScriptAsync("window.burstProbe?.release()"); }
        const string finished = "terminal.buffer.active.getLine(terminal.buffer.active.baseY + terminal.buffer.active.cursorY - 1)?.translateToString(true).includes('burst-finished')";
        for (int i = 0; i < 300 && await web.ExecuteScriptAsync(finished) != "true"; i++) await Task.Delay(40);
        if (await web.ExecuteScriptAsync("""
            (() => {
                const b = terminal.buffer.active;
                let next = 0;
                for (let row = 0; row < b.length; row++) {
                    const text = b.getLine(row).translateToString(true);
                    if (text === "burst-finished") return next === 1024;
                    if (!text.startsWith("burst-")) continue;
                    if (text !== "burst-" + String(next++).padStart(4, "0") + " 中文 ✓") return false;
                }
                return false;
            })()
            """) != "true") throw new Exception("Background burst did not resume with all UTF-8 lines in order.");
        Console.WriteLine($"PASS hidden PTY stalled at {held[0]} chunks / {held[1]} bytes and resumed with all 1024 UTF-8 markers in order.");
    }

    private static Task<string> TerminalHas(SessionPane pane, string marker) => pane.TerminalWeb.ExecuteScriptAsync(
        "Array.from({length:terminal.buffer.active.length},(_,i)=>terminal.buffer.active.getLine(i).translateToString(true)).join('\\n').includes(" + JsonSerializer.Serialize(marker) + ")");

    private static async Task CheckViewportResize(MainWindow window, SessionPane pane)
    {
        double width = window.Width;
        const string grid = "terminal.cols+'x'+terminal.rows";
        string before = await pane.TerminalWeb.ExecuteScriptAsync(grid);
        try
        {
            window.Width = width - 84;
            window.UpdateLayout();
            for (int i = 0; i < 70 && await pane.TerminalWeb.ExecuteScriptAsync(grid) == before; i++) await Task.Delay(20);
            string current = await pane.TerminalWeb.ExecuteScriptAsync(grid);
            if (current == before) throw new Exception("The browser ignored a real window resize.");
            string marker = "pty-size=" + JsonSerializer.Deserialize<string>(current) + ";";
            for (int i = 0; i < 12; i++)
            {
                pane.ActiveShell!.Send("fixture-size\r");
                await Task.Delay(50);
                if (await TerminalHas(pane, marker) == "true") return;
            }
            throw new Exception("The remote PTY did not receive the actual browser grid.");
        }
        finally { window.Width = width; window.UpdateLayout(); }
    }

    private static async Task CheckBusyTabs(MainWindow window, MainWindow.SessionTab[] tabs)
    {
        Click(window, "FolderManager");
        var manager = window.OwnedWindows.Cast<Window>().Single(w => w.IsVisible && w.Title == "连接管理器");
        try
        {
            foreach (var tab in tabs) tab.Pane.ActiveShell!.Send("fixture-stream\r");
            var times = new List<double>();
            for (int i = 0; i < 16; i++)
            {
                var watch = Stopwatch.StartNew();
                window.SessionTabs.SelectedItem = tabs[i % 2];
                window.UpdateLayout();
                times.Add(watch.Elapsed.TotalMilliseconds);
                await Task.Delay(25);
            }
            foreach (var tab in tabs)
            {
                for (int i = 0; i < 80 && await TerminalHas(tab.Pane, "stream-finished") != "true"; i++) await Task.Delay(25);
                var raw = await tab.Pane.TerminalWeb.ExecuteScriptAsync("Array.from({length:terminal.buffer.active.length},(_,i)=>terminal.buffer.active.getLine(i).translateToString(true)).join('\\n')");
                string output = JsonSerializer.Deserialize<string>(raw)!;
                int offset = 0;
                for (int i = 0; i < 240; i++)
                {
                    int cursor = output.IndexOf($"workbench-output-{i:000}", offset, StringComparison.Ordinal);
                    if (cursor < 0) throw new Exception("Background terminal output was lost or reordered.");
                    offset = cursor + 1;
                }
            }
            Console.WriteLine($"PASS 16 switches with manager visible and both loopback PTYs streaming 240 ordered lines each; WPF selection and layout median {times.Order().Skip(7).Take(2).Average():F1} ms, max {times.Max():F1} ms; real size change reached the remote PTY.");
        }
        finally { manager.Close(); }
    }

    private static async Task CheckQuickSend(MainWindow window, SessionPane pane, SessionPane other)
    {
        window.SessionTabs.SelectedItem = window.SessionTabs.Items.OfType<MainWindow.SessionTab>().Single(t => t.Detail == null && t.Pane == pane);
        var commands = pane.QuickCommands;
        var library = (LocalTools)typeof(SessionPane).GetField("tools", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(pane)!;
        var original = library.SetSnippet(new SavedCommand("选中命令测试", "fixture-left", GroupId: library.SelectedGroup));
        pane.ShowCommands();
        commands.Preview.Clear();
        commands.LeftTarget.SelectedIndex = 1;
        commands.RightTarget.SelectedIndex = 0;
        commands.Entries.SelectedItem = original;
        commands.Entries.ScrollIntoView(original);
        window.UpdateLayout();
        if (!string.IsNullOrEmpty(commands.Preview.Text)) throw new Exception("Selection filled an empty editor.");
        var row = (ListBoxItem)commands.Entries.ItemContainerGenerator.ContainerFromItem(original);
        var name = Visuals<Button>(row).Single(b => b.Name == "CommandName");
        commands.Entries.SelectedIndex = -1;
        Press(name);
        var secondDown = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(secondDown, 2);
        name.RaiseEvent(secondDown);
        for (int i = 0; i < 50 && await TerminalHas(pane, "left-received") != "true"; i++) await Task.Delay(30);
        if (!secondDown.Handled || commands.Preview.Text.Length != 0 || await TerminalHas(pane, "left-received") != "true" ||
            await TerminalHas(other, "left-received") == "true") throw new Exception("Command name did not send to its own session.");
        commands.Preview.Text = "fixture-right";
        commands.LeftTarget.SelectedIndex = 0;
        var buttonCommand = library.SetSnippet(new SavedCommand("发送按钮测试", "fixture-button", GroupId: library.SelectedGroup));
        commands.Entries.SelectedItem = buttonCommand;
        Click(commands, "SendSelected");
        for (int i = 0; i < 50 && await TerminalHas(pane, "button-received") != "true"; i++) await Task.Delay(30);
        if (commands.Preview.Text != "fixture-right" || await TerminalHas(pane, "button-received") != "true" ||
            await TerminalHas(pane, "right-received") == "true" || await TerminalHas(other, "button-received") == "true")
            throw new Exception("Left send overwrote the draft or sent to the wrong target.");
        Click(commands, "SendEdited");
        for (int i = 0; i < 50 && await TerminalHas(pane, "right-received") != "true"; i++) await Task.Delay(30);
        if (await TerminalHas(pane, "right-received") != "true" || await TerminalHas(other, "right-received") == "true" ||
            library.Snippets.Single(x => x.Id == original.Id).Text != "fixture-left")
            throw new Exception("Right send used the saved command or changed a different session.");
        Console.WriteLine("PASS single click on the command name reaches only the current live SSH session, including with All selected; double-click is suppressed, selection preserves the empty or edited draft, left and right buttons send distinct content.");
    }
}
