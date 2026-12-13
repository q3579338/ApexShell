using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class SessionPane
{
    private RemoteEntry[] cutEntries = [];
    private RemoteEntry[] SelectedFiles() => FileGrid.SelectedItems.Cast<FileRow>().Select(x => x.Entry).ToArray();
    private IEnumerable<FileRow> DirectoryRows => FileGrid.ItemsSource?.OfType<FileRow>() ?? [];

    private void FileAreaKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F && FileToolbar.IsEnabled)
            ShowFileFilter(sender, e);
        else if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Escape && FileFilterBar.IsVisible)
            ClearFileFilterClicked(sender, e);
        else return;
        e.Handled = true;
    }

    private void ShowFileFilter(object sender, RoutedEventArgs e)
    {
        FileFilterBar.Visibility = Visibility.Visible;
        UpdateFileFilter();
        FileFilter.Focus();
        FileFilter.SelectAll();
    }

    private void ClearFileFilterClicked(object sender, RoutedEventArgs e)
    {
        ResetFileFilter();
        FileGrid.Focus();
    }

    private void ResetFileFilter()
    {
        FileFilterBar.Visibility = Visibility.Collapsed;
        FileFilter.Clear();
    }

    private void FileFilterChanged(object sender, TextChangedEventArgs e) => UpdateFileFilter();

    private void UpdateFileFilter()
    {
        if (FileGrid?.ItemsSource is not FileRow[] rows) return;
        var term = FileFilter.Text;
        var view = CollectionViewSource.GetDefaultView(rows);
        view.Filter = term.Length == 0 ? null : item => ((FileRow)item).Name.Contains(term, StringComparison.OrdinalIgnoreCase);
        if (FileGrid.SelectedItems.Cast<FileRow>().Any(row => !row.Name.Contains(term, StringComparison.OrdinalIgnoreCase)))
            FileGrid.UnselectAll();
        FileFilterCount.Text = $"{FileGrid.Items.Count} / {rows.Length}";
    }

    private void FileKeys(object sender, KeyEventArgs e)
    {
        var m = Keyboard.Modifiers;
        var k = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!connected || fileAction != null || files == null) return;
        e.Handled = true;
        switch (m, k)
        {
            case (ModifierKeys.Control, Key.N): NewFileClicked(sender,e); break;
            case (ModifierKeys.None, Key.F4) when FileGrid.SelectedItems.Count == 1: PropertiesClicked(sender,e); break;
            case (ModifierKeys.Control, Key.L): RemoteLocation.Focus(); RemoteLocation.SelectAll(); break;
            case (ModifierKeys.Alt, Key.Down): FileHistoryClicked(sender,e); break;
            case (ModifierKeys.Alt, Key.Up): ParentClicked(sender,e); break;
            case (ModifierKeys.Control, Key.X): CutRemoteClicked(sender,e); break;
            case (ModifierKeys.Control, Key.V): PasteRemoteClicked(sender,e); break;
            case (ModifierKeys.Control, Key.C): CopyRemotePathClicked(sender,e); break;
            case (ModifierKeys.Control | ModifierKeys.Shift, Key.N): NewDirectoryClicked(sender,e); break;
            case (ModifierKeys.None, Key.Enter): OpenRemoteClicked(sender,e); break;
            case (ModifierKeys.None, Key.F2) when FileGrid.SelectedItems.Count == 1: RenameClicked(sender,e); break;
            case (ModifierKeys.None, Key.F5): RefreshFilesClicked(sender,e); break;
            case (ModifierKeys.None, Key.F6): MoveRemoteClicked(sender,e); break;
            case (ModifierKeys.None, Key.Delete): DeleteRemoteClicked(sender,e); break;
            default: e.Handled = false; break;
        }
    }

    private async void NewFileClicked(object sender, RoutedEventArgs e)
    {
        var name = Dialogs.AskText(Window.GetWindow(this),Ui.T("新建远端文件"),Ui.T("文件名"));
        if (name == null) return;
        if (!ValidRemoteName(name)) { SetFileStatus(() => Ui.T("无效文件名。")); return; }
        bool created = false;
        await RunFileActionAsync(() => Ui.T("正在创建文件…"),async (remote,token) =>
        {
            await remote.CreateEmptyAsync(RemoteFiles.Combine(currentPath,name),token);
            created = true;
        });
        if (created) await NavigateAsync(currentPath, () => Ui.T("文件已创建"));
    }

    private async void PropertiesClicked(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItem is not FileRow row || row.Entry.SymbolicLink || row.Entry.Mode.Length != 10) return;
        var entry = row.Entry;
        var current = Convert.ToString(entry.Mode.Skip(1).Aggregate(0,(n,c)=>n*2+(c=='-' ? 0 : 1)),8).PadLeft(3,'0');
        var mode = Dialogs.AskText(Window.GetWindow(this),Ui.F($"属性与权限 · {entry.Name}"),
            Ui.F($"{entry.Owner}    {entry.Size:N0} B    {entry.Mode}\n权限（八进制，仅此项目）"),current);
        if (mode == null || mode == current) return;
        bool changed = false;
        await RunFileActionAsync(() => Ui.T("正在更新权限…"),async (remote,token) =>
        {
            await remote.SetModeAsync(entry.Path,mode,token);
            changed = true;
        });
        if (changed) await NavigateAsync(currentPath, () => Ui.T("权限已更新"));
    }

    private void CutRemoteClicked(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItems.Count == 0) return;
        cutEntries = SelectedFiles();
        int count = cutEntries.Length;
        SetFileStatus(() => Ui.F($"已剪切 {count} 项，请在此会话的目标目录粘贴。"));
    }

    private void ForgetCutEntry(string path)
    {
        if (cutEntries.Length != 0)
            cutEntries = cutEntries.Where(x => x.Path != path && !x.Path.StartsWith(path + "/", StringComparison.Ordinal)).ToArray();
    }

    private async void PasteRemoteClicked(object sender, RoutedEventArgs e) => await MoveEntries(cutEntries,currentPath);
    private async void MoveRemoteClicked(object sender, RoutedEventArgs e)
    {
        var entries = SelectedFiles();
        if (entries.Length > 0 && Dialogs.AskText(Window.GetWindow(this),Ui.T("移动到"),Ui.T("目标目录（绝对路径）"),currentPath) is string path)
            await MoveEntries(entries,path);
    }

    internal async Task MoveEntries(RemoteEntry[] entries, string path, Func<bool>? confirm = null)
    {
        if (entries.Length == 0) return;
        if (!path.StartsWith('/') || path.Any(char.IsControl) || path.Split('/').Any(x => x is "." or ".."))
        { SetFileStatus(() => Ui.T("请填写不含 . 和 .. 路径段的绝对路径。")); return; }
        var dest = "/" + string.Join("/", path.Split('/', StringSplitOptions.RemoveEmptyEntries));
        if (entries.Any(x => RemoteFiles.Parent(x.Path) == dest || x.Path == dest || dest.StartsWith(x.Path + "/", StringComparison.Ordinal)))
        { SetFileStatus(() => Ui.T("不能移到原目录、项目自身或其子目录。")); return; }
        if (confirm != null ? !confirm() : Dialogs.ConfirmChoice(Window.GetWindow(this), Ui.F($"将 {entries.Length} 项移动到 {dest}？\n遇同名项目停止，不覆盖。"),Ui.T("移动远端项目"),MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        int moved = 0;
        await RunFileActionAsync(() => Ui.T("正在移动…"), async (remote, token) =>
        {
            foreach (var item in entries)
                if (await remote.ExistsAsync(RemoteFiles.Combine(dest,item.Name), token))
                    throw new IOException(Ui.F($"目标已存在 {item.Name}"));
            foreach (var item in entries)
            {
                await remote.RenameAsync(item.Path, RemoteFiles.Combine(dest,item.Name), token);
                moved++;
                ForgetCutEntry(item.Path);
            }
        });
        if (moved > 0)
        {
            int total = entries.Length;
            string failure = moved < total ? " · " + FileStatus.Text : "";
            await NavigateAsync(currentPath, () => Ui.F($"已移动 {moved}/{total} 项") + failure);
        }
    }

    private sealed record Visit(string Path, bool Folder);
    private string VisitsFile => Path.Combine(tools.DataDirectory, $"paths-{server.Id:N}" + WorkspaceFiles.Extension(tools.Vault));
    private Visit[] ReadVisits() => File.Exists(VisitsFile) ? WorkspaceFiles.Read<Visit[]>(VisitsFile, tools.Vault) ?? [] : [];
    private void RememberPath(string path, bool folder)
    {
        try
        {
            var visits = ReadVisits();
            if (visits.FirstOrDefault() == new Visit(path,folder)) return;
            WorkspaceFiles.Write(VisitsFile, visits.Where(x => x.Path != path).Prepend(new Visit(path,folder)).Take(60).ToArray(),tools.Vault);
        }
        catch (Exception ex) { RemoteLocation.ToolTip = ex.Message; }
    }

    private void FileHistoryClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var visits = ReadVisits();
            var menu = new ContextMenu { PlacementTarget = RemoteLocation, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            var filter = new TextBox { MinWidth = 285, ToolTip = Ui.T("输入文件名或路径筛选") };
            menu.Items.Add(new MenuItem { Header = filter, StaysOpenOnClick = true });
            foreach (var visit in visits)
            {
                var item = new MenuItem { Header = new TextBlock { Text = (visit.Folder ? Ui.T("目录   ") : Ui.T("文件   ")) + visit.Path } };
                filter.TextChanged += (_,_) => item.Visibility = visit.Path.Contains(filter.Text,StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
                item.Click += async (_,_) =>
                {
                    var dir = visit.Folder ? visit.Path : RemoteFiles.Parent(visit.Path);
                    await NavigateAsync(dir,fromUser:true);
                    if (visit.Folder || dir != currentPath) return;
                    var row = DirectoryRows.FirstOrDefault(x => x.Entry.Path == visit.Path && !x.Entry.Directory);
                    if (row == null) SetFileStatus(() => Ui.T("历史文件已移动或不存在。"));
                    else await EditFileAsync(row.Entry);
                };
                menu.Items.Add(item);
            }
            var clear = new MenuItem { Header = visits.Length == 0 ? Ui.T("暂无访问历史") : Ui.T("清空此连接的文件历史"), IsEnabled = visits.Length > 0 };
            clear.Click += (_,_) => { try { File.Delete(VisitsFile); } catch (Exception ex) { SetFileStatus(ex.Message); } };
            menu.Items.Add(clear);
            menu.Opened += (_,_) => filter.Focus();
            menu.IsOpen = true;
        }
        catch (Exception ex) { SetFileStatus(ex.Message); }
    }

    private async void ExternalClicked(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItem is not FileRow row || row.Entry.Directory || row.Entry.SymbolicLink) return;
        var pick = new Microsoft.Win32.OpenFileDialog { Title = Ui.T("选择本机文本编辑器（将创建临时文本副本）"), Filter = Ui.T("编辑器") + "|*.exe" };
        if (pick.ShowDialog(Window.GetWindow(this)) == true) await EditFileAsync(row.Entry,pick.FileName);
    }

    private static async Task<bool> EditOutside(Window owner, RemoteFiles remote, RemoteDocument doc, string program, CancellationToken token)
    {
        var file = Path.Combine(Path.GetTempPath(), $"ApexShell-{Guid.NewGuid():N}.txt");
        var encoding = new System.Text.UTF8Encoding(false,true);
        bool retain = false;
        try
        {
            await File.WriteAllTextAsync(file,doc.Text,encoding,token);
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program) { UseShellExecute = false, ArgumentList = { file } });
            if (Dialogs.ConfirmChoice(owner, Ui.F($"在外部编辑器中以 UTF-8 保存并关闭文件后，点“是”上传到 {doc.Path}。\n点“否”放弃临时副本。"), Ui.T("上传修改"), MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
            retain = true;
            if (new FileInfo(file).Length > 4*1024*1024) throw new IOException(Ui.T("文件超过 4 MiB。"));
            var text = await File.ReadAllTextAsync(file,encoding,token);
            if (text != doc.Text) await remote.SaveTextAsync(doc,text,token);
            retain = false;
            return text != doc.Text;
        }
        catch (Exception ex) when (retain) { throw new IOException(Ui.F($"{ex.Message} 本地副本保留在 {file}"),ex); }
        finally { if (!retain) File.Delete(file); }
    }
}
