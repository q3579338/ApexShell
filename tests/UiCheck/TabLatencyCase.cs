using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static int CheckReleaseLatency(string destination)
    {
        var scratch = Directory.CreateTempSubdirectory("apex-tab-latency-");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ApexShell;component/Theme.xaml") });
        using var vault = PortableVault.Create(scratch.FullName, Guid.NewGuid().ToString("N"));
        var store = new WorkspaceStore(scratch.FullName, vault);
        var tools = new LocalTools(scratch.FullName, vault);
        for (int i = 0; i < 43; i++) tools.AddGroup($"分组 {i + 1}");
        for (int i = 0; i < 20; i++) tools.SetSnippet(new SavedCommand($"命令 {i + 1}", "fixture-check", GroupId: tools.SelectedGroup));
        var start = new ProcessStartInfo("python") { CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "fixture.py"));
        var scenario = Environment.GetEnvironmentVariable("APEXSHELL_TAB_CAPACITY");
        bool capacity = scenario is "1" or "windows" or "fanout" or "pressure" or "restore" or "filesync" or "insights" or "soak";
        if (!capacity)
        {
            start.ArgumentList.Add("--delay");
            start.ArgumentList.Add("75");
        }
        using var fixture = Process.Start(start) ?? throw new IOException("Could not start the loopback SSH fixture.");
        int status = 1;
        app.Dispatcher.InvokeAsync(async () =>
        {
            MainWindow? window = null;
            try
            {
                var endpoint = await fixture.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
                if (endpoint?.Split(' ') is not [var port, var fingerprint, var secret]) throw new IOException("Fixture did not open.");
                var profile = JsonSerializer.Deserialize<ServerProfile>(JsonSerializer.Serialize(new { Id = Guid.NewGuid(), Name = "延迟测试",
                    Host = "127.0.0.1", Port = int.Parse(port), Username = "demo", Encoding = "utf-8" }))!;
                store.Save(new Workspace { Servers = [profile] });
                new HostPins(scratch.FullName, vault).Verify(new(profile.Host, profile.Port, "ssh-ed25519", fingerprint), _ => true);
                PortableCredentials.Create(scratch.FullName, vault).Save(profile, secret);
                window = new MainWindow(store) { Width = 1240, Height = 790, ShowInTaskbar = false, ShowActivated = false };
                window.Show();
                var create = typeof(MainWindow).GetMethod("CreateSession", BindingFlags.Instance | BindingFlags.NonPublic)!;
                if (capacity)
                {
                    if (scenario == "restore")
                    {
                        await CheckWorkSessionRestore(window, profile, store);
                        window = null;
                    }
                    else if (scenario == "filesync") await CheckFileSync(window, profile, scratch.FullName, vault, destination);
                    else if (scenario == "insights") await CheckSessionInsights(window, profile, destination);
                    else if (scenario == "soak")
                    {
                        var first = window;
                        window = null;
                        await CheckSoak(first, profile, fixture);
                    }
                    else if (scenario == "pressure")
                    {
                        var first = window;
                        window = null;
                        await CheckPressure(first, profile, fixture);
                    }
                    else if (scenario == "fanout")
                    {
                        var first = window;
                        window = null;
                        await CheckFanout(first, profile, fixture, destination);
                    }
                    else if (scenario == "windows")
                    {
                        await CheckMultipleWindows(window, profile, store);
                        window = null;
                    }
                    else await CheckTabCapacity(window, profile, create);
                    status = 0;
                    return;
                }
                var panes = new List<SessionPane>();
                for (int i = 0; i < 2; i++)
                {
                    var pane = (SessionPane)create.Invoke(window, [profile])!;
                    await pane.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(16));
                    if (pane.ActiveShell == null) throw new IOException("SSH fixture login failed: " + pane.ConnectionLabel);
                    panes.Add(pane);
                }
                bool hideSidebar = Environment.GetEnvironmentVariable("APEXSHELL_LATENCY_HIDE_SIDEBAR") == "1";
                if (hideSidebar) typeof(MainWindow).GetMethod("ToggleSidebar", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
                var tabs = (ListBox)window.FindName("SessionTabs");
                var folder = (Button)window.FindName("FolderManager");
                folder.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, folder));
                await Task.Delay(1100);
                var shellIds = panes.Select(p => p.ActiveShell).ToArray();
                int sizes = 0, sequence = 0;
                TaskCompletionSource? drawn = null;
                void BrowserMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
                {
                    using var data = JsonDocument.Parse(e.WebMessageAsJson);
                    if (!data.RootElement.TryGetProperty("type", out var type)) return;
                    if (type.GetString() == "resize") sizes++;
                    if (type.GetString() == "latency-test" && data.RootElement.GetProperty("i").GetInt32() == sequence) drawn?.TrySetResult();
                }
                foreach (var pane in panes) pane.TerminalWeb.CoreWebView2.WebMessageReceived += BrowserMessage;
                var ui = new List<double>();
                var frames = new List<double>();
                try
                {
                    for (int i = 0; i < 14; i++)
                    {
                        var pane = panes[i % 2];
                        sequence = i;
                        drawn = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        var watch = Stopwatch.StartNew();
                        tabs.SelectedIndex = i % 2;
                        window.UpdateLayout();
                        double selected = watch.Elapsed.TotalMilliseconds;
                        await pane.TerminalWeb.ExecuteScriptAsync($"requestAnimationFrame(() => chrome.webview.postMessage({{type:'latency-test',i:{i}}}));");
                        await drawn.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        if (i >= 2) { ui.Add(selected); frames.Add(watch.Elapsed.TotalMilliseconds); }
                        if (!ReferenceEquals(pane.ActiveShell, shellIds[i % 2]) || !pane.IsVisible || panes[1 - i % 2].IsVisible)
                            throw new InvalidOperationException("Wrong active terminal after selection.");
                        await Task.Delay(25);
                    }
                }
                finally { foreach (var pane in panes) pane.TerminalWeb.CoreWebView2.WebMessageReceived -= BrowserMessage; }
                static double Median(List<double> values) => values.Order().Skip((values.Count - 1) / 2).Take(values.Count % 2 == 0 ? 2 : 1).Average();
                Console.WriteLine($"PASS ApexShell {typeof(MainWindow).Assembly.GetName().Version}, simulated 75 ms per direction on both loopback SSH connections, manager visible, monitor {(hideSidebar ? "hidden" : "visible")}, 43 groups and 20 commands.");
                Console.WriteLine($"12 measured switches after 2 warmups; selection and layout median {Median(ui):F1} ms, max {ui.Max():F1} ms. Browser frame acknowledgement median {Median(frames):F1} ms, max {frames.Max():F1} ms. Resize notifications across 14 switches {sizes}.");
                Console.WriteLine("Selection/layout ms: " + string.Join(", ", ui.Select(v => v.ToString("F1"))));
                Console.WriteLine("Browser frame ms: " + string.Join(", ", frames.Select(v => v.ToString("F1"))));
                status = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally
            {
                if (window != null)
                {
                    foreach (var tab in window.SessionTabs.Items.Cast<object>().ToArray())
                        typeof(MainWindow).GetMethod("CloseTab", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [tab]);
                    window.Close();
                }
                fixture.StandardInput.Close();
                app.Shutdown();
            }
        });
        app.Run();
        try { scratch.Delete(true); } catch (IOException) { }
        return status;
    }
}
