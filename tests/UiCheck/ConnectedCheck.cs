using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckConnectedView(MainWindow window, string data, string destination, MethodInfo create, WindowsCredentials vault)
    {
        var start = new ProcessStartInfo("python")
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "fixture.py"));
        string keyFile = Path.Combine(data, "fixture-identity");
        start.ArgumentList.Add(keyFile);
        using var server = Process.Start(start) ?? throw new Exception("Cannot start the isolated local fixture.");
        SessionPane? pane = null, otherActive = null;
        ServerProfile? savedProfile = null;
        void ClosePane(SessionPane session)
        {
            var tab = window.SessionTabs.Items.OfType<MainWindow.SessionTab>().Single(t => t.Pane == session && t.Detail == null);
            typeof(MainWindow).GetMethod("CloseSessionClicked", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [new Button { Tag = tab }, new RoutedEventArgs()]);
        }
        try
        {
            string? address = await server.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(6));
            if (address?.Split(' ') is not [var port, var fingerprint, var phrase])
                throw new Exception("Loopback fixture failed to start. Verify AsyncSSH and the Python path.");
            var source = Directory.CreateDirectory(Path.Combine(data, "sample-source")).FullName;
            var conn = Directory.CreateDirectory(Path.Combine(source, "conn")).FullName;
            File.WriteAllText(Path.Combine(conn, "sample_connect_config.json"), JsonSerializer.Serialize(new
            {
                id = "ui-fixture", name = "本机测试", conection_type = 100,
                host = "127.0.0.1", port = int.Parse(port), user_name = "demo"
            }));
            var fixtureStore = new WorkspaceStore(Path.Combine(data, "sample-workspace"));
            var initial = fixtureStore.Load();
            if (FinalShellImporter.Import(source, initial).Servers != 1) throw new Exception("Fixture import failed.");
            fixtureStore.Save(initial);
            var host = initial.Servers.Single();
            savedProfile = host;
            await CheckCopiedLogin(data, host, fingerprint, phrase);
            await CheckHostKeyDecisions(data, destination, host, fingerprint, phrase);
            await CheckRelay(host, phrase, fingerprint, data);
            var pins = new HostPins(data);
            pins.Verify(new(host.Host, host.Port, "ssh-ed25519", fingerprint), peer => peer.Fingerprint == fingerprint);
            pane = (SessionPane)create.Invoke(window, [host])!;
            var login = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = window.OwnedWindows.OfType<Window>().Single(w => w.Title == "SSH 登录");
                try
                {
                    var fields = (StackPanel)((ScrollViewer)dialog.Content).Content;
                    if (!fields.Children.OfType<TextBlock>().Any(t => t.Text.Contains("未迁移密码")) ||
                        fields.Children.OfType<CheckBox>().Single().IsChecked == true)
                        throw new Exception("First-login hint or remember option is wrong.");
                    fields.Children.OfType<CheckBox>().Single().IsChecked = true;
                    fields.Children.OfType<PasswordBox>().Single().Password = phrase;
                    var confirm = fields.Children.OfType<StackPanel>().SelectMany(p => p.Children.OfType<Button>()).Single(b => b.IsDefault);
                    confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, confirm));
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            await pane.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await login;
            if (pane.ActiveShell is null || !pane.QuickCommands.IsVisible || pane.FileArea.IsVisible)
                throw new Exception("Live connection did not default to the imported command panel.");
            for (int i = 0; i < 70 && (!window.Sidebar.Cpu.Text.EndsWith('%') || pane.FileGrid.Items.Count < 2); i++)
                await Task.Delay(100);
            if (window.Sidebar.Cpu.Text != "34%" || window.Sidebar.TaskList.Items.Count != 2 ||
                !window.Sidebar.Nic.Content.ToString()!.Contains("eth0") || window.Sidebar.Mounts.Items.Count != 2)
                throw new Exception($"Connected fixture: {pane.ConnectionLabel} CPU={window.Sidebar.Cpu.Text} processes={window.Sidebar.TaskList.Items.Count} NIC={window.Sidebar.Nic.Content} mounts={window.Sidebar.Mounts.Items.Count} hint={window.Sidebar.Hint.Text} {window.Sidebar.Hint.ToolTip} files={pane.FileStatus.Text}");
            var live = pane.ActiveShell;
            var draft = pane.QuickCommands.Preview.Text;
            var originalFiles = pane.FileGrid.ItemsSource;
            pane.QuickCommands.Preview.Text = "示例命令 {0} – draft";
            try
            {
                foreach (var code in new[] { "en", "zh-TW", "zh-CN" })
                {
                    Ui.SetLanguage(code);
                    await Task.Delay(120);
                    if (!ReferenceEquals(live, pane.ActiveShell) || pane.ActiveShell == null ||
                        !ReferenceEquals(originalFiles, pane.FileGrid.ItemsSource) ||
                        pane.QuickCommands.Preview.Text != "示例命令 {0} – draft" ||
                        await pane.TerminalWeb.ExecuteScriptAsync("document.documentElement.lang") != JsonSerializer.Serialize(code) ||
                        pane.ConnectionLabel != Ui.T("已连接") || !Equals(pane.FilesMode.Content, Ui.T("文件")))
                        throw new Exception($"Live language change failed: {code} {pane.ConnectionLabel} {pane.FilesMode.Content}");
                    if (code == "en") await CaptureSession(window, pane.TerminalWeb, Path.Combine(destination, "connected-en.png"));
                    if (code == "zh-CN") await CaptureSession(window, pane.TerminalWeb, Path.Combine(destination, "connected-zh.png"));
                }
            }
            finally { Ui.SetLanguage("zh-CN"); pane.QuickCommands.Preview.Text = draft; }
            Console.WriteLine("PASS live SSH language switch EN/TW/CN retained session, SFTP list and command draft, updated terminal language and state.");
            int oldCount = window.Sidebar.Traffic.Export().Length;
            var currentTab = window.SessionTabs.SelectedItem;
            window.SessionTabs.SelectedIndex = 0;
            window.SessionTabs.SelectedItem = currentTab;
            if (oldCount == 0 || window.Sidebar.Traffic.Export().Length < oldCount || window.Sidebar.Cpu.Text != "34%")
                throw new Exception("A tab switch lost the live monitoring history.");
            window.UpdateLayout();
            var quickRow = Visuals<FrameworkElement>(window.Sidebar.TaskList).First(element => element.Tag is ProcessInfo);
            var expectedProcess = (ProcessInfo)quickRow.Tag;
            var detailTime = Stopwatch.StartNew();
            quickRow.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            var detailTab = (MainWindow.SessionTab)window.SessionTabs.SelectedItem;
            window.UpdateLayout();
            if (detailTab.Detail?.Processes.Items.Count != 2 || detailTab.Detail.Processes.SelectedItem is not ProcessInfo chosen ||
                chosen.Id != expectedProcess.Id || chosen.StartTime != expectedProcess.StartTime)
                throw new Exception("One click did not display the current session's cached process and select the right PID.");
            Console.WriteLine($"PASS sidebar row click to populated process detail {detailTime.Elapsed.TotalMilliseconds:F1} ms with a 400 ms loopback probe delay.");
            Capture(window, Path.Combine(destination, "process-detail.png"));
            typeof(MainWindow).GetMethod("CloseTab", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [detailTab]);
            var terminal = pane.TerminalWeb;
            Task<string> Has(string text) => terminal.ExecuteScriptAsync(
                "Array.from({length:terminal.buffer.active.length},(_,i)=>terminal.buffer.active.getLine(i).translateToString(true)).join('\\n').includes('" + text + "')");
            if (await Has("连接主机成功") != "true" || await Has("demo@workspace") != "true")
                throw new Exception("Handshake status or actual shell text missing.");
            const string pressEnter = "terminal.textarea.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',code:'Enter',keyCode:13,which:13,bubbles:true,cancelable:true}))";
            await terminal.ExecuteScriptAsync("terminal.paste('fixture-enter');" + pressEnter);
            for (int i = 0; i < 50 && await Has("enter-received") != "true"; i++) await Task.Delay(50);
            if (await Has("enter-received") != "true") throw new Exception("Enter did not reach the connected shell.");
            pane.QuickCommands.Entries.SelectedIndex = 1;
            await Task.Delay(100);
            if (await Has("unexpected-input") == "true") throw new Exception("Selecting a command sent input.");
            pane.QuickCommands.RightTarget.SelectedIndex = 1;
            pane.QuickCommands.Preview.Text = "fixture-check";
            Click(pane.QuickCommands, "SendEdited");
            for (int i = 0; i < 30 && await Has("input-received") != "true"; i++) await Task.Delay(50);
            if (await Has("input-received") != "true") throw new Exception("Single active target required an extra confirmation.");
            otherActive = (SessionPane)create.Invoke(window, [host])!;
            await otherActive.ConnectAsync();
            if (otherActive.ActiveShell == null) throw new Exception("Cannot test a multi-target command.");
            await CheckTabSwitches(window, pane, otherActive);
            await CheckQuickSend(window, pane, otherActive);
            await CheckTerminalInterrupt(window, pane, otherActive);
            await CheckTabDrag(window, pane, otherActive);
            pane.QuickCommands.RightTarget.SelectedIndex = 1;
            pane.QuickCommands.Preview.Text = "cancel-this-input";
            pane.ShowCommands();
            Click(pane.QuickCommands, "SendEdited");
            var review = pane.PendingReview ?? throw new Exception("Missing broadcast review.");
            if (!review.Heading.Text.Contains("2 个 SSH 会话"))
                throw new Exception("Broadcast scope counted inactive tabs.");
            Press(review.Cancel);
            if (pane.PendingReview != null) throw new Exception("Failed to cancel review.");
            Console.WriteLine("PASS cancellation after returning the floating sessions.");
            var closeTarget = window.SessionTabs.Items.Cast<MainWindow.SessionTab>().Single(t => t.Pane == otherActive && t.Detail is null);
            window.SessionTabs.SelectedItem = closeTarget;
            otherActive.FocusTerminal();
            // Queue the chord in Chromium so the call can return before Alt+Q disposes that WebView.
            await otherActive.TerminalWeb.ExecuteScriptAsync("setTimeout(()=>terminal.textarea.dispatchEvent(new KeyboardEvent('keydown',{key:'q',code:'KeyQ',keyCode:81,which:81,altKey:true,bubbles:true,cancelable:true})),50);true");
            for (int i = 0; i < 40 && window.SessionTabs.Items.Contains(closeTarget); i++) await Task.Delay(25);
            if (window.SessionTabs.Items.Contains(closeTarget) || otherActive.ActiveShell != null || pane.ActiveShell == null)
                throw new Exception("Alt+Q did not close only the selected SSH session.");
            otherActive = null;
            if (!await TerminalOwnsInput(pane)) throw new Exception("Alt+Q did not focus the next SSH terminal.");
            Console.WriteLine("PASS closing the active tab restores native and browser input to the surviving terminal.");
            window.SessionTabs.SelectedItem = currentTab;
            pane.QuickCommands.RightTarget.SelectedIndex = 0;
            pane.QuickCommands.Preview.Text = "fixture-check";
            Click(pane.QuickCommands, "SendEdited");
            for (int i = 0; i < 30 && await Has("input-received") != "true"; i++) await Task.Delay(50);
            if (await Has("input-received") != "true") throw new Exception("Explicit editor send did not reach the local fixture.");
            if (await Has("unexpected-input") == "true") throw new Exception("Cancelled broadcast reached the server.");
            Console.WriteLine("PASS graph retention across tabs, correct broadcast scope, cancellation without sending and Alt+Q closing only its own SSH session.");
            Click(pane, "FilesMode");
            await Task.Delay(120);
            if (pane.FileGrid.Items.Count != 2 || !pane.FileToolbar.IsEnabled || pane.FileLoading.IsVisible)
                throw new Exception("The connected file list stayed empty or busy.");
            await CheckDirectoryTracking(pane, destination);
            pane.FileGrid.SelectedIndex = 0;
            pane.FileGrid.SelectAll();
            static void OpenFileMenu(SessionPane target) =>
                target.FileGrid.RaiseEvent((ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
                    BindingFlags.NonPublic | BindingFlags.Instance, null, [target.FileGrid, true, -1d, -1d], null)!);
            OpenFileMenu(pane);
            if (pane.FileGrid.SelectedItems.Count != 2 || !pane.DownloadRemote.IsEnabled || !pane.RemoveRemote.IsEnabled ||
                !pane.CutRemote.IsEnabled || !pane.MoveRemote.IsEnabled || pane.ExternalRemote.IsEnabled || pane.RenameRemote.IsEnabled || !pane.CopyRemotePath.IsEnabled || !pane.UploadRemote.IsEnabled)
                throw new Exception("File menu did not preserve the selected rows or adjust its actions.");
            pane.FileGrid.RaiseEvent((ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
                BindingFlags.NonPublic | BindingFlags.Instance, null, [pane.FileGrid, true, 10d, 7d], null)!);
            if (pane.FileGrid.SelectedItems.Count != 0 || pane.RemoveRemote.IsEnabled || !pane.NewRemoteFolder.IsEnabled)
                throw new Exception("The empty-area file menu kept an old target.");
            Console.WriteLine("PASS SFTP multi-selection and empty-space context menu enablement.");
            var terminalActions = pane.BuildTerminalMenu(false).Items.OfType<MenuItem>().ToArray();
            if (terminalActions.Length != 11 || terminalActions[0].IsEnabled || !terminalActions[1].IsEnabled ||
                !terminalActions[4].IsEnabled || !terminalActions[5].IsEnabled || terminalActions[9].IsEnabled || !((MenuItem)pane.BuildTerminalMenu(true).Items[0]).IsEnabled)
                throw new Exception("Terminal menu state mismatch.");
            Console.WriteLine("PASS eleven terminal menu entries, connected state, selection and copy.");
            var sample = pane.FileGrid.Items.Cast<SessionPane.FileRow>().Single(x=>x.Entry.Name=="sample.txt").Entry;
            pane.FileGrid.SelectedItem = pane.FileGrid.Items.Cast<SessionPane.FileRow>().Single(x => x.Entry == sample);
            OpenFileMenu(pane);
            pane.CutRemote.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,pane.CutRemote));
            pane.FileGrid.UnselectAll();
            pane.CutRemote.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,pane.CutRemote));
            OpenFileMenu(pane);
            if (!pane.PasteRemote.IsEnabled) throw new Exception("Empty cut lost the pending file move.");
            var root = RemoteFiles.Parent(sample.Path);
            var targetDir = RemoteFiles.Combine(root, "documents");
            await pane.MoveEntries([sample],targetDir,()=>false);
            if (pane.FileGrid.Items.Count != 2) throw new Exception("Move ignored cancellation.");
            await pane.MoveEntries([sample],targetDir,()=>true);
            if (pane.FileGrid.Items.Count != 1) throw new Exception("Move failed: "+pane.FileStatus.Text);
            OpenFileMenu(pane);
            if (pane.PasteRemote.IsEnabled) throw new Exception("Moved file stayed in the cut list.");
            await pane.MoveEntries([sample],targetDir,()=>true);
            if (!pane.FileStatus.Text.Contains("目标已存在")) throw new Exception("Missing conflict guard: "+pane.FileStatus.Text);
            await pane.MoveEntries([sample with { Path = RemoteFiles.Combine(targetDir,sample.Name) }], root,()=>true);
            if (pane.FileGrid.Items.Count != 2) throw new Exception("Move back failed: "+pane.FileStatus.Text);
            Console.WriteLine("PASS SFTP menu, cancelled move, directory move, collision, return and refresh.");
            await CaptureSession(window, terminal, Path.Combine(destination, "loopback-connected.png"));
            Click(window, "ToolsButton");
            await Task.Delay(140);
            if (window.ToolSessions.SelectedIndex < 0) throw new Exception("Missing SSH tool target.");
            Click(window, "RouteButton");
            if (!window.ToolMessage.Text.Contains("直连")) throw new Exception("Missing connection path.");
            for (int i = 0; i < 60 && !window.ToolMessage.Text.Contains("已到达目标"); i++) await Task.Delay(50);
            if (!window.ToolMessage.Text.Contains("已到达目标") || !window.ToolMessage.Text.Contains("ms"))
                throw new Exception("Local hop trace did not arrive at the fixture.");
            Click(window, "NetworkTool");
            // The restored tab may still be waiting for the next asynchronous network sample.
            for (int i = 0; i < 60 && (!window.NetworkDisplay.IsVisible || !window.ToolTraffic.Export().Any()); i++) await Task.Delay(100);
            if (!window.NetworkDisplay.IsVisible || !window.ToolTraffic.Export().Any())
                throw new Exception($"Network chart not ready. Visible={window.NetworkDisplay.IsVisible}, sidebar samples={window.Sidebar.Traffic.Export().Count()}.");
            Click(window, "SpeedTool");
            for (int i = 0; i < 80 && !window.SpeedTool.IsEnabled; i++) await Task.Delay(80);
            if (!window.ToolMessage.Text.Contains("MiB/s")) throw new Exception("Local download measurement failed. " + window.ToolMessage.Text);
            window.ToolsPopup.IsOpen = false;
            Console.WriteLine("PASS selected SSH session, configured route, live network charts, measured 1 MiB on loopback.");
            Click(window.Sidebar, "More");
            await Task.Delay(160);
            if (window.SessionTabs.SelectedItem is not MainWindow.SessionTab { Detail.ProcessesOnly: false } detail ||
                detail.Detail.Processes.Items.Count != 2) throw new Exception("System info did not open for the selected connection.");
            Console.WriteLine("PASS isolated end-to-end SSH login, WebView2 shell output, live CPU/NIC samples, explicit editor input, populated SFTP and system tab.");
            ClosePane(pane);
            pane = null;
            var reloaded = fixtureStore.Load();
            var repeated = FinalShellImporter.Import(source, reloaded);
            var same = reloaded.Servers.Single();
            if (repeated.Duplicates != 1 || repeated.Servers != 0 || same.Id != host.Id || vault.Read(same) != phrase)
                throw new Exception("Reimport failed to retain the saved local credential.");
            pane = (SessionPane)create.Invoke(window, [same])!;
            bool prompted = false;
            var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            watch.Tick += (_, _) =>
            {
                var loginWindow = window.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.Title == "SSH 登录" && w.IsVisible);
                if (loginWindow != null) { prompted = true; loginWindow.Close(); }
            };
            watch.Start();
            try { await pane.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
            finally { watch.Stop(); }
            if (prompted || pane.ActiveShell == null) throw new Exception("Reimport prompted again or failed SSH authentication.");
            for (int i = 0; i < 120 && (pane.FileGrid.Items.Count == 0 || !pane.FileToolbar.IsEnabled); i++) await Task.Delay(50);
            pane.FileGrid.SelectedIndex = 0;
            OpenFileMenu(pane);
            pane.CutRemote.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,pane.CutRemote));
            OpenFileMenu(pane);
            if (!pane.PasteRemote.IsEnabled) throw new Exception("No pending cut before disconnect.");
            var originalShell = pane.ActiveShell;
            await pane.TerminalWeb.ExecuteScriptAsync("terminal.paste('fixture-disconnect');" + pressEnter);
            for (int i = 0; i < 50 && pane.ActiveShell != null; i++) await Task.Delay(50);
            if (pane.ActiveShell != null) throw new Exception("Local fixture did not disconnect.");
            for (int i = 0; i < 40 && await pane.TerminalWeb.ExecuteScriptAsync("canReconnect") != "true"; i++) await Task.Delay(30);
            await pane.TerminalWeb.ExecuteScriptAsync(pressEnter);
            for (int i = 0; i < 120 && pane.ActiveShell == null; i++) await Task.Delay(50);
            if (pane.ActiveShell == null || pane.ActiveShell == originalShell) throw new Exception("Disconnected Enter did not reconnect.");
            for (int i = 0; i < 120 && (pane.FileGrid.Items.Count == 0 || !pane.FileToolbar.IsEnabled); i++) await Task.Delay(50);
            OpenFileMenu(pane);
            if (!pane.FileToolbar.IsEnabled || pane.PasteRemote.IsEnabled) throw new Exception("SFTP reconnect retained a stale cut.");
            Console.WriteLine("PASS SFTP cut preserved on empty selection, removed on move and cleared on reconnect.");
            Console.WriteLine("PASS live Enter reaches the loopback PTY and disconnected Enter opens a fresh authenticated session.");
            Console.WriteLine("PASS repeat FinalShell folder import followed by SSH login using the previously saved workbench credential, without another prompt.");
            await CheckManagedKeyWorkspace(data, destination, keyFile, host.Port, fingerprint, phrase);
            await CheckImportedKeyTabs(data, destination, create, keyFile, host.Port, fingerprint);
            if (Environment.GetEnvironmentVariable("APEXSHELL_TEST_XRAY") is { Length: > 0 } executable)
                await CheckVlessAsync(data, keyFile, host.Port, fingerprint, executable);
        }
        finally
        {
            if (otherActive is not null) ClosePane(otherActive);
            if (pane is not null) ClosePane(pane);
            if (savedProfile is not null) vault.Forget(savedProfile);
            server.StandardInput.Close();
            try { await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) when (!server.HasExited)
            {
                server.Kill(entireProcessTree: true);
                await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
            File.Delete(keyFile);
            File.Delete(Path.ChangeExtension(keyFile, ".locked"));
            File.Delete(Path.ChangeExtension(keyFile, ".pub"));
        }
    }
}
