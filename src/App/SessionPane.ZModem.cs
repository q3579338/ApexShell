using System.IO;
using System.Windows;
using Microsoft.Win32;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class SessionPane
{
    private ZDialogs TransferDialogs(TerminalSession session, CancellationToken token)
    {
        bool Current() => !closed && shell == session && !token.IsCancellationRequested;
        return new ZDialogs(
            () => Dispatcher.InvokeAsync<string[]>(() =>
            {
                if (!Current() || !IsVisible || Window.GetWindow(this) is not { } owner) return [];
                var picker = new OpenFileDialog
                {
                    Multiselect = true, CheckFileExists = true,
                    Title = Ui.F($"ZMODEM · 选择上传到 {server.Name} 的文件")
                };
                return picker.ShowDialog(owner) == true ? picker.FileNames : [];
            }).Task,
            (name, length) => Dispatcher.InvokeAsync<string?>(() =>
            {
                if (!Current() || !IsVisible || Window.GetWindow(this) is not { } owner) return null;
                var save = new SaveFileDialog
                {
                    FileName = name, AddExtension = false, OverwritePrompt = false,
                    Title = Ui.F($"ZMODEM · 保存来自 {server.Name} 的文件（{length} 字节）")
                };
                if (Directory.Exists(tools.DownloadDirectory)) save.InitialDirectory = tools.DownloadDirectory;
                save.FileOk += (_, e) =>
                {
                    if (!File.Exists(save.FileName)) return;
                    e.Cancel = true;
                    MessageBox.Show(owner, Ui.T("文件已存在，请换一个名称。"), "ZMODEM");
                };
                return save.ShowDialog(owner) == true ? save.FileName : null;
            }).Task,
            p => Dispatcher.InvokeAsync(() =>
            {
                if (!Current()) return;
                if (p.State == ZState.Transferring)
                {
                    ZTransferBar.Visibility = Visibility.Visible;
                    ZTitle.Text = p.Upload ? Ui.F($"ZMODEM · 正在上传 {p.Name}") : Ui.F($"ZMODEM · 正在下载 {p.Name}");
                    ZProgressBar.Value = p.Size > 0 ? (double)p.Bytes / p.Size : 1;
                    return;
                }
                ZTransferBar.Visibility = Visibility.Collapsed;
                string message = p.State switch
                {
                    ZState.Done => Ui.F($"ZMODEM · 已传输 {p.Completed} 个文件。"),
                    ZState.Skipped => Ui.F($"ZMODEM · 已传输 {p.Completed} 个文件，远端跳过了部分文件。"),
                    ZState.Cancelled => Ui.T("ZMODEM 传输已取消。"),
                    _ => Ui.T("ZMODEM 传输失败。请检查文件、权限和连接，或改用 SFTP。")
                };
                Post(new { type = "notice", data = message });
                if (IsVisible && Window.GetWindow(this)?.IsActive == true) FocusTerminal();
            }));
    }

    private void CancelZTransfer(object sender, RoutedEventArgs e) => shell?.CancelTransfer();

    private void ZModemHelpClicked(object sender, RoutedEventArgs e)
    {
        if (Dialogs.ConfirmChoice(Window.GetWindow(this),
            Ui.T("在终端输入 rz 选择文件上传，输入 sz 文件名 下载。远端需要已有这两个命令，单个文件须小于 4 GiB。也可以直接使用下方的「文件」面板。现在打开 SFTP 吗？"),
            "ZMODEM (rz / sz)") == MessageBoxResult.Yes)
            FilesModeClicked(sender, e);
    }
}
