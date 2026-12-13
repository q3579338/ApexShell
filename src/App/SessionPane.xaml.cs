using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Renci.SshNet.Common;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class SessionPane : UserControl
{
    private static Task<CoreWebView2Environment>? browserEnvironment;
    private ServerProfile server;
    private readonly SshTransport transport;
    private readonly ISshCredentials credentials;
    private readonly string localDirectory;
    private readonly LocalTools tools;
    private readonly Func<Guid, ServerProfile?> resolveHost;
    private SshRoute? route;
    private TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? terminalInitialization;
    private bool terminalConfigured;
    private TerminalSize size = TerminalSize.Default;
    private TerminalSession? shell;
    private CancellationTokenSource? connection;
    private string? activeSecret;
    private bool closed;
    private bool connecting;
    private bool connected;
    private string terminalStage = "初始化";
    private string? connectionKey;
    private Func<string>? connectionTip;
    private Func<string>? terminalText;

    internal ServerProfile Profile => server;
    internal TerminalSession? ActiveShell => connected && !closed ? shell : null;
    internal bool NeedsInitialLayout => connecting && terminalInitialization?.IsCompleted != true;
    internal void ShowMonitor(bool processes = false, ProcessInfo? focus = null) => OpenMonitor(processes, focus);
    internal Func<IEnumerable<MainWindow.CommandTarget>>? CommandSessions { get; set; }
    internal Func<Window, ServerProfile, bool, ServerProfile?>? ResolveKeyFile { get; set; }

    internal bool HasPendingTransfers => !closed && (shell?.Transferring == true || transfers.Rows.Any(row => row.State is TransferState.Waiting or TransferState.Running or TransferState.Cancelling));
    internal Brush TabIndicator => connecting && !connected ? Brushes.DarkOrange :
        (Brush)FindResource(connected ? "SuccessBrush" : "DisconnectedBrush");
    public Brush StatusBrush => connected ? Brushes.LimeGreen : connecting ? Brushes.DarkOrange : Brushes.Tomato;
    public string ConnectionLabel => ConnectionState.Text;
    public event EventHandler? StatusChanged;

    public SessionPane(ServerProfile server, SshTransport transport, ISshCredentials credentials, string localDirectory, Func<Guid, ServerProfile?> resolveHost, LocalTools tools)
    {
        this.tools = tools;
        this.resolveHost = resolveHost;
        this.server = server;
        this.transport = transport;
        this.credentials = credentials;
        this.localDirectory = localDirectory;
        InitializeComponent();
        QuickCommands.IsVisibleChanged += (_, _) => { if (!QuickCommands.IsVisible) PendingReview?.Dismiss(); };
        // Preview shortcuts handled by the parent (e.g. Alt+Enter) still cancel a pending Alt tap.
        CommandInput.AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Handled && (e.Key == Key.System ? e.SystemKey : e.Key) is not (Key.LeftAlt or Key.RightAlt)) CancelModifierTap();
        }), true);
        CommandInput.TextChanged += (_, _) =>
        {
            if (navigatingHistory) return;
            historyIndex = -1;
            historyDraft = "";
        };
        filePaneHeight = tools.BottomHeight;
        FilePaneRow.Height = new GridLength(filePaneHeight);
        transfers = new TransferQueue(localDirectory, server, tools.Vault);
        transfers.Changed += UpdateQueue;
        transfers.Uploaded += () => { if (!closed && files is not null && fileAction is null) _ = NavigateAsync(currentPath, () => Ui.T("传输队列已更新")); };
        tools.AppearanceChanged += ApplyAppearance;
        ServerAddress.Text = $"{server.Username}@{server.Endpoint}";
        if (tools.Groups.Count > 0) ShowCommands();
        Ui.Changed += RefreshLanguage;
    }

    private void RefreshLanguage()
    {
        if (closed) return;
        if (connectionKey != null) ConnectionState.Text = Ui.T(connectionKey);
        if (connectionTip != null) ConnectionState.ToolTip = connectionTip();
        if (terminalText != null) TerminalMessage.Text = terminalText();
        if (fileStatusText != null) FileStatus.Text = fileStatusText();
        UpdateCredentialLabel();
        UpdatePanelHint();
        UpdateQueueLabel();
        foreach (var row in transfers.Rows) row.RefreshLabels();
        foreach (var row in DirectoryRows) row.RefreshLanguage();
        UpdateInputHint();
        if (ready.Task.IsCompletedSuccessfully) Post(new { type = "language", strings = TerminalStrings() });
        // SetState also closes monitors and resets directory tracking on disconnect.
        // Only the label and the parent window's status bar need to be refreshed here.
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetConnectionTip(Func<string> text)
    {
        connectionTip = text;
        ConnectionState.ToolTip = text();
    }

    private void SetTerminalText(Func<string> text)
    {
        terminalText = text;
        TerminalMessage.Text = text();
    }

    private async Task<SshRoute?> PrepareRouteAsync(Window owner, CancellationToken token, bool prompt)
    {
        if (server.Route is not { } settings) return null;
        if (settings.Kind == RouteKind.Vless)
        {
            string path = XrayProxy.ResolveExecutable(tools.Preferences.XrayPath);
            return await XrayProxy.StartAsync(path, settings, server.Id, token, tools.Vault);
        }
        if (settings.Kind == RouteKind.Jump || (settings.Kind != RouteKind.Socks4 && settings.User.Length > 0))
        {
            await WaitForPromptAsync(token);
            owner = Window.GetWindow(this) ?? throw new OperationCanceledException();
        }
        if (settings.Kind != RouteKind.Jump)
        {
            if (settings.Kind == RouteKind.Socks4 || settings.User.Length == 0) return null;
            var password = Dialogs.AskProxyPassword(owner, settings) ?? throw new OperationCanceledException();
            return new SshRoute(password);
        }
        var jump = settings.JumpId is Guid id ? resolveHost(id) : null;
        if (jump is null) throw new ArgumentException(Ui.T("跳板机已移除，请编辑此连接的网络设置。"));
        if (ResolveKeyFile != null) jump = ResolveKeyFile(owner, jump, false) ?? throw new OperationCanceledException();
        var login = GetLogin(owner, jump, prompt);
        if (login is null) throw new OperationCanceledException();
        var result = await transport.OpenJumpAsync(server, jump, login.Secret, (peer, previous) => ApproveFingerprint(peer, previous, token), token);
        if (login.Remember)
        {
            try { credentials.Save(jump, login.Secret); }
            catch (Exception ex) when (ex is Win32Exception or ArgumentException or IOException or UnauthorizedAccessException) { SetConnectionTip(() => Ui.T("跳板机凭据未能保存。")); }
        }
        else if (prompt)
        {
            try { credentials.Forget(jump); }
            catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException) { SetConnectionTip(() => Ui.T("原跳板机凭据未能移除。")); }
        }
        return result;
    }

    private void ReleaseRoute()
    {
        var previous = route;
        route = null;
        if (previous is not null) _ = Task.Run(previous.Dispose);
    }

    private Dialogs.Credentials? GetLogin(Window owner, ServerProfile profile, bool prompt)
    {
        if (profile.Authentication == AuthenticationKind.PrivateKey && profile.ManagedKeyId.HasValue) return new("", false);
        if (!prompt)
        {
            try { if (credentials.Read(profile) is { } saved) return new(saved, false); }
            catch (Win32Exception) { /* Local login is still available when the vault is unavailable. */ }
            if (profile.Authentication == AuthenticationKind.PrivateKey && !SshKeyFile.RequiresPassphrase(profile.KeyPath))
                return new("", false);
        }
        return Dialogs.AskCredentials(owner, profile, tools.Vault != null);
    }

    private void SetState(string text, bool isConnected = false)
    {
        connected = isConnected;
        if (!isConnected) PendingReview?.Dismiss();
        QuickCommands.SetConnected(isConnected);
        SessionIdentity.Visibility = isConnected || ActualWidth < 560 ? Visibility.Collapsed : Visibility.Visible;
        InterruptButton.IsEnabled = SendButton.IsEnabled = MonitorItem.IsEnabled = FollowPath.IsEnabled = isConnected;
        if (!isConnected)
        {
            FollowPath.IsChecked = false;
            atPrompt = false;
            hookInstalled = false;
            pendingDirectory = lastTerminalDirectory = null;
            pendingFromUser = false;
            monitor?.Close();
        }
        connectionKey = text;
        ConnectionState.Text = Ui.T(text);
        SessionDot.Fill = StatusBrush;
        ReconnectButton.IsEnabled = CanReconnect;
        Post(new { type = "connection", canReconnect = CanReconnect });
        ReconnectButton.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        ConnectionState.Foreground = StatusBrush;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateCredentialLabel() =>
        CredentialButton.Content = server.Authentication == AuthenticationKind.PrivateKey ? Ui.T("输入私钥口令") : Ui.T("更换凭据");

    public async Task ConnectAsync(bool prompt = false)
    {
        if (closed || connecting || connected) return;
        CredentialButton.Visibility = KeyFileButton.Visibility = Visibility.Collapsed;
        UpdateCredentialLabel();
        var owner = Window.GetWindow(this);
        if (owner is null) return;
        if (resolveHost(server.Id) is { } saved && saved.Protocol == server.Protocol &&
            saved.Host.Equals(server.Host, StringComparison.OrdinalIgnoreCase) && saved.Port == server.Port && saved.Username == server.Username)
            server = server with { Route = saved.Route, Forwards = saved.Forwards, RequiresProxy = saved.RequiresProxy, EnableExecChannel = saved.EnableExecChannel };

        Dialogs.Credentials? login;
        try
        {
            if (ResolveKeyFile != null)
            {
                var updated = ResolveKeyFile(owner, server, false);
                if (updated is null) { SetState("等待选择私钥"); return; }
                server = updated;
            }
            login = GetLogin(owner, server, prompt);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetState("等待连接");
            var message = error.Message;
            ShowTerminalError(() => message);
            if (server.Authentication == AuthenticationKind.PrivateKey) KeyFileButton.Visibility = Visibility.Visible;
            return;
        }
        if (login is null)
        {
            SetState("等待连接");
            SetTerminalText(() => Ui.T("点「重新连接」继续登录。"));
            if (prompt) CredentialButton.Visibility = Visibility.Visible;
            return;
        }
        connecting = true;
        var previous = connection;
        connection = new CancellationTokenSource();
        previous?.Dispose();
        var token = connection.Token;
        SetState("连接中");
        SetTerminalText(() => Ui.T("正在验证服务器并打开连接…"));
        try
        {
            try { await InitializeTerminalAsync().WaitAsync(TimeSpan.FromSeconds(18), token); }
            catch (TimeoutException) { throw new IOException(Ui.F($"终端初始化超时（{Ui.T(terminalStage)}）。")); }
            Post(new { type = "reset" });
            Post(new { type = "line", data = Ui.T("连接主机...") });
            TerminalWeb.Visibility = Visibility.Visible;
            TerminalMessage.Visibility = Visibility.Collapsed;
            route = await PrepareRouteAsync(owner, token, prompt);
            token.ThrowIfCancellationRequested();
            var initialSize = size;
            var session = await transport.OpenTerminalAsync(server, login.Secret, (peer, previous) => ApproveFingerprint(peer, previous, token), initialSize, token, route: route);
            if (closed || token.IsCancellationRequested)
            {
                session.Dispose();
                return;
            }
            shell = session;
            if (size != initialSize) session.Resize(size);
            activeSecret = login.Secret;
            if (login.Remember)
            {
                try { credentials.Save(server, login.Secret); }
                catch (Exception error) when (error is Win32Exception or ArgumentException or IOException or UnauthorizedAccessException)
                {
                    MessageBox.Show(owner, Ui.F($"SSH 已连接。保存本次登录凭据时出错。\n{error.Message}"), Ui.T("保存凭据"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            else if (prompt)
            {
                try { credentials.Forget(server); }
                catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException) { SetConnectionTip(() => Ui.T("原有的登录凭据未能移除。")); }
            }
            Post(new { type = "line", data = Ui.T("连接主机成功") });
            TerminalWeb.Visibility = Visibility.Visible;
            TerminalMessage.Visibility = Visibility.Collapsed;
            SetState("已连接", true);
            RefreshLayout();
            FocusTerminal();
            _ = ReceiveTerminalAsync(session, token);
            _ = OpenFilesAsync(token);
        }
        catch (Exception) when (closed || token.IsCancellationRequested) { }
        catch (OperationCanceledException) { if (!closed) ShowTerminalError(() => Ui.T("连接已取消。")); }
        catch (HostPinException error) when (!closed)
        {
            var message = error.Message;
            ShowTerminalError(() => message);
        }
        catch (SshAuthenticationException) when (!closed)
        {
            bool jumpFailed = server.Route?.Kind == RouteKind.Jump && route is null;
            ShowTerminalError(() => jumpFailed
                ? Ui.T("跳板机登录失败。点「更换凭据」重新输入目标机和跳板机的登录信息。") : Ui.T("SSH 登录失败。请核对用户名、密码或私钥。"));
            CredentialButton.Visibility = server.ManagedKeyId.HasValue && server.Route?.Kind != RouteKind.Jump ? Visibility.Collapsed : Visibility.Visible;
            if (server.Authentication == AuthenticationKind.PrivateKey) KeyFileButton.Visibility = Visibility.Visible;
        }
        catch (Exception error) when (!closed)
        {
            string message = error.Message;
            ShowTerminalError(() => Ui.F($"无法打开会话。{message}"));
        }
        finally
        {
            connecting = false;
            if (!connected) ReleaseRoute();
            if (!closed && !connected)
            {
                activeSecret = null;
                SetState(token.IsCancellationRequested ? "连接已断开" : "未连接");
            }
        }
    }

    private async Task WaitForPromptAsync(CancellationToken token)
    {
        while (!closed && System.Windows.Interop.ComponentDispatcher.IsThreadModal)
            await Task.Delay(60, token);
        token.ThrowIfCancellationRequested();
        if (closed) throw new OperationCanceledException();
    }

    private HostKeyDecision ApproveFingerprint(HostIdentity identity, string? previous, CancellationToken token)
    {
        // SSH.NET calls on its transport thread. Never nest warnings from concurrent handshakes.
        HostKeyDecision Review()
        {
            if (closed || token.IsCancellationRequested || Window.GetWindow(this) is not { } owner)
                return HostKeyDecision.Cancel;
            return Dialogs.ConfirmHostKey(owner, identity, previous, token);
        }
        if (Dispatcher.CheckAccess())
            return System.Windows.Interop.ComponentDispatcher.IsThreadModal ? HostKeyDecision.Cancel : Review();
        return Dispatcher.InvokeAsync(async () =>
        {
            try { await WaitForPromptAsync(token); }
            catch (OperationCanceledException) { return HostKeyDecision.Cancel; }
            return Review();
        }).Task.Unwrap().GetAwaiter().GetResult();
    }

    private async void ReconnectClicked(object sender, RoutedEventArgs e) => await ConnectAsync();
    private async void CredentialClicked(object sender, RoutedEventArgs e) => await ConnectAsync(prompt: true);

    private async void ChooseDifferentKey(object sender, RoutedEventArgs e)
    {
        if (!CanReconnect || Window.GetWindow(this) is not { } owner || ResolveKeyFile?.Invoke(owner, server, true) is not { } chosen) return;
        server = chosen;
        await ConnectAsync();
    }

    private Task InitializeTerminalAsync()
    {
        // Reuse a still-running initialization, but let an explicitly reconnected tab retry
        // a failed page load without registering any host/WebView handlers twice.
        if (terminalInitialization is { IsFaulted: true } or { IsCanceled: true })
        {
            ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            terminalInitialization = null;
        }
        return terminalInitialization ??= terminalConfigured ? LoadTerminalPageAsync() : ConfigureBrowserAsync();
    }

    private async Task LoadTerminalPageAsync()
    {
        terminalStage = "打开本机终端页";
        WakeRenderer();
        TerminalWeb.CoreWebView2.Navigate(TerminalResources.Url);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(13));
    }

    private async Task ConfigureBrowserAsync()
    {
        TerminalWeb.Visibility = Visibility.Visible;
        try
        {
            string browserData = tools.Vault == null ? Path.Combine(localDirectory, "terminal-cache")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ApexShell", "WebView2", PortableWorkspace.DirectoryId(localDirectory));
            terminalStage = "创建 WebView2 环境";
            browserEnvironment ??= CoreWebView2Environment.CreateAsync(userDataFolder: browserData,
                options: new CoreWebView2EnvironmentOptions
                {
                    // xterm uses the DOM renderer. Avoid a GPU surface per WebView and let WebView2
                    // reuse same-site renderers. The process limit is a hint, not a hard cap.
                    AdditionalBrowserArguments = "--disable-background-networking --disable-sync --no-first-run" +
                        " --renderer-process-limit=8 --js-flags=--optimize-for-size --disable-gpu",
                    AllowSingleSignOnUsingOSPrimaryAccount = false
                });
            var environment = await browserEnvironment;
            terminalStage = "启动 WebView2 控件";
            await TerminalWeb.EnsureCoreWebView2Async(environment);
            if (closed) return;
            TerminalWeb.DefaultBackgroundColor = System.Drawing.Color.FromArgb(14, 16, 17);
            TerminalWeb.AllowExternalDrop = false;
            var browser = TerminalWeb.CoreWebView2;
            IsVisibleChanged += TerminalVisibilityChanged;
            browser.Settings.AreDevToolsEnabled = false;
            browser.Settings.AreDefaultContextMenusEnabled = false;
            browser.Settings.AreBrowserAcceleratorKeysEnabled = false;
            browser.Settings.AreDefaultScriptDialogsEnabled = false;
            browser.Settings.IsStatusBarEnabled = false;
            browser.Settings.IsZoomControlEnabled = false;
            browser.Settings.IsPasswordAutosaveEnabled = false;
            browser.Settings.IsGeneralAutofillEnabled = false;
            browser.NavigationStarting += (_, args) => args.Cancel = !args.Uri.Equals(TerminalResources.Url, StringComparison.OrdinalIgnoreCase);
            browser.FrameNavigationStarting += (_, args) => args.Cancel = true;
            browser.NewWindowRequested += (_, args) => args.Handled = true;
            browser.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            browser.DownloadStarting += (_, args) => args.Cancel = true;
            TerminalResources.Attach(browser);
            browser.WebMessageReceived += TerminalMessageReceived;
            browser.NavigationCompleted += (_, args) =>
            {
                terminalStage = "载入终端资源";
                if (!args.IsSuccess) ready.TrySetException(new IOException(Ui.T("终端页面加载失败。")));
            };
            terminalConfigured = true;
            await LoadTerminalPageAsync();
        }
        catch
        {
            if (browserEnvironment is { IsFaulted: true } or { IsCanceled: true }) browserEnvironment = null;
            throw;
        }
    }

    private void TerminalMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (closed || !args.Source.Equals(TerminalResources.Url, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            using var json = JsonDocument.Parse(args.WebMessageAsJson);
            var body = json.RootElement;
            if (!body.TryGetProperty("type", out var type)) return;
            switch (type.GetString())
            {
                case "outputAck":
                    if (body.TryGetProperty("sequence", out var sequence) && sequence.TryGetInt64(out var consumed))
                        terminalOutput?.Acknowledge(consumed);
                    break;
                case "ready":
                    ApplyAppearance();
                    ready.TrySetResult();
                    break;
                case "interrupt":
                    InterruptTerminal(false);
                    break;
                case "command":
                    FocusCommand();
                    break;
                case "history":
                    FocusCommand();
                    HistoryClicked(HistoryButton, new RoutedEventArgs());
                    break;
                case "shortcut":
                    if (body.TryGetProperty("action", out var action) && action.GetString() is { } id && !RunTerminalShortcut(id))
                    {
                        var host = Window.GetWindow(this);
                        (host as MainWindow ?? (host as DetachedTabWindow)?.WorkspaceWindow)?.RunWindowShortcut(id, this);
                    }
                    break;
                case "promptPath":
                    if (body.TryGetProperty("path", out var reported) && reported.GetString() is { } dir &&
                        body.TryGetProperty("user", out var user) && user.GetString() is { } login)
                    {
                        if (login == server.Username) ReceiveDirectory(dir,true);
                        else if (login == "root" && dir.StartsWith('~')) ReceiveDirectory("/root" + dir[1..],true);
                        else if (dir.StartsWith('/')) ReceiveDirectory(dir,true);
                    }
                    break;
                case "cwd":
                    if (body.TryGetProperty("data", out var cwd) && cwd.GetString() is { } path) ReceiveDirectory(path);
                    break;
                case "inputTooLong":
                    ShowInputRejected();
                    break;
                case "input":
                    atPrompt = false;
                    if (body.TryGetProperty("data", out var field) && field.GetString() is { } text)
                    {
                        if (text is "\u0003" or "\u0004") SendControl(text[0], false);
                        else if (shell != null && !shell.TrySend(text)) ShowInputRejected();
                    }
                    break;
                case "resize":
                    var measured = new TerminalSize(Number("cols", 2, 1000), Number("rows", 2, 1000), Number("width", 0, 10000), Number("height", 0, 10000));
                    if (size == measured) break;
                    size = measured;
                    TerminalDimensions.Text = $"{size.Columns} × {size.Rows}  ·  {server.Encoding.ToUpperInvariant()}";
                    shell?.Resize(size);
                    break;
                case "copy":
                    if (body.TryGetProperty("data", out var copy) && copy.GetString() is { Length: > 0 and <= 1000000 } selection)
                        Clipboard.SetText(selection);
                    break;
                case "terminalMenu":
                    ShowTerminalMenu(body.TryGetProperty("selected",out var selectedText) && selectedText.ValueKind == System.Text.Json.JsonValueKind.True);
                    break;
                case "draftPaste":
                    PasteDraft(this, new RoutedEventArgs());
                    break;
                case "paste":
                    RunTerminalShortcut("paste");
                    break;
            }
            uint Number(string name, uint min, uint max) =>
                body.TryGetProperty(name, out var property) && property.TryGetUInt32(out var value) ? Math.Clamp(value, min, max) : min;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or IOException or System.Runtime.InteropServices.ExternalException)
        {
            SetConnectionTip(() => Ui.T("终端操作暂时无法完成。"));
        }
    }

    private void Post(object message)
    {
        if (!closed && TerminalWeb.CoreWebView2 is { } browser)
        {
            WakeRenderer();
            browser.PostWebMessageAsJson(JsonSerializer.Serialize(message));
        }
    }

    public void RefreshLayout()
    {
        if (ready.Task.IsCompletedSuccessfully && IsVisible) Post(new { type = "fit" });
    }

    private async Task ReceiveTerminalAsync(TerminalSession session, CancellationToken token)
    {
        var output = terminalOutput = new TerminalOutputWindow();
        try
        {
            await session.ReadAsync(bytes => SendTerminalOutputAsync(output, bytes, token), token, TransferDialogs(session, token));
            if (!closed && !token.IsCancellationRequested && ReferenceEquals(shell, session))
                Post(new { type = "notice", data = Ui.T("SSH 会话已结束。") });
        }
        catch (Exception) when (closed || token.IsCancellationRequested || !ReferenceEquals(shell, session)) { }
        catch (Exception error)
        {
            Post(new { type = "notice", data = Ui.F($"SSH 连接中断。 {error.Message}") });
        }
        finally
        {
            if (ReferenceEquals(terminalOutput, output)) terminalOutput = null;
            if (!closed && ReferenceEquals(shell, session))
            {
                StopTransport();
                SetState("连接已关闭");
            }
        }
    }

    private void ShowTerminalError(Func<string> message)
    {
        SetTerminalText(message);
        TerminalMessage.Visibility = Visibility.Visible;
        TerminalWeb.Visibility = Visibility.Hidden;
    }

    internal void Disconnect()
    {
        if (!CanDisconnect) return;
        StopTransport();
        Post(new { type = "notice", data = Ui.T("连接断开") });
        if (TerminalMessage.IsVisible) SetTerminalText(() => Ui.T("连接已断开"));
        SetState("连接已断开");
    }

    private void StopTransport()
    {
        var current = connection;
        connection = null;
        var currentShell = shell;
        shell = null;
        ZTransferBar.Visibility = Visibility.Collapsed;
        activeSecret = null;
        var cancellation = current?.CancelAsync() ?? Task.CompletedTask;
        CloseFiles();
        ReleaseRoute();
        _ = Task.Run(async () =>
        {
            try { await cancellation; }
            finally { currentShell?.Dispose(); current?.Dispose(); }
        });
    }

    // WebView2 manages its own memory target during suspend/resume.
    private void TerminalVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => WakeRenderer();

    public void Close()
    {
        if (closed) return;
        closed = true;
        sleepTimer?.Stop();
        IsVisibleChanged -= TerminalVisibilityChanged;
        Ui.Changed -= RefreshLanguage;
        tools.AppearanceChanged -= ApplyAppearance;
        PendingReview?.Dismiss();
        QuickCommands.Unbind();
        monitor?.Close();
        StopTransport();
        // HwndHost must leave the HwndSource keyboard chain before it is disposed.
        // Otherwise the still-open main window retains the entire closed session.
        if (TerminalWeb.Parent is Panel host) host.Children.Remove(TerminalWeb);
        TerminalWeb.Dispose();
    }
}
