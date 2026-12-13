using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class SessionPane
{
    internal IEnumerable<TransferItem> Downloads => transfers.Rows.Where(r => !r.Plan.Upload).ToArray();
    internal void OpenQueue() => ShowQueue();
    private RemoteFiles? files;
    private CancellationTokenSource? fileAction;
    private CancellationToken? openingFilesFor;
    private bool openingFiles => openingFilesFor.HasValue;
    private string currentPath = "/";
    private double filePaneHeight = 235;
    private bool collapsedForHeight;
    private Func<string>? fileStatusText;

    // Keep only the formatter for the current notice. A language change must never
    // poll SFTP, replay a file action, or change the selection in the file grid.
    private void SetFileStatus(Func<string> text)
    {
        fileStatusText = text;
        FileStatus.Text = text();
    }

    private void SetFileStatus(string message)
    {
        fileStatusText = null;
        FileStatus.Text = message;
    }

    private void PaneSizeChanged(object sender, SizeChangedEventArgs e)
    {
        SizeDirectoryTree(e.NewSize.Width);
        // Keep all columns reachable by horizontal scrolling on narrow panes.
        FileToolbar.MaxWidth = Math.Clamp(e.NewSize.Width - 12,100,970);
        TerminalDimensions.Visibility = e.NewSize.Width < 860 ? Visibility.Collapsed : Visibility.Visible;
        FileNav.Visibility = e.NewSize.Width < 505 ? Visibility.Collapsed : Visibility.Visible;
        SessionIdentity.Visibility = connected || ActualWidth < 560 ? Visibility.Collapsed : Visibility.Visible;
        CommandBar.Width = Math.Min(1200, Math.Max(0, Math.Min(ActualWidth - 16, Math.Max(680, ActualWidth * .675))));
        UpdateInputHint();
        ExtraActions.Visibility = ActualWidth < 450 ? Visibility.Collapsed : Visibility.Visible;
        QueueButton.Visibility = e.NewSize.Width < 385 ? Visibility.Collapsed : Visibility.Visible;
        HistoryButton.Visibility = e.NewSize.Width < 310 ? Visibility.Collapsed : Visibility.Visible;
        if (e.NewSize.Height < 280 && LowerPane.IsVisible)
        {
            collapsedForHeight = true;
            SetFilesVisible(false);
        }
        else if (e.NewSize.Height >= 280 && collapsedForHeight)
        {
            collapsedForHeight = false;
            SetFilesVisible(true);
        }
        FilePaneRow.MaxHeight = Math.Max(147, Math.Min(e.NewSize.Height - 128, Math.Max(215, e.NewSize.Height * .56)));
    }

    private void ToggleFilesClicked(object sender, RoutedEventArgs e)
    {
        collapsedForHeight = false;
        SetFilesVisible(LowerPane.Visibility != Visibility.Visible);
    }

    private void SetFilesVisible(bool show)
    {
        bool hide = !show;
        if (show && LowerPane.Visibility == Visibility.Visible) return;
        // Keep the requested height when the window temporarily constrains the dock.
        if (hide && LowerPane.Visibility == Visibility.Visible && FilePaneRow.Height.IsAbsolute)
            filePaneHeight = Math.Max(147, FilePaneRow.Height.Value);
        LowerPane.Visibility = FileSplitter.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        SplitterRow.Height = new GridLength(hide ? 0 : 3);
        FilePaneRow.MinHeight = hide ? 32 : 147;
        FilePaneRow.Height = new GridLength(hide ? 32 : filePaneHeight);
        RestoreBottom.Visibility = hide ? Visibility.Visible : Visibility.Collapsed;
        UpdatePanelHint();
    }

    private void UpdatePanelHint()
    {
        string label = LowerPane.Visibility == Visibility.Visible ? Ui.T("收起下方面板") : Ui.T("展开下方面板");
        ToggleFileButton.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(ToggleFileButton, label);
    }

    private async void HomeClicked(object sender, RoutedEventArgs e)
    {
        if (files is not null) await NavigateAsync(files.Home, fromUser: true);
    }

    private async Task OpenFilesAsync(CancellationToken token)
    {
        if (closed || openingFiles || files is not null || activeSecret is not { } secret || ActiveShell is not { } terminal) return;
        openingFilesFor = token;
        SftpReconnectButton.Visibility = Visibility.Collapsed;
        SetFileStatus(() => Ui.T("正在打开 SFTP…"));
        FileLoading.Visibility = Visibility.Visible;
        try
        {
            var result = await transport.OpenSftpAsync(server, secret, token, route: route, terminal: terminal);
            if (closed || token.IsCancellationRequested) { result.Dispose(); return; }
            files = result;
            FileToolbar.IsEnabled = true;
            string initial = TakeRestoredDirectory() ?? result.Home;
            if (pendingDirectory is { } pending && !pendingFromUser)
            {
                initial = ResolveDirectory(pending,result);
                pendingDirectory = null;
            }
            await NavigateAsync(initial);
            if (initial != result.Home && FileGrid.ItemsSource == null && files == result) await NavigateAsync(result.Home);
            if (!token.IsCancellationRequested && !closed) transfers.Attach(result, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!closed && !token.IsCancellationRequested)
            {
                string message = error.Message;
                SetFileStatus(() => Ui.F($"SFTP 无法打开。{message}"));
                if (connected) SftpReconnectButton.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            if (openingFilesFor == token)
            {
                openingFilesFor = null;
                FileLoading.Visibility = Visibility.Collapsed;
            }
        }
    }

    private async void SftpReconnectClicked(object sender, RoutedEventArgs e)
    {
        if (!connected || openingFiles || connection is not { IsCancellationRequested: false } current) return;
        if (files is not null)
        {
            if ((fileAction is not null || transfers.Rows.Any(x => x.State == TransferState.Running)) &&
                Dialogs.ConfirmChoice(Window.GetWindow(this), Ui.T("重新连接将取消当前文件操作，并暂停正在传输的任务。继续吗？"),
                    Ui.T("重新连接 SFTP"), MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            CloseFiles();
        }
        await OpenFilesAsync(current.Token);
    }

    private static async Task<(IReadOnlyList<RemoteEntry>, FileRow[])> ReadDirectoryAsync(
        RemoteFiles remote, string path, CancellationToken token)
    {
        // Build the grid's data rows on the SFTP continuation, before returning to WPF.
        var entries = await remote.ListAsync(path,token).ConfigureAwait(false);
        var rows = new FileRow[entries.Count];
        for (int i=0; i<rows.Length; i++) rows[i] = new FileRow(entries[i]);
        return (entries,rows);
    }

    private async Task NavigateAsync(string path, Func<string>? completed = null, bool fromUser = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        await RunFileActionAsync(() => Ui.T("正在读取目录…"), async (remote, token) =>
        {
            var cleaned = ResolveDirectory(path,remote);
            FileLoading.Visibility = Visibility.Visible;
            RemoteLocation.Text = cleaned;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(40));
            IReadOnlyList<RemoteEntry> entries;
            FileRow[] rows;
            try { (entries,rows) = await ReadDirectoryAsync(remote,cleaned,timeout.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { RemoteLocation.Text = currentPath; throw new IOException(Ui.T("读取目录超时，请刷新或重新连接 SFTP。")); }
            catch { if (ReferenceEquals(files, remote)) RemoteLocation.Text = currentPath; throw; }
            finally
            {
                if (ReferenceEquals(files, remote))
                {
                    FileLoading.Visibility = Visibility.Collapsed;
                    if (RemoteLocation.Text == currentPath && activeFolder != null && pendingDirectory == null && RemoteTree.SelectedItem != activeFolder)
                        SelectFolder(activeFolder);
                }
            }
            if (closed || token.IsCancellationRequested) return;
            if (cleaned != currentPath) ResetFileFilter();
            currentPath = cleaned;
            RememberPath(cleaned, true);
            RemoteLocation.Text = currentPath;
            FileGrid.ItemsSource = rows;
            if (FileFilterBar.Visibility == Visibility.Visible) UpdateFileFilter();
            SyncDirectoryTree(cleaned,entries);
            int count = entries.Count;
            SetFileStatus(() => completed is null ? Ui.F($"{count} 个项目") : Ui.F($"{completed()}  ·  {count} 个项目"));
            if (fromUser) SyncTerminalDirectory(cleaned);
        });
    }

    private async Task RunFileActionAsync(Func<string> running, Func<RemoteFiles, CancellationToken, Task> action)
    {
        if (closed || files is not { } remote || fileAction is not null || connection is not { IsCancellationRequested: false } live) return;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(live.Token);
        fileAction = work;
        FileToolbar.IsEnabled = false;
        SetFileStatus(running);
        CancelFileAction.Visibility = Visibility.Visible;
        try { await action(remote, work.Token); }
        catch (OperationCanceledException) { if (!closed && fileAction == work) SetFileStatus(() => Ui.T("操作已取消。")); }
        catch (Exception error)
        {
            string message = error.Message;
            if (!closed && fileAction == work) SetFileStatus(() => Ui.F($"SFTP 操作失败。{message}"));
        }
        finally
        {
            if (!closed && fileAction == work)
            {
                fileAction = null;
                FileToolbar.IsEnabled = files is not null && connected;
                CancelFileAction.Visibility = Visibility.Collapsed;
                ApplyPendingDirectory();
            }
        }
    }

    private async void RemoteLocationKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await NavigateAsync(RemoteLocation.Text.Trim(), fromUser: true);
    }

    private async void ParentClicked(object sender, RoutedEventArgs e) => await NavigateAsync(RemoteFiles.Parent(currentPath), fromUser: true);
    private async void RefreshFilesClicked(object sender, RoutedEventArgs e) => await NavigateAsync(currentPath);
    private void CancelFileClicked(object sender, RoutedEventArgs e) => fileAction?.Cancel();

    private void FileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DownloadButton is not null) DownloadButton.IsEnabled = FileGrid.SelectedItems.Count > 0 &&
            FileGrid.SelectedItems.Cast<FileRow>().All(row => !row.Entry.SymbolicLink);
    }

    private void FileMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.CursorLeft != -1 || e.CursorTop != -1)
        {
            var row = e.OriginalSource is DependencyObject source ? ItemsControl.ContainerFromElement(FileGrid, source) as DataGridRow : null;
            if (row == null) FileGrid.UnselectAll();
            else if (!row.IsSelected) FileGrid.SelectedItem = row.Item;
        }
        bool ready = files != null && fileAction == null && connected;
        var single = FileGrid.SelectedItems.Count == 1 ? FileGrid.SelectedItem as FileRow : null;
        NewRemoteFile.IsEnabled = NewRemoteFolder.IsEnabled = UploadRemote.IsEnabled = UploadRemoteFolder.IsEnabled = RefreshRemote.IsEnabled = ready;
        OpenRemote.IsEnabled = ready && single is { Entry.SymbolicLink: false };
        EditRemote.IsEnabled = OpenRemote.IsEnabled && single?.Entry.Directory == false;
        RenameRemote.IsEnabled = ready && single != null;
        RemoveRemote.IsEnabled = ready && FileGrid.SelectedItems.Count > 0;
        CopyRemotePath.IsEnabled = FileGrid.SelectedItems.Count > 0;
        PropertiesRemote.IsEnabled = OpenRemote.IsEnabled;
        ExternalRemote.IsEnabled = EditRemote.IsEnabled;
        CutRemote.IsEnabled = MoveRemote.IsEnabled = RemoveRemote.IsEnabled;
        PasteRemote.IsEnabled = ready && cutEntries.Length > 0;
        DownloadRemote.IsEnabled = ready && DownloadButton.IsEnabled;
    }

    private void CopyRemotePathClicked(object sender, RoutedEventArgs e)
    {
        var rows = FileGrid.SelectedItems.Cast<FileRow>().Select(row => row.Entry.Path).ToArray();
        if (rows.Length == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, rows)); }
        catch (System.Runtime.InteropServices.ExternalException) { SetFileStatus(() => Ui.T("剪贴板正忙，请重新复制。")); }
    }

    private async void OpenRemoteClicked(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItems.Count != 1 || FileGrid.SelectedItem is not FileRow row) return;
        if (row.Entry.Directory) await NavigateAsync(row.Entry.Path, fromUser: true);
        else await EditFileAsync(row.Entry);
    }

    private async void FileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FileGrid.SelectedItem is not FileRow row || e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(FileGrid, source) is not DataGridRow) return;
        e.Handled = true;
        if (row.Entry.Directory) await NavigateAsync(row.Entry.Path, fromUser: true);
        else await EditFileAsync(row.Entry);
    }

    private async void EditRemoteClicked(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItem is FileRow { Entry.Directory: false } row) await EditFileAsync(row.Entry);
    }

    private async Task EditFileAsync(RemoteEntry entry, string? program = null)
    {
        if (entry.SymbolicLink) { SetFileStatus(() => Ui.T("请打开链接的实际目标文件。")); return; }
        if (Window.GetWindow(this) is not { } owner) return;
        bool uploaded = false;
        await RunFileActionAsync(() => Ui.T("正在读取文本文件…"), async (remote, token) =>
        {
            var document = await remote.OpenTextAsync(entry.Path, server.Encoding, token);
            if (closed || token.IsCancellationRequested) return;
            RememberPath(entry.Path, false);
            if (program != null)
            {
                uploaded = await EditOutside(owner, remote, document, program, token);
                return;
            }
            var editor = new RemoteEditorWindow(server.Name, remote, document, token) { Owner = owner };
            editor.ShowDialog();
            uploaded = editor.Uploaded;
            if (connected) SetFileStatus(() => Ui.T("已关闭编辑器。"));
        });
        if (uploaded && connected) await NavigateAsync(currentPath, () => Ui.T("已保存到服务器"));
    }

    private async void UploadClicked(object sender, RoutedEventArgs e)
    {
        if (files is null || Window.GetWindow(this) is not { } owner) return;
        var dialog = new OpenFileDialog { Title = Ui.T("上传到当前远端目录"), Multiselect = true, CheckFileExists = true };
        if (dialog.ShowDialog(owner) != true) return;
        await UploadFilesAsync(dialog.FileNames, owner);
    }

    private void FilesDragOver(object sender, DragEventArgs e)
    {
        e.Effects = files is not null && fileAction is null && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void FilesDropped(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (files is null || fileAction is not null || Window.GetWindow(this) is not { } owner ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] picked) return;
        var paths = picked.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
        if (paths.Length == 0) { SetFileStatus(() => Ui.T("请拖入文件或文件夹。")); return; }
        await UploadFilesAsync(paths, owner);
    }

    private readonly TransferQueue transfers;
    private TransferQueueWindow? queueWindow;

    private void QueueClicked(object sender, RoutedEventArgs e) => ShowQueue();

    private void ShowQueue()
    {
        if (queueWindow is not null)
        {
            if (queueWindow.WindowState == WindowState.Minimized) queueWindow.WindowState = WindowState.Normal;
            queueWindow.Activate();
            return;
        }
        queueWindow = new TransferQueueWindow(server.Name, transfers) { Owner = Window.GetWindow(this) };
        queueWindow.Closed += (_, _) => queueWindow = null;
        queueWindow.Show();
    }

    private void UpdateQueue(Func<string> message)
    {
        if (closed) return;
        UpdateQueueLabel();
        if (fileAction is null) SetFileStatus(message);
    }

    private void UpdateQueueLabel()
    {
        int count = transfers.Rows.Count(x => x.State is not (TransferState.Cancelled or TransferState.Finished));
        QueueMenu.Header = QueueButton.Content = count > 0 ? Ui.F($"传输队列 ({count})") : Ui.T("传输队列");
    }

    private async void UploadFolderClicked(object sender, RoutedEventArgs e)
    {
        if (files is null || Window.GetWindow(this) is not { } owner) return;
        var dialog = new OpenFolderDialog { Title = Ui.T("选择要上传的文件夹"), Multiselect = true };
        if (dialog.ShowDialog(owner) == true) await UploadFilesAsync(dialog.FolderNames, owner);
    }

    private Task UploadFilesAsync(string[] paths, Window owner)
    {
        var root = currentPath;
        return PrepareTransfersAsync(true, paths.Select(p => (p, RemoteFiles.Combine(root, Path.GetFileName(Path.TrimEndingDirectorySeparator(p))))).ToArray(), owner);
    }

    private async Task PrepareTransfersAsync(bool upload, (string Local, string Remote)[] paths, Window owner)
    {
        await RunFileActionAsync(() => Ui.T("正在核对路径和同名文件…"), async (remote, token) =>
        {
            List<TransferPlan> list = [];
            foreach (var pair in paths)
            {
                if (string.IsNullOrEmpty(Path.GetFileName(Path.TrimEndingDirectorySeparator(pair.Local)))) throw new IOException(Ui.T("请选择具体文件或文件夹。"));
                list.AddRange(await Task.Run(() => remote.PlanAsync(upload, pair.Local, pair.Remote, token), token));
            }
            if (closed || token.IsCancellationRequested) return;
            int matches = list.Count(x => x.Replace);
            if (matches > 0)
            {
                string where = upload ? server.Name : Ui.T("本机");
                string sample = string.Join("\n", list.Where(x => x.Replace).Take(4).Select(x => upload ? x.Remote : x.Local));
                var choice = Dialogs.ConfirmChoice(owner, Ui.F($"{where} 有 {matches} 个同名文件，是否覆盖？\n{sample}\n\n选择“否”会跳过全部同名文件。"),
                    Ui.T("确认文件覆盖"), MessageBoxImage.Warning, allowCancel: true);
                if (choice == MessageBoxResult.Cancel) { SetFileStatus(() => Ui.T("操作已取消。")); return; }
                if (choice == MessageBoxResult.No) list.RemoveAll(x => x.Replace);
            }
            if (list.Count == 0) { SetFileStatus(() => Ui.T("没有需要传输的项目。")); return; }
            token.ThrowIfCancellationRequested();
            await transfers.EnqueueAsync(list, token);
            if (closed || token.IsCancellationRequested) return;
            SetFileStatus(() => Ui.T("已加入队列，重复目标会跳过。"));
            ShowQueue();
        });
    }

    private async void DownloadClicked(object sender, RoutedEventArgs e)
    {
        var entries = FileGrid.SelectedItems.Cast<FileRow>().Select(r => r.Entry).ToArray();
        if (entries.Length == 0 || files is null || Window.GetWindow(this) is not { } owner) return;
        var entry = entries[0];
        if (entries.Any(item => item.SymbolicLink)) { SetFileStatus(() => Ui.T("请打开链接的实际目标。")); return; }
        if (entries.Length > 1 || entry.Directory)
        {
            var folder = new OpenFolderDialog { Title = Ui.T("选择保存文件夹的位置") };
            if (Directory.Exists(tools.DownloadDirectory)) folder.InitialDirectory = tools.DownloadDirectory;
            if (folder.ShowDialog(owner) != true) return;
            try
            {
                var paths = entries.Select(item => (Local: RemoteFiles.LocalChild(folder.FolderName, item.Name), Remote: item.Path)).ToArray();
                if (paths.Select(p => p.Local).Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
                    throw new IOException(Ui.T("部分名称在 Windows 上重名，请分别选择保存位置。"));
                await PrepareTransfersAsync(false, paths, owner);
            }
            catch (IOException ex) { SetFileStatus(ex.Message); return; }
            return;
        }
        string safe;
        try { safe = RemoteFiles.LocalChild("", entry.Name); }
        catch (IOException) { safe = "download"; }
        var dialog = new SaveFileDialog { Title = Ui.T("保存下载的文件"), FileName = safe, OverwritePrompt = false };
        if (Directory.Exists(tools.DownloadDirectory)) dialog.InitialDirectory = tools.DownloadDirectory;
        if (dialog.ShowDialog(owner) == true) await PrepareTransfersAsync(false, [(dialog.FileName, entry.Path)], owner);
    }

    private static bool ValidRemoteName(string text) => text is not ("." or "..") &&
        text.Length > 0 && !text.Contains('/') && !text.Any(char.IsControl);

    private async void NewDirectoryClicked(object sender, RoutedEventArgs e)
    {
        if (files is null || Window.GetWindow(this) is not { } owner) return;
        var name = Dialogs.AskText(owner, Ui.T("新建远端目录"), Ui.T("目录名称"));
        if (name is null) return;
        if (!ValidRemoteName(name)) { SetFileStatus(() => Ui.T("请输入有效的目录名称。")); return; }
        bool changed = false;
        await RunFileActionAsync(() => Ui.T("正在新建目录…"), async (remote, token) =>
        {
            await remote.CreateDirectoryAsync(RemoteFiles.Combine(currentPath, name), token);
            changed = true;
        });
        if (changed) await NavigateAsync(currentPath, () => Ui.T("目录已创建"));
    }

    private async void RenameClicked(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItem is not FileRow selected || Window.GetWindow(this) is not { } owner) return;
        var name = Dialogs.AskText(owner, Ui.T("重命名远端项目"), Ui.T("新名称"), selected.Entry.Name);
        if (name is null || name == selected.Entry.Name) return;
        if (!ValidRemoteName(name)) { SetFileStatus(() => Ui.T("请输入有效的新名称。")); return; }
        bool changed = false;
        await RunFileActionAsync(() => Ui.T("正在重命名…"), async (remote, token) =>
        {
            await remote.RenameAsync(selected.Entry.Path, RemoteFiles.Combine(currentPath, name), token);
            ForgetCutEntry(selected.Entry.Path);
            changed = true;
        });
        if (changed) await NavigateAsync(currentPath, () => Ui.T("已重命名"));
    }

    private async void DeleteRemoteClicked(object sender, RoutedEventArgs e)
    {
        var selected = FileGrid.SelectedItems.Cast<FileRow>().Select(r => r.Entry).ToArray();
        if (files is null || selected.Length == 0 || Window.GetWindow(this) is not { } owner) return;
        var item = selected.Length == 1 ? $"「{selected[0].Path}」" : Ui.F($"选中的 {selected.Length} 项");
        if (Dialogs.ConfirmChoice(owner, Ui.F($"删除 {server.Host} 上的{item}？\n文件会直接删除；目录必须为空。"), Ui.T("删除远端项目"), MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        int removed = 0;
        await RunFileActionAsync(() => Ui.T("正在删除…"), async (remote, token) =>
        {
            foreach (var entry in selected)
            {
                token.ThrowIfCancellationRequested();
                await remote.RemoveAsync(entry.Path, entry.Directory && !entry.SymbolicLink, token);
                ForgetCutEntry(entry.Path);
                removed++;
            }
        });
        if (removed > 0)
        {
            var failure = removed == selected.Length ? null : FileStatus.Text;
            await NavigateAsync(currentPath, () => failure is null ? Ui.F($"已删除 {removed} 项") : Ui.F($"已删除 {removed} 项。{failure}"));
        }
    }

    private void CloseFiles()
    {
        openingFilesFor = null;
        fileAction?.Cancel();
        fileAction = null;
        FileLoading.Visibility = CancelFileAction.Visibility = Visibility.Collapsed;
        transfers.Disconnect();
        if (closed) { queueWindow?.Close(); transfers.Dispose(); }
        var current = files;
        files = null;
        if (current is not null) _ = Task.Run(current.Dispose);
        FileToolbar.IsEnabled = false;
        SftpReconnectButton.Visibility = Visibility.Collapsed;
        FileGrid.ItemsSource = null;
        cutEntries = [];
        ResetFileFilter();
        ClearDirectoryTree();
        currentPath = RemoteLocation.Text = "/";
        SetFileStatus(() => Ui.T("SFTP 已关闭。"));
    }

    public sealed record FileRow(RemoteEntry Entry) : System.ComponentModel.INotifyPropertyChanged
    {
        // Event subscriptions must not change the identity of a selected record.
        public bool Equals(FileRow? other) => other is not null && Entry == other.Entry;
        public override int GetHashCode() => Entry.GetHashCode();
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        internal void RefreshLanguage() => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Kind)));
        public string Name => Entry.Name;
        public long Size => Entry.Size;
        public DateTime ModifiedUtc => Entry.ModifiedUtc;
        public string Kind => Entry.SymbolicLink ? Ui.T("链接") : Entry.Directory ? Ui.T("文件夹") : Path.GetExtension(Name).ToLowerInvariant() switch
        {
            ".yaml" or ".yml" => Ui.T("YAML 文件"), ".json" => Ui.T("JSON 文件"), ".py" => Ui.T("Python 文件"),
            ".log" => Ui.T("日志文件"), ".txt" => Ui.T("文本文档"), ".sh" => Ui.T("Shell 脚本"), ".md" => "Markdown",
            ".conf" or ".ini" or ".toml" => Ui.T("配置文件"), ".html" => Ui.T("HTML 文件"), ".js" => "JavaScript",
            ".gz" or ".tar" or ".zip" or ".xz" => Ui.T("压缩文件"), ".png" or ".jpg" or ".jpeg" => Ui.T("图像文件"),
            _ => Ui.T("普通文件")
        };
        public string OwnerText => Entry.Owner == "0 / 0" ? "root/root" : Entry.Owner.Replace(" / ", "/");
        public string ModifiedText => Entry.ModifiedUtc.ToLocalTime().ToString("yyyy/M/d HH:mm");
        public string SizeText => Entry.Directory ? "" : Entry.Size switch
        {
            < 1024 => $"{Entry.Size} B",
            < 1048576 => $"{Entry.Size / 1024.0:0.#} KiB",
            < 1073741824 => $"{Entry.Size / 1048576.0:0.#} MiB",
            _ => $"{Entry.Size / 1073741824.0:0.##} GiB"
        };
    }
}
