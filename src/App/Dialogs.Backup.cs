using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal static partial class Dialogs
{
    internal static string BackupFilter => Ui.T("ApexShell 加密配置备份 (*.apexbak)|*.apexbak");
    private static string Describe(BackupSummary n) =>
        Ui.F($"{n.Servers} 条连接   ·   {n.Groups} 个分组   ·   {n.Commands} 条快捷命令   ·   {n.Keys} 把私钥");

    internal static bool RestoreBackup(Window owner, string destination, bool firstRun)
    {
        var file = new OpenFileDialog { Title = Ui.T("选择 ApexShell 配置备份"), Filter = BackupFilter };
        return file.ShowDialog(owner) == true && BackupDialog(owner, file.FileName, destination, null, firstRun);
    }

    internal static bool BackupDialog(Window owner, string path, string data, BackupSummary? summary, bool firstRun = false)
    {
        bool export = summary != null;
        var pane = new StackPanel { Margin = new Thickness(22, 18, 22, 16) };
        var dialog = Create(owner, export ? Ui.T("导出配置") : Ui.T("导入 ApexShell 备份"), pane, 505);
        if (summary != null) pane.Children.Add(Hint(Describe(summary), "ForegroundBrush"));
        pane.Children.Add(Hint(export
            ? Ui.T("备份包含连接、设置、快捷命令、历史记录、主机指纹、内置密钥库以及已保存的 SSH 和远程桌面凭据，不含外部文件和传输任务。")
            : Ui.T("只导入来源可信的备份。验证后可先预览，再确认导入。"), "ForegroundBrush"));
        pane.Children.Add(Hint(path, "SecondaryBrush"));
        var password = new PasswordBox();
        var confirm = new PasswordBox();
        AddField(pane, export ? Ui.T("设置备份密码（至少 8 个字符）") : Ui.T("备份密码"), password);
        if (export)
        {
            AddField(pane, Ui.T("确认备份密码"), confirm);
            pane.Children.Add(Hint(Ui.T("导入备份时需要此密码，遗忘后无法找回。请与备份分开保管。工作区主密码不变。"), "SecondaryBrush"));
        }
        var feedback = Hint("", "DangerBrush");
        pane.Children.Add(feedback);
        bool busy = false;
        dialog.Closing += (_, e) => { if (busy) e.Cancel = true; };
        AddButtons(dialog, pane, export ? Ui.T("加密导出") : Ui.T("验证并预览"), async () =>
        {
            if (busy) return;
            string input = password.Password;
            if (string.IsNullOrWhiteSpace(input) || export && input.Length < 8)
            { feedback.Text = export ? Ui.T("请设置至少 8 个字符的备份密码。") : Ui.T("请输入备份密码。"); return; }
            if (export && input != confirm.Password) { feedback.Text = Ui.T("两次输入的密码不一致。"); return; }
            busy = true;
            pane.IsEnabled = false;
            feedback.Text = export ? Ui.T("正在加密…") : Ui.T("正在验证…");
            try
            {
                if (summary != null)
                    await Task.Run(() => WorkspaceBackup.Export(data, path, input, summary));
                else
                {
                    using var backup = await Task.Run(() => WorkspaceBackup.Open(path, input));
                    feedback.Text = "";
                    var preview = new StackPanel { Margin = new Thickness(22, 18, 22, 16) };
                    var verify = Create(dialog, Ui.T("确认导入配置"), preview, 505);
                    preview.Children.Add(Hint(Ui.F($"备份时间  {backup.Created.LocalDateTime:yyyy-MM-dd HH:mm}\n{Describe(backup.Summary)}"), "ForegroundBrush"));
                    preview.Children.Add(Hint(Ui.T("还会恢复设置、历史记录、已保存的 SSH 和远程桌面凭据、主机指纹和内置密钥库。"), "SecondaryBrush"));
                    preview.Children.Add(Hint(backup.ProtectedWorkspace ? Ui.T("打开时仍需输入原工作区主密码。")
                        : Ui.T("原工作区未设主密码。恢复后，持有完整工作区的人可使用已保存的凭据。"), "ForegroundBrush"));
                    preview.Children.Add(Hint(firstRun ? Ui.T("导入后直接打开此工作区。")
                        : Ui.T("备份会恢复到新工作区。完全退出并重开 ApexShell 后即可使用，原工作区可从主菜单切回。"), "ForegroundBrush"));
                    AddButtons(verify, preview, Ui.T("确认导入"), () => verify.DialogResult = true);
                    if (verify.ShowDialog() != true) return;
                    feedback.Text = Ui.T("正在恢复…");
                    await Task.Run(() =>
                    {
                        backup.RestoreNew(data);
                        if (!firstRun) WorkspaceSelection.Select(data);
                    });
                }
                busy = false;
                dialog.DialogResult = true;
            }
            catch (CryptographicException) { feedback.Text = Ui.T("备份密码错误或文件已损坏。"); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { feedback.Text = ex.Message; }
            finally
            {
                busy = false;
                pane.IsEnabled = true;
                if (dialog.IsVisible) { password.Focus(); password.SelectAll(); }
            }
        });
        dialog.Loaded += (_, _) => password.Focus();
        try { return dialog.ShowDialog() == true; }
        finally { password.Clear(); confirm.Clear(); }
    }

    internal static bool ChooseWorkspace(Window owner, string current)
    {
        string root = Path.GetDirectoryName(current)!;
        string selected = WorkspaceSelection.Current(root);
        var pane = new StackPanel { Margin = new Thickness(22, 18, 22, 16) };
        var dialog = Create(owner, Ui.T("切换工作区"), pane, 500);
        var items = new ListBox { MaxHeight = 275, MinHeight = 84 };
        foreach (string folder in WorkspaceSelection.Choices(root))
        {
            var name = Path.GetFileName(folder);
            var title = name == "Data" ? Ui.T("原工作区  ·  Data") : Ui.F($"导入于 {Directory.GetCreationTime(folder):yyyy-MM-dd HH:mm:ss}  ·  {name[5..13]}");
            items.Items.Add(new ListBoxItem { Content = title + (folder == current ? Ui.T("  （当前）") : ""), Tag = folder,
                ToolTip = folder, IsSelected = folder == selected, Padding = new Thickness(6) });
        }
        pane.Children.Add(Hint(Ui.T("选择下次启动时要打开的工作区。各工作区的数据不会合并或删除。"), "ForegroundBrush"));
        pane.Children.Add(items);
        AddButtons(dialog, pane, Ui.T("下次启动时打开"), () =>
        {
            if (items.SelectedItem is ListBoxItem { Tag: string folder })
            {
                try { WorkspaceSelection.Select(folder); dialog.DialogResult = true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { MessageBox.Show(dialog, e.Message, Ui.T("无法切换工作区")); }
            }
        });
        return dialog.ShowDialog() == true;
    }
}

public partial class MainWindow
{
    private void ExportBackupClicked(object sender, RoutedEventArgs e)
    {
        if (store.Vault == null || importing || tools.LoadError != null)
        {
            MessageBox.Show(DialogOwner, tools.LoadError ?? Ui.T("请在便携工作区完成导入后再导出。"), Ui.T("导出配置"));
            return;
        }
        var file = new SaveFileDialog { Filter = Dialogs.BackupFilter, DefaultExt = ".apexbak", Title = Ui.T("导出配置"),
            FileName = $"ApexShell-{DateTime.Now:yyyyMMdd-HHmmss}.apexbak", OverwritePrompt = true };
        if (file.ShowDialog(DialogOwner) != true) return;
        var summary = new BackupSummary(workspace.Servers.Count, workspace.Groups.Count, tools.Snippets.Count, keyLibrary?.Entries.Count ?? 0);
        if (Dialogs.BackupDialog(DialogOwner, file.FileName, store.DirectoryPath, summary))
            MessageBox.Show(DialogOwner, Ui.F($"加密备份已保存到\n{file.FileName}\n\n在另一台电脑首次启动时选择「从备份导入」，或进入「导入中心」。"), Ui.T("导出完成"));
    }

    private void ImportBackup()
    {
        string folder = WorkspaceSelection.NewPath(Path.GetDirectoryName(store.DirectoryPath)!);
        if (Dialogs.RestoreBackup(DialogOwner, folder, false))
            MessageBox.Show(DialogOwner, Ui.T("请完全退出并重开 ApexShell。原工作区已保留，可从主菜单选择「切换工作区」返回。"), Ui.T("导入完成"));
    }

    private void ChooseWorkspaceClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Dialogs.ChooseWorkspace(DialogOwner, store.DirectoryPath))
                MessageBox.Show(DialogOwner, Ui.T("请完全退出并重开 ApexShell，以使用所选工作区。"), Ui.T("切换工作区"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError(Ui.T("无法切换工作区"), ex); }
    }
}
