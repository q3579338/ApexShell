using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal static partial class Dialogs
{
    internal static HostKeyDecision ConfirmHostKey(Window owner, HostIdentity identity, string? previous, CancellationToken token)
    {
        if (token.IsCancellationRequested) return HostKeyDecision.Cancel;

        var layout = new DockPanel { Margin = new Thickness(14, 14, 14, 11) };
        var dialog = new Window
        {
            Owner = owner, Title = Ui.T("安全警告"), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Height,
            Width = Math.Min(530, SystemParameters.WorkArea.Width - 24), MaxHeight = SystemParameters.WorkArea.Height - 24,
            Background = new SolidColorBrush(Color.FromRgb(242, 242, 242)), Foreground = Brushes.Black,
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"), FontSize = 13,
            Content = new Border { Background = new SolidColorBrush(Color.FromRgb(242, 242, 242)), Child = layout }
        };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0)
        };
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);

        var icon = new Grid { Width = 32, Height = 30, Margin = new Thickness(0, 1, 13, 0), VerticalAlignment = VerticalAlignment.Top };
        icon.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M14,2 Q16,-1 18,2 L31,26 Q32.5,29 29,29 L3,29 Q-0.5,29 1,26 Z"),
            Fill = new SolidColorBrush(Color.FromRgb(237, 162, 0))
        });
        icon.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M14,9 Q16,8 18,9 L17.2,19 H14.8 Z M14,23 A2,2 0 1 1 18,23 A2,2 0 1 1 14,23 Z"),
            Fill = Brushes.White
        });
        layout.Children.Add(icon);

        var body = new StackPanel();
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var endpoint = identity.Endpoint;
        body.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = previous is null
                ? Ui.F($"首次连接主机 {endpoint}，请先核对主机密钥指纹。如果无法确认，请取消连接。")
                : Ui.F($"主机 {endpoint} 的密钥已经改变，连接可能被劫持。如果无法确认，请取消连接。")
        });
        body.Children.Add(new TextBlock { Text = Ui.T("是否接受该密钥？"), Margin = new Thickness(0, 12, 0, 12) });
        var heading = new TextBlock { Text = Ui.F($"主机密钥指纹:  {identity.Algorithm}"), TextWrapping = TextWrapping.Wrap };
        body.Children.Add(heading);

        static TextBox Fingerprint(string text, string name)
        {
            var field = new TextBox
            {
                Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.Black, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                MinHeight = 0, Padding = new Thickness(0), FontFamily = new FontFamily("Consolas"), FontSize = 14
            };
            AutomationProperties.SetName(field, name);
            return field;
        }
        body.Children.Add(Fingerprint(identity.Fingerprint, Ui.T("当前主机密钥指纹")));
        if (previous is not null)
        {
            var savedLabel = new TextBlock
            {
                Text = Ui.T("原主机密钥指纹"), Foreground = Brushes.DimGray, Margin = new Thickness(0, 6, 0, 0),
                Visibility = Visibility.Collapsed
            };
            body.Children.Add(savedLabel);
            var saved = Fingerprint(previous, Ui.T("原主机密钥指纹"));
            saved.Foreground = Brushes.DimGray;
            saved.Visibility = Visibility.Collapsed;
            body.Children.Add(saved);
            var caption = new Run(Ui.T("查看原指纹"));
            var toggle = new Hyperlink(caption) { FontSize = 12, Foreground = Brushes.SteelBlue };
            toggle.Click += (_, _) =>
            {
                bool show = saved.Visibility != Visibility.Visible;
                savedLabel.Visibility = saved.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                caption.Text = show ? Ui.T("收起原指纹") : Ui.T("查看原指纹");
            };
            heading.Inlines.Add(new Run("     "));
            heading.Inlines.Add(toggle);
        }

        var result = HostKeyDecision.Cancel;
        void AddAction(string label, HostKeyDecision choice)
        {
            bool cancel = choice == HostKeyDecision.Cancel;
            var button = new Button
            {
                Content = label, IsDefault = cancel, IsCancel = cancel, MinWidth = cancel ? 76 : 92,
                Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3),
                Foreground = Brushes.Black, BorderBrush = cancel ? new SolidColorBrush(Color.FromRgb(137, 176, 212)) : new SolidColorBrush(Color.FromRgb(194, 194, 194)),
                Background = cancel ? new SolidColorBrush(Color.FromRgb(234, 243, 251)) : Brushes.White
            };
            button.Click += (_, _) =>
            {
                result = choice;
                dialog.DialogResult = !cancel;
            };
            if (cancel) dialog.Loaded += (_, _) => button.Focus();
            actions.Children.Add(button);
        }
        AddAction(Ui.T("只接受本次"), HostKeyDecision.Once);
        AddAction(Ui.T("接受并保存"), HostKeyDecision.Save);
        AddAction(Ui.T("取消"), HostKeyDecision.Cancel);

        using var registration = token.Register(() => dialog.Dispatcher.InvokeAsync(() =>
        {
            if (dialog.IsVisible) dialog.Close();
        }));
        return !token.IsCancellationRequested && dialog.ShowDialog() == true && !token.IsCancellationRequested
            ? result : HostKeyDecision.Cancel;
    }
}
