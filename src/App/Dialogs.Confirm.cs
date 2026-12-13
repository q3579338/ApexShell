using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SshWorkbench.Desktop;

internal static partial class Dialogs
{
    internal static MessageBoxResult ConfirmChoice(Window? owner, string message, string title,
        MessageBoxImage icon = MessageBoxImage.Question, bool allowCancel = false)
    {
        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 14) };
        var dialog = Create(owner, title, panel, 430);
        var body = new DockPanel();
        bool warning = icon == MessageBoxImage.Warning;
        body.Children.Add(new TextBlock
        {
            Text = warning ? "\uE7BA" : "\uE946", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 22,
            Foreground = (Brush)dialog.FindResource(warning ? "WarningBrush" : "AccentBrush"), Margin = new Thickness(0, 0, 12, 0)
        });
        body.Children.Add(Hint(message, "ForegroundBrush"));
        panel.Children.Add(body);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        panel.Children.Add(row);
        var fallback = allowCancel ? MessageBoxResult.Cancel : MessageBoxResult.No;
        var result = fallback;
        void Choose(MessageBoxResult choice) { result = choice; dialog.DialogResult = true; }
        void Add(string label, MessageBoxResult choice)
        {
            var button = new Button
            {
                Content = label, MinWidth = 78, MinHeight = 29, Margin = new Thickness(8, 0, 0, 0),
                IsDefault = choice == fallback, IsCancel = choice == fallback
            };
            if (choice == MessageBoxResult.Yes)
            {
                button.Style = (Style)dialog.FindResource("PrimaryButton");
                button.FontWeight = FontWeights.Bold;
            }
            if (choice == fallback) dialog.Loaded += (_, _) => button.Focus();
            button.Click += (_, _) => Choose(choice);
            row.Children.Add(button);
        }
        Add(Ui.T("是"), MessageBoxResult.Yes);
        Add(Ui.T("否"), MessageBoxResult.No);
        if (allowCancel) Add(Ui.T("取消"), MessageBoxResult.Cancel);
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Y or Key.N)) return;
            e.Handled = true;
            Choose(e.Key == Key.Y ? MessageBoxResult.Yes : MessageBoxResult.No);
        };
        dialog.ShowDialog();
        return result;
    }
}
