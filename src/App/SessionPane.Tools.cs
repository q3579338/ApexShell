using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class SessionPane
{
    internal static string ExecChannelDisabledMessage => Ui.T("此连接已关闭 Exec Channel，资源监控不可用。");
    private MonitorWindow? monitor;
    private int historyIndex = -1;
    private string historyDraft = "";
    private bool navigatingHistory;
    private bool altDownAlone;
    private bool atPrompt;
    private bool hookInstalled;
    private string? pendingDirectory;
    private string? lastTerminalDirectory;
    private bool pendingFromUser;
    private static readonly string[] Commands = ["cd", "ls", "pwd", "cat", "head", "tail", "less", "mkdir", "date", "df", "du",
        "free", "uptime", "systemctl", "journalctl", "find", "grep", "git", "clear", "exit", "whoami", "uname", "history", "echo", "printf"];

    private static object TerminalStrings() => new
    {
        interrupt = Ui.T("已发送 Ctrl+C"), eof = Ui.T("已发送 Ctrl+D"),
        interruptHint = Ui.T("已发送 Ctrl+C。若仍在等待新密码，按 Ctrl+U 清空，再按 Ctrl+D 结束输入。"),
        terminal = Ui.T("SSH 交互终端"), lang = Ui.Language
    };

    private void ApplyAppearance()
    {
        var style = tools.Appearance;
        string[] colors = ["#FFFFFF", "#FAF6EB", "#13243A", "#111418", "#0E1011"];
        TerminalFrame.Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter()
            .ConvertFromString(colors[Math.Clamp(style.Theme, 0, colors.Length - 1)])!;
        string? image = null;
        try { image = LocalTools.Background(style.Image); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetFileStatus(ex.Message); }
        var p = tools.Preferences;
        Post(new { type = "appearance", font = style.Font, size = style.Size, theme = style.Theme, opacity = style.Opacity, image,
            canReconnect = CanReconnect, bindings = ShortcutBindings.Map(p), strings = TerminalStrings(),
            preferences = new { p.CursorBlink, p.Scrollback, p.CopyOnSelect, p.RightClick, p.MiddleClick, p.ClipboardKeys, p.DoubleCtrl, p.AltHistory } });
        UpdateInputHint();
    }

    private void UpdateInputHint()
    {
        var options = tools.Preferences;
        var hints = new List<string>();
        if (options.DoubleCtrl) hints.Add(Ui.T("连按两次 Ctrl 切换"));
        if (options.AltHistory && ActualWidth >= 711) hints.Add(Ui.T("Alt 历史"));
        hints.Add(ActualWidth >= 711 ? Ui.T("Tab 补全路径或命令") : Ui.T("Tab 补全"));
        if (ActualWidth >= 711) hints.Add(Ui.T("Esc 收起命令栏"));
        string joined = string.Join(Ui.Language == "en" ? ", " : "，", hints);
        InputHint.Text = ActualWidth < 460 ? Ui.T("命令输入") : Ui.F($"命令输入（{joined}）");
    }

    private void SettingsClicked(object sender, RoutedEventArgs e) => Dialogs.Appearance(Window.GetWindow(this), tools);

    private void MonitorClicked(object sender, RoutedEventArgs e) => OpenMonitor(false);
    private void OpenMonitor(bool processes, ProcessInfo? focus = null)
    {
        if (shell is null || connection is not { IsCancellationRequested: false } active) return;
        var host = Window.GetWindow(this);
        if (!server.EnableExecChannel)
        {
            if (host is not null)
                MessageBox.Show(host, ExecChannelDisabledMessage, Ui.T("资源监控"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if ((host as MainWindow ?? (host as DetachedTabWindow)?.WorkspaceWindow) is MainWindow main)
        {
            main.OpenDetails(this, processes, () => new MonitorPanel(server.Name, shell, active.Token) { ProcessesOnly = processes }, focus);
            return;
        }
        if (monitor is not null) { monitor.Activate(); if (focus != null) ((MonitorPanel)monitor.Content).FocusProcess(focus); return; }
        monitor = new MonitorWindow(server.Name, shell, active.Token) { Owner = Window.GetWindow(this) };
        monitor.Closed += (_, _) => monitor = null;
        monitor.Show();
        if (focus != null) ((MonitorPanel)monitor.Content).FocusProcess(focus);
    }

    private void ToggleCommandBar(object sender, RoutedEventArgs e)
    {
        if (CommandBar.Visibility == Visibility.Visible) HideCommand(); else FocusCommand();
    }

    private void HideCommand()
    {
        CommandBar.Visibility = Visibility.Collapsed;
        CommandToggle.Visibility = Visibility.Visible;
        FocusTerminal();
    }

    internal void FocusTerminal()
    {
        if (closed || !TerminalWeb.IsVisible || TerminalWeb.CoreWebView2 is null) return;
        TerminalWeb.Focus();
        Post(new { type = "focus" });
    }

    private void InterruptClicked(object sender, RoutedEventArgs e) => InterruptTerminal(true);

    private void InterruptTerminal(bool restoreFocus) => SendControl('\u0003', restoreFocus);

    private async void SendControl(char control, bool restoreFocus)
    {
        if (ActiveShell is not { } active) return;
        CancelModifierTap();
        atPrompt = false;
        if (active.Transferring) { active.CancelTransfer(); return; }
        var written = active.SendControlAsync(control);
        if (restoreFocus) FocusTerminal();
        // Let the native WebView accelerator handler return before calling back into Chromium.
        await Task.Yield();
        try { await written; }
        catch (OperationCanceledException) { if (ActiveShell == active) ShowInputRejected(); return; }
        if (ActiveShell == active) Post(new { type = "controlWritten", interrupt = control == '\u0003' });
    }

    internal bool TryInterrupt(Key key, ModifierKeys modifiers, bool repeat, object? source = null)
    {
        if (key != Key.C || modifiers != ModifierKeys.Control || ActiveShell == null) return false;
        // The command list may still have WPF focus after a mouse click. Leave Ctrl+C in
        // text editors, searches and the SFTP grid alone, including in split sessions.
        if (CommandInput.IsKeyboardFocusWithin && CommandInput.Text.Length != 0) return false;
        if (source != TerminalWeb && !TerminalFrame.IsKeyboardFocusWithin && !QuickCommands.Entries.IsKeyboardFocusWithin &&
            !QuickCommands.Groups.IsKeyboardFocusWithin && !QuickCommands.SendSelected.IsKeyboardFocusWithin &&
            !QuickCommands.SendEdited.IsKeyboardFocusWithin) return false;
        if (!repeat) InterruptTerminal(source != TerminalWeb && !TerminalWeb.IsKeyboardFocusWithin);
        return true;
    }

    private void SessionKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        if (TryInterrupt(key, Keyboard.Modifiers, e.IsRepeat, e.OriginalSource)) e.Handled = true;
    }

    private void FocusCommand()
    {
        CommandBar.Visibility = Visibility.Visible;
        CommandToggle.Visibility = Visibility.Collapsed;
        CommandInput.Focus();
    }

    private void CopyTerminal(object sender, RoutedEventArgs e)
    {
        if (CommandInput.SelectionLength > 0) CommandInput.Copy();
        else Post(new { type = "copy" });
    }

    private void PasteDraft(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Clipboard.ContainsText()) return;
            FocusCommand();
            CommandInput.Paste();
        }
        catch (System.Runtime.InteropServices.ExternalException) { MessageBox.Show(Window.GetWindow(this), Ui.T("剪贴板正忙，请重试。")); }
    }

    private string lastSearch = "";
    private void FindTerminal(object sender, RoutedEventArgs e)
    {
        if (Dialogs.AskText(Window.GetWindow(this), Ui.T("在终端中查找"), Ui.T("查找内容"), lastSearch) is not { } text) return;
        Post(new { type = "find", data = lastSearch = text });
    }
    private void ScrollBottom(object sender, RoutedEventArgs e) => Post(new { type = "bottom" });

    internal bool CanReconnect => !closed && !connecting && !connected;
    internal bool CanDisconnect => !closed && (connected || connecting) && connection is { IsCancellationRequested: false };

    internal bool IsTerminalShortcutTarget(string action, object? source)
    {
        if (action == "reconnect" && !CanReconnect) return false;
        if (TerminalWeb.IsKeyboardFocusWithin || source == TerminalWeb) return true;
        if (action == "reconnect" && IsVisible && !TerminalWeb.IsVisible)
            return source == this || source == Window.GetWindow(this) || source == ReconnectButton || source == TerminalFrame;
        return false;
    }

    internal ContextMenu BuildTerminalMenu(bool selected)
    {
        var menu = new ContextMenu { PlacementTarget = TerminalWeb, Placement = PlacementMode.MousePoint };
        void Add(string label, Action click, bool enabled = true, string? shortcut = null)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            if (shortcut != null)
                item.InputGestureText = ShortcutBindings.Get(ShortcutBindings.All.Single(x=>x.Id==shortcut), tools.Preferences.Shortcuts).Label;
            item.Click += (_,_) => click();
            menu.Items.Add(item);
        }
        Add(Ui.T("复制"), () => RunTerminalShortcut("copy"), selected, "copy");
        Add(Ui.T("粘贴"), () => RunTerminalShortcut("paste"), connected, "paste");
        Add(Ui.T("全选"), () => Post(new { type = "selectAll" }));
        Add(Ui.T("查找…"), () => RunTerminalShortcut("find"), true, "find");
        menu.Items.Add(new Separator());
        var target = ActiveShell;
        void Control(string header, string keys, char value, string help)
        {
            var item = new MenuItem { Header = header, InputGestureText = keys, IsEnabled = target != null, ToolTip = help };
            item.Click += (_, _) => { if (target != null && target == ActiveShell) SendControl(value, true); };
            menu.Items.Add(item);
        }
        Control(Ui.T("中断命令"), "Ctrl+C", '\u0003', Ui.T("发送中断字符。前台程序可以忽略中断。"));
        Control(Ui.T("结束输入 (EOF)"), "Ctrl+D", '\u0004', Ui.T("仅在需要结束输入时使用。在空的 Shell 提示符处可能退出会话。"));
        menu.Items.Add(new Separator());
        Add(Ui.T("命令输入"), FocusCommand);
        Add(Ui.T("滚动到底部"), () => Post(new { type = "bottom" }));
        Add(Ui.T("清屏"), () => Post(new { type = "clearView" }));
        menu.Items.Add(new Separator());
        Add(Ui.T("重新连接"), () => RunTerminalShortcut("reconnect"), CanReconnect, "reconnect");
        Add(Ui.T("选项…"), () => SettingsClicked(this, new RoutedEventArgs()));
        return menu;
    }

    private void ShowTerminalMenu(bool selected) => BuildTerminalMenu(selected).IsOpen = true;

    internal bool RunTerminalShortcut(string action)
    {
        switch (action)
        {
            case "copy": Post(new { type = "copy" }); break;
            case "paste":
                try { if (connected && Clipboard.ContainsText()) Post(new { type = "paste", data = Clipboard.GetText() }); }
                catch (System.Runtime.InteropServices.ExternalException) { SetConnectionTip(() => Ui.T("剪贴板正忙，请重试。")); }
                break;
            case "find": FindTerminal(this, new RoutedEventArgs()); break;
            case "reconnect" when CanReconnect: _ = ConnectAsync(); break;
            default: return false;
        }
        return true;
    }

    internal CommandReview? PendingReview => ReviewHost.Child as CommandReview;

    private void SendLibraryCommand(string text, bool append, bool all)
    {
        if (ActiveShell is not { } origin || string.IsNullOrWhiteSpace(text) ||
            text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) return;
        if (PendingReview != null) return;
        // Snapshot identities before any modal UI. Reconnected shells must never inherit a send.
        IEnumerable<MainWindow.CommandTarget> candidates =
            all && CommandSessions != null ? CommandSessions() : [new(this, 1, 1, false)];
        var targets = candidates.DistinctBy(t => t.Pane).Where(t => t.Pane.ActiveShell != null)
            .Select(t => (t.Pane, Shell: t.Pane.ActiveShell!, t.WindowNumber, t.Tab, t.Other)).ToArray();
        if (targets.Length == 0 || !targets.Any(t => t.Shell == origin)) return;
        if (CommandParameters.Resolve(Window.GetWindow(this), text, append, targets.Length > 1) is not { } expanded) return;
        text = expanded;
        string outgoing = text.ReplaceLineEndings("\r");
        if (append && !outgoing.EndsWith('\r')) outgoing += "\r";
        if (targets.Length > 1)
        {
            string[] Labels(bool other) => targets.Where(t => t.Other == other).Select(t =>
            {
                var server = t.Pane.Profile;
                string tab = t.Tab > 0 ? t.Tab.ToString() : Ui.F($"分离标签 {-t.Tab}");
                return $"{Ui.F($"窗口 {t.WindowNumber}")} · {tab}    {server.Name}    {server.Username}@{server.Endpoint}";
            }).ToArray();
            if (!QuickCommands.IsVisible || ActiveShell != origin) return;
            var review = new CommandReview(Labels(false), Labels(true), text, outgoing.EndsWith('\r'), Dispatch);
            review.Dismissed += () =>
            {
                ReviewHost.Child = null;
                QuickCommands.IsEnabled = true;
            };
            QuickCommands.IsEnabled = false;
            ReviewHost.Child = review;
        }
        else Dispatch(false, false);

        void Dispatch(bool includeOthers, bool compare)
        {
            if (ActiveShell != origin) return;
            int queued = 0, skipped = 0;
            var batch = compare ? new EchoBatch() : null;
            foreach (var target in targets)
            {
                if (target.Other && !includeOthers) continue;
                bool same = target.Pane.ActiveShell == target.Shell;
                bool sent = same && target.Shell.TrySend(outgoing);
                // Replies must return to this dispatcher before being posted to xterm.
                if (sent && batch != null) target.Pane.MarkEcho(batch.Id, text);
                else if (sent) target.Pane.FinishEcho();
                batch?.Rows.Add(new(new(target.Pane), target.Pane.Profile.Name, target.WindowNumber, target.Tab, sent));
                if (!sent)
                {
                    skipped++;
                    continue;
                }
                target.Pane.atPrompt = false;
                queued++;
            }
            if (targets.Length > 1)
                ShowSendStatus(skipped == 0 ? Ui.F($"已加入 {queued} 个会话的发送队列")
                    : Ui.F($"已排队 {queued} 个，未发送 {skipped} 个（连接已变更或队列已满）"));
            else if (skipped != 0) ShowInputRejected();
            if (batch != null && CompareBatch != null) CompareBatch(batch);
            else FocusTerminal();
        }
    }

    private void ShowSendStatus(string message) => Post(new { type = "sendStatus", message });

    private void ShowInputRejected() => ShowSendStatus(shell?.Transferring == true ? Ui.T("ZMODEM 传输中，暂时无法输入。") : Ui.T("输入过长、队列已满或连接已断开，本次输入未发送。"));

    private static void ShowMenu(Button anchor, ContextMenu menu)
    {
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ToolsClicked(object sender, RoutedEventArgs e)
    {
        var anchor = (Button)sender;
        ShowMenu(anchor, anchor.ContextMenu);
    }

    private void ExecuteCommand(object sender, RoutedEventArgs e)
    {
        if (ActiveShell is not { } active || string.IsNullOrWhiteSpace(CommandInput.Text)) return;
        string command = CommandInput.Text;
        if (command.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) return;
        if (CommandParameters.Resolve(Window.GetWindow(this), command, AppendCr.IsChecked == true, false) is not { } expanded ||
            ActiveShell != active || string.IsNullOrWhiteSpace(expanded)) return;
        var outgoing = expanded.ReplaceLineEndings("\r");
        FinishEcho();
        if (!active.TrySend(outgoing + (AppendCr.IsChecked == true && !outgoing.EndsWith('\r') ? "\r" : "")))
        {
            ShowInputRejected();
            return;
        }
        atPrompt = false;
        if (ReferenceEquals(command, expanded) && !outgoing.Contains('\r') && AppendCr.IsChecked == true) ChangeTools(() => tools.Remember(command));
        AppendCr.IsChecked = true;
        historyIndex = -1;
        CommandInput.Clear();
        FocusTerminal();
    }

    private void ChangeTools(Action change)
    {
        try { change(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            string message = ex.Message;
            SetFileStatus(() => Ui.F($"无法保存本机命令设置。{message}"));
        }
    }

    private void InsertCommand(string text)
    {
        CommandInput.Text = text;
        CommandInput.Focus();
        CommandInput.CaretIndex = text.Length;
    }

    private bool ctrlDownAlone;
    private long? lastCtrlRelease;

    private void CommandFocusLost(object sender, KeyboardFocusChangedEventArgs e)
    {
        CancelModifierTap();
    }

    private void CommandKeyUp(object sender, KeyEventArgs e)
    {
        var released = e.Key == Key.System ? e.SystemKey : e.Key;
        if (altDownAlone && released is Key.LeftAlt or Key.RightAlt)
        {
            altDownAlone = false;
            e.Handled = true;
            HistoryClicked(HistoryButton, e);
            return;
        }
        if (!ctrlDownAlone || e.Key is not (Key.LeftCtrl or Key.RightCtrl)) return;
        ctrlDownAlone = false;
        long now = Environment.TickCount64;
        if (lastCtrlRelease is long previous && now - previous < 420)
        {
            lastCtrlRelease = null;
            e.Handled = true;
            FocusTerminal();
        }
        else lastCtrlRelease = now;
    }

    private void CommandKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!e.IsRepeat) altDownAlone = tools.Preferences.AltHistory && key is (Key.LeftAlt or Key.RightAlt)
            && (Keyboard.Modifiers & ~ModifierKeys.Alt) == 0;
        if (tools.Preferences.DoubleCtrl && e.Key is (Key.LeftCtrl or Key.RightCtrl))
        {
            if (!e.IsRepeat) ctrlDownAlone = (Keyboard.Modifiers & ~ModifierKeys.Control) == 0;
            return;
        }
        ctrlDownAlone = false;
        lastCtrlRelease = null;
        if (altDownAlone) { e.Handled = true; return; }
        if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        if (e.Key == Key.Enter) ExecuteCommand(sender, e);
        else if (e.Key == Key.Escape) { historyIndex = -1; HideCommand(); }
        else if (e.Key is Key.Up or Key.Down && CommandInput.LineCount <= 1 && Keyboard.Modifiers == ModifierKeys.None)
            BrowseHistory(e.Key == Key.Up);
        else if (e.Key == Key.Tab && CommandInput.LineCount <= 1 && Keyboard.Modifiers == ModifierKeys.None) CompleteCommand();
        else return;
        e.Handled = true;
    }

    private void CancelModifierTap()
    {
        altDownAlone = ctrlDownAlone = false;
        lastCtrlRelease = null;
    }

    internal void BrowseHistory(bool older)
    {
        if (historyIndex == -1 && (!older || tools.History.Count == 0)) return;
        if (historyIndex == -1) historyDraft = CommandInput.Text;
        historyIndex = Math.Clamp(historyIndex + (older ? 1 : -1), -1, tools.History.Count - 1);
        navigatingHistory = true;
        try { InsertCommand(historyIndex < 0 ? historyDraft : tools.History[historyIndex]); }
        finally { navigatingHistory = false; }
        if (historyIndex == -1) historyDraft = "";
    }

    private void CompleteCommand()
    {
        string prefix = CommandInput.Text;
        var matches = tools.History.Concat(tools.Snippets.Where(item => !item.Text.Any(char.IsControl)).Select(item => item.Text)).Concat(Commands)
            .Where(item => item.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        int space = prefix.LastIndexOf(' ');
        if (space >= 0)
        {
            var names = DirectoryRows.Where(row => row.Name.StartsWith(prefix[(space + 1)..], StringComparison.Ordinal))
                .Where(row => !row.Name.Any(char.IsControl))
                .Select(row => prefix[..(space + 1)] + ShellQuote(row.Name + (row.Entry.Directory ? "/" : "")));
            matches = matches.Concat(names);
        }
        var choices = matches.Distinct().Take(25).ToArray();
        if (choices.Length == 1) { InsertCommand(choices[0]); return; }
        var menu = new ContextMenu { PlacementTarget = CommandInput, Placement = PlacementMode.Top };
        foreach (var match in choices) AddChoice(menu, match, () => InsertCommand(match));
        if (choices.Length == 0) menu.Items.Add(new MenuItem { Header = Ui.T("没有匹配的命令"), IsEnabled = false });
        menu.IsOpen = true;
    }

    private static MenuItem AddChoice(ItemsControl parent, string label, Action action)
    {
        var item = new MenuItem { Header = new TextBlock { Text = label, MaxWidth = 460, TextTrimming = TextTrimming.CharacterEllipsis } };
        item.Click += (_, _) => action();
        parent.Items.Add(item);
        return item;
    }

    private void HistoryClicked(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { MaxHeight = 440 };
        AddChoice(menu, tools.RecordHistory ? Ui.T("暂停记录命令栏历史") : Ui.T("开启命令栏历史"), () => ChangeTools(tools.ToggleHistory));
        AddChoice(menu, Ui.T("清空命令栏历史"), () => ChangeTools(tools.ClearHistory));
        menu.Items.Add(new Separator());
        foreach (string command in tools.History) AddChoice(menu, command, () => InsertCommand(command));
        ShowMenu((Button)sender, menu);
    }

    private void SnippetsClicked(object sender, RoutedEventArgs e) => ShowCommands();

    internal void ShowCommands()
    {
        SetFilesVisible(true);
        FileArea.Visibility = Visibility.Collapsed;
        QuickCommands.Visibility = Visibility.Visible;
        QuickCommands.Bind(tools, command =>
        {
            FocusCommand();
            AppendCr.IsChecked = command.AppendReturn;
            InsertCommand(command.Text);
        }, SendLibraryCommand);
        QuickCommands.SetConnected(connected);
        MainCommands.Tag = "active";
        FilesMode.Tag = null;
    }

    private void FilesModeClicked(object sender, RoutedEventArgs e)
    {
        SetFilesVisible(true);
        QuickCommands.Visibility = Visibility.Collapsed;
        FileArea.Visibility = Visibility.Visible;
        MainCommands.Tag = null;
        FilesMode.Tag = "active";
    }

    private const string InstallHook = """
         _sw_report_dir() { printf '\033]7;file://ssh-workbench.local%s\007' "$PWD"; }; if [ -n "$BASH_VERSION" ]; then case "$PROMPT_COMMAND" in *_sw_report_dir*) ;; *) PROMPT_COMMAND="_sw_report_dir; $PROMPT_COMMAND" ;; esac; elif [ -n "$ZSH_VERSION" ]; then autoload -Uz add-zsh-hook && add-zsh-hook precmd _sw_report_dir; else echo 'Path sync requires bash or zsh'; fi
        """;

    private void FollowChanged(object sender, RoutedEventArgs e)
    {
        if (FollowPath.IsChecked != true || shell is null) { pendingDirectory = null; return; }
        AutoPath.IsChecked = true;
        if (!shell.TrySend((hookInstalled ? " _sw_report_dir" : InstallHook) + "\r"))
        {
            FollowPath.IsChecked = false;
            ShowInputRejected();
            return;
        }
        hookInstalled = true;
        SetFileStatus(() => Ui.T("等待 Bash 或 Zsh 返回当前路径…"));
    }

    private void AutoPathChanged(object sender, RoutedEventArgs e)
    {
        if (AutoPath.IsChecked == true)
        {
            pendingDirectory = lastTerminalDirectory;
            pendingFromUser = false;
            ApplyPendingDirectory();
        }
        else
        {
            FollowPath.IsChecked = false;
            if (!pendingFromUser) pendingDirectory = null;
            SetFileStatus(() => Ui.T("独立浏览，文件面板不再跟随终端。"));
        }
    }

    private void ReceiveDirectory(string path, bool inferred = false)
    {
        if (!connected || path.Length >= 8192 || path.Any(char.IsControl) ||
            !(path.StartsWith('/') || path == "~" || path.StartsWith("~/",StringComparison.Ordinal))) return;
        if (SkipRestoredLoginDirectory(path)) return;
        if (!inferred && FollowPath.IsChecked == true) atPrompt = true;
        if (inferred && (hookInstalled && FollowPath.IsChecked == true || lastTerminalDirectory == path)) return;
        lastTerminalDirectory = path;
        if (AutoPath.IsChecked != true && FollowPath.IsChecked != true) return;
        pendingDirectory = path;
        pendingFromUser = false;
        ApplyPendingDirectory();
    }

    private string ResolveDirectory(string path, RemoteFiles remote)
    {
        if (path == "~") path = remote.Home;
        else if (path.StartsWith("~/",StringComparison.Ordinal)) path = RemoteFiles.Combine(remote.Home,path[2..]);
        else if (!path.StartsWith('/')) path = RemoteFiles.Combine(currentPath,path);
        var parts = new List<string>();
        foreach (var item in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (item == ".") continue;
            if (item == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else parts.Add(item);
        }
        return "/" + string.Join('/',parts);
    }

    private void ApplyPendingDirectory()
    {
        if (pendingDirectory is not { } path || files is null || fileAction is not null || closed) return;
        bool manual = pendingFromUser;
        pendingDirectory = null;
        pendingFromUser = false;
        path = ResolveDirectory(path,files);
        if (path != currentPath) _ = NavigateAsync(path,fromUser:manual);
    }

    private static string ShellQuote(string path) => "'" + path.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private void SyncTerminalDirectory(string path)
    {
        if (FollowPath.IsChecked != true || shell is null || path.Any(char.IsControl)) return;
        if (!atPrompt) { SetFileStatus(() => Ui.T("终端忙碌，文件面板已独立切换目录。")); return; }
        if (shell.TrySend(" cd -- " + ShellQuote(path) + "\r")) atPrompt = false;
        else ShowInputRejected();
    }
}
