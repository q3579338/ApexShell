using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal static partial class Dialogs
{
    internal static SshKeyInfo? UnlockImportedKey(Window owner, SshKeyLibrary library, FinalShellKey candidate)
    {
        var pane = new StackPanel { Margin = new Thickness(20, 16, 20, 14) };
        var dialog = Create(owner, Ui.T("解锁导入的私钥"), pane, 400);
        var password = new PasswordBox();
        AddField(pane, Ui.F($"「{candidate.Name}」的私钥口令"), password);
        var error = Hint("", "DangerBrush");
        pane.Children.Add(error);
        SshKeyInfo? result = null;
        AddButtons(dialog, pane, Ui.T("导入"), () =>
        {
            try { result = library.Import(candidate.Name, candidate.Bytes, password.Password); dialog.DialogResult = true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { error.Text = ex.Message; }
        }, primaryFirst: true);
        dialog.Loaded += (_, _) => password.Focus();
        try { return dialog.ShowDialog() == true ? result : null; }
        finally { password.Clear(); }
    }

    internal static SshKeyInfo? EditPrivateKey(Window owner, SshKeyLibrary keys, SshKeyInfo? current)
    {
        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
        var dialog = Create(owner, current == null ? Ui.T("导入私钥") : Ui.T("编辑私钥"), panel, 440);
        var name = AddText(panel, Ui.T("名称"), current?.Name);
        var row = new DockPanel();
        var browse = new Button { Content = Ui.T("浏览…"), Margin = new Thickness(6, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        var file = new TextBox { Text = "", ToolTip = Ui.T("OpenSSH 或 PEM 私钥文件") };
        row.Children.Add(file);
        AddField(panel, current == null ? Ui.T("私钥") : Ui.T("私钥（选择新文件可替换）"), row);
        var password = new PasswordBox();
        AddField(panel, Ui.T("私钥口令"), password);
        if (current != null)
        {
            password.IsEnabled = false;
            file.TextChanged += (_, _) => password.IsEnabled = !string.IsNullOrWhiteSpace(file.Text);
        }
        browse.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Title = Ui.T("选择 SSH 私钥文件"), CheckFileExists = true, Filter = Ui.T("所有文件 (*.*)|*.*") };
            if (picker.ShowDialog(dialog) != true) return;
            file.Text = picker.FileName;
            if (string.IsNullOrWhiteSpace(name.Text)) name.Text = Path.GetFileNameWithoutExtension(picker.FileName);
        };
        var error = Hint("", "DangerBrush");
        panel.Children.Add(error);
        SshKeyInfo? result = null;
        AddButtons(dialog, panel, Ui.T("确定"), () =>
        {
            try
            {
                string path = file.Text.Trim();
                result = keys.Save(current?.Id, name.Text, path.Length == 0 ? null : path, password.Password);
                dialog.DialogResult = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { error.Text = ex.Message; }
        }, primaryFirst: true);
        dialog.Loaded += (_, _) => name.Focus();
        try { return dialog.ShowDialog() == true ? result : null; }
        finally { password.Clear(); }
    }
}
