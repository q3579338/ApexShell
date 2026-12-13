using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal static partial class Dialogs
{
    public sealed record GroupChoice(Guid? Id, string Label);
    public sealed record Credentials(string Secret, bool Remember);

    internal static string? ChoosePrivateKey(Window owner, ServerProfile profile)
    {
        var picker = new OpenFileDialog
        {
            Title = Ui.F($"为「{profile.Name}」选择 SSH 私钥文件"),
            Filter = Ui.T("所有文件 (*.*)|*.*"), CheckFileExists = true
        };
        if (Path.GetDirectoryName(profile.KeyPath) is { } directory && Directory.Exists(directory))
            picker.InitialDirectory = directory;
        while (picker.ShowDialog(owner) == true)
        {
            try { SshKeyFile.RequiresPassphrase(picker.FileName); return picker.FileName; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { MessageBox.Show(owner, ex.Message, Ui.T("选择 SSH 私钥"), MessageBoxButton.OK, MessageBoxImage.Information); }
        }
        return null;
    }

    public static Credentials? AskCredentials(Window owner, ServerProfile server, bool portable)
    {
        var pane = new StackPanel { Margin = new Thickness(23, 18, 23, 16) };
        var useKey = server.Authentication == AuthenticationKind.PrivateKey;
        var dialog = Create(owner, useKey ? Ui.T("解锁 SSH 私钥") : Ui.T("SSH 登录"), pane, 440);
        pane.Children.Add(Hint($"{server.Username}@{server.Endpoint}", "SecondaryBrush"));
        if (!useKey && server.ImportId is not null)
            pane.Children.Add(Hint(Ui.T("导入连接时未迁移密码。勾选保存后，下次无需再输入。"), "SecondaryBrush"));
        var password = new PasswordBox();
        AddField(pane, useKey ? Ui.T("私钥口令（无口令可留空）") : Ui.T("登录密码"), password);
        var remember = new CheckBox
        {
            Content = portable ? Ui.T("登录成功后加密保存到此便携文件夹") : Ui.T("登录成功后保存到 Windows 凭据管理器"),
            IsChecked = portable,
            Margin = new Thickness(0, 3, 0, 10)
        };
        pane.Children.Add(remember);
        var error = Hint("", "DangerBrush");
        pane.Children.Add(error);
        Credentials? result = null;
        AddButtons(dialog, pane, Ui.T("连接"), () =>
        {
            if (!useKey && password.Password.Length == 0)
            {
                error.Text = Ui.T("请输入 SSH 登录密码。");
                return;
            }
            result = new Credentials(password.Password, remember.IsChecked == true);
            password.Clear();
            dialog.DialogResult = true;
        }, primaryFirst: true);
        dialog.Loaded += (_, _) => password.Focus();
        return dialog.ShowDialog() == true ? result : null;
    }

    public static string? AskText(Window owner, string title, string label, string initial = "")
    {
        var pane = new StackPanel { Margin = new Thickness(23, 18, 23, 16) };
        var dialog = Create(owner, title, pane, 430);
        var input = AddText(pane, label, initial);
        var error = Hint("", "DangerBrush");
        pane.Children.Add(error);
        AddButtons(dialog, pane, Ui.T("确定"), () =>
        {
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                error.Text = Ui.T("请输入名称。");
                return;
            }
            dialog.DialogResult = true;
        });
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }

    private static Window Create(Window? owner, string title, StackPanel content, double width)
    {
        var scroll = new ScrollViewer
        {
            Background = (Brush)Application.Current.FindResource("WindowBrush"),
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        return new Window
        {
            Owner = owner, Title = title, Width = width, MaxHeight = Math.Min(710, SystemParameters.WorkArea.Height - 30),
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = owner == null,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner, Content = scroll
        };
    }

    private static TextBlock Hint(string text, string resource) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = (Brush)Application.Current.FindResource(resource),
        Margin = new Thickness(0, 0, 0, text.Length == 0 ? 0 : 8)
    };

    private static TextBox AddText(Panel parent, string label, string? text, double margin = 9)
    {
        var box = new TextBox { Text = text ?? "" };
        AddField(parent, label, box, margin);
        return box;
    }

    private static void AddField(Panel parent, string title, Control field, double margin = 9) =>
        AddField(parent, title, (FrameworkElement)field, margin);

    private static void AddField(Panel parent, string title, FrameworkElement field, double margin = 9)
    {
        var label = new Label
        {
            Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap }, Padding = new Thickness(0, 0, 0, 4),
            Foreground = (Brush)Application.Current.FindResource("SecondaryBrush"),
            Target = field as Control
        };
        parent.Children.Add(label);
        field.Margin = new Thickness(0, 0, 0, margin);
        parent.Children.Add(field);
    }

    private static void AddButtons(Window dialog, Panel panel, string action, Action handler, bool primaryFirst = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var cancel = new Button { Content = Ui.T("取消"), IsCancel = true, MinWidth = 76 };
        var confirm = new Button
        {
            Content = action, IsDefault = true,
            Style = (Style)Application.Current.FindResource("PrimaryButton"), MinWidth = 88
        };
        confirm.Click += (_, _) => handler();
        var first = primaryFirst ? confirm : cancel;
        first.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(first);
        row.Children.Add(primaryFirst ? cancel : confirm);
        panel.Children.Add(row);
    }
}
