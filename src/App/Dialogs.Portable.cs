using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal static partial class Dialogs
{
    internal static PortableSession? OpenPortable(string data, string legacy)
    {
        bool create = !PortableWorkspace.IsInitialized(data);
        if (!create && !PortableVault.RequiresPassword(data)) return new PortableSession(PortableVault.Open(data, null));
        var pane = new StackPanel { Margin = new Thickness(24, 18, 24, 18) };
        var dialog = Create(null, create ? Ui.T("创建 ApexShell 便携工作区") : Ui.T("解锁 ApexShell 便携工作区"), pane, 470);
        pane.Children.Add(Hint(create ? Ui.T("主密码可留空。设置后，每次启动 ApexShell 时只需输入一次。")
            : Ui.T("输入主密码解锁工作区。退出 ApexShell 前，连接 SSH 时无需再输入主密码。"), "ForegroundBrush"));
        pane.Children.Add(Hint(data, "SecondaryBrush"));
        var password = new PasswordBox();
        AddField(pane, create ? Ui.T("主密码（可留空，设置时至少 8 个字符）") : Ui.T("主密码"), password);
        var confirm = new PasswordBox();
        var migrate = new CheckBox
        {
            Content = new TextBlock { Text = Ui.T("从本机旧版 ApexShell 导入连接、快捷命令和已保存的 SSH 凭据"), TextWrapping = TextWrapping.Wrap },
            IsChecked = true, Margin = new Thickness(0, 3, 0, 10)
        };
        var disableAfterUnlock = new CheckBox
        {
            Content = Ui.T("解锁后停用主密码，下次直接打开工作区"), IsChecked = false, Margin = new Thickness(0, 2, 0, 8),
            ToolTip = Ui.T("停用后，拿到完整 Data 文件夹的人就能使用已保存的 SSH 和远程桌面凭据。")
        };
        bool restored = false;
        if (!create) pane.Children.Add(disableAfterUnlock);
        if (create)
        {
            AddField(pane, Ui.T("再次输入主密码（未设置可留空）"), confirm);
            if (PortableWorkspace.HasLegacyData(legacy)) pane.Children.Add(migrate);
            else migrate.IsChecked = false;
            pane.Children.Add(Hint(Ui.T("如果不设主密码，拿到完整 Data 文件夹的人就能使用已保存的 SSH 和远程桌面凭据。"), "SecondaryBrush"));
        }
        if (create)
        {
            var restore = new Button { Content = Ui.T("从备份导入…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
            restore.Click += (_, _) =>
            {
                if (!RestoreBackup(dialog, data, true)) return;
                restored = true;
                dialog.DialogResult = true;
            };
            pane.Children.Add(restore);
        }
        var feedback = Hint("", "DangerBrush");
        pane.Children.Add(feedback);
        PortableSession? session = null;
        bool busy = false;
        dialog.Closing += (_, e) => { if (busy) e.Cancel = true; };
        AddButtons(dialog, pane, create ? Ui.T("创建工作区") : Ui.T("解锁"), async () =>
        {
            string input = password.Password;
            if (create && input.Length is > 0 and < 8) { feedback.Text = Ui.T("主密码至少需要 8 个字符。"); return; }
            if (create && input != confirm.Password) { feedback.Text = Ui.T("两次输入的主密码不同。"); return; }
            string? source = create && migrate.IsChecked == true ? legacy : null;
            bool disable = !create && disableAfterUnlock.IsChecked == true;
            pane.IsEnabled = false;
            busy = true;
            feedback.Text = source != null ? Ui.T("正在导入旧版数据…") : Ui.T("正在打开工作区…");
            try
            {
                session = await Task.Run(() =>
                {
                    if (create) return PortableWorkspace.Create(data, input.Length == 0 ? null : input, source);
                    var vault = PortableVault.Open(data, input);
                    try
                    {
                        if (disable) vault.ChangePassword(data, null);
                        return new PortableSession(vault);
                    }
                    catch { vault.Dispose(); throw; }
                });
                busy = false;
                dialog.DialogResult = true;
            }
            catch (AuthenticationTagMismatchException) { feedback.Text = Ui.T("主密码不正确，或密钥文件已损坏。"); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                Win32Exception or JsonException or CryptographicException or ArgumentException)
            { feedback.Text = Ui.F($"打开便携工作区失败。{ex.Message}"); }
            finally
            {
                busy = false;
                pane.IsEnabled = true;
                if (dialog.IsVisible) { password.Focus(); password.SelectAll(); }
            }
        });
        dialog.Loaded += (_, _) => password.Focus();
        try
        {
            if (dialog.ShowDialog() != true) return null;
            return restored ? OpenPortable(data, legacy) : session;
        }
        finally { password.Clear(); confirm.Clear(); }
    }

    internal static bool ManageMaster(Window owner, string data, PortableVault vault)
    {
        bool original = PortableVault.RequiresPassword(data);
        var page = new StackPanel { Margin = new Thickness(22, 16, 22, 16) };
        var dialog = Create(owner, Ui.T("工作区主密码"), page, 465);
        var enable = new CheckBox { Content = Ui.T("启动时验证主密码"), IsChecked = original, Margin = new Thickness(0, 0, 0, 12) };
        var fields = new StackPanel();
        var password = new PasswordBox();
        var confirm = new PasswordBox();
        AddField(fields, original ? Ui.T("新主密码（留空则不更改）") : Ui.T("主密码（至少 8 个字符）"), password);
        AddField(fields, Ui.T("再次输入主密码"), confirm);
        var hint = Hint(Ui.T("关闭验证后，拿到完整 Data 文件夹的人就能使用已保存的 SSH 和远程桌面凭据。"), "SecondaryBrush");
        var feedback = Hint("", "DangerBrush");
        page.Children.Add(enable);
        page.Children.Add(fields);
        page.Children.Add(hint);
        page.Children.Add(feedback);
        void Display()
        {
            bool on = enable.IsChecked == true;
            fields.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            hint.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            feedback.Text = "";
        }
        enable.Checked += (_, _) => Display();
        enable.Unchecked += (_, _) => Display();
        Display();
        bool writing = false;
        dialog.Closing += (_, e) => { if (writing) e.Cancel = true; };
        AddButtons(dialog, page, Ui.T("保存"), async () =>
        {
            bool on = enable.IsChecked == true;
            string next = password.Password;
            if (on && next != confirm.Password) { feedback.Text = Ui.T("两次输入的主密码不同。"); return; }
            if ((on && original && next.Length == 0) || (!on && !original)) { dialog.DialogResult = true; return; }
            if (on && next.Length < 8) { feedback.Text = Ui.T("主密码至少需要 8 个字符。"); return; }
            writing = true;
            page.IsEnabled = false;
            try
            {
                await Task.Run(() => vault.ChangePassword(data, on ? next : null));
                writing = false;
                dialog.DialogResult = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
            { feedback.Text = ex.Message; }
            finally { writing = false; page.IsEnabled = true; }
        });
        try { return dialog.ShowDialog() == true; }
        finally { password.Clear(); confirm.Clear(); }
    }
}
