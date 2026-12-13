using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SshWorkbench.Desktop;

// Review inside the command area. Creating a native modal window stalls every WebView on the dispatcher.
internal partial class CommandReview : UserControl
{
    private readonly string[] local, others;
    private Action<bool,bool>? dispatch;
    internal event Action? Dismissed;

    internal CommandReview(string[] local, string[] others, string text, bool append, Action<bool,bool> dispatch)
    {
        this.local = local;
        this.others = others;
        this.dispatch = dispatch;
        InitializeComponent();
        CompareOutput.Content = Ui.T("对比本次回显");
        CompareOutput.ToolTip = Ui.T("仅在本机读取终端回显，不重复执行命令。");
        OtherWindows.Content = Ui.F($"包含其他窗口的 {others.Length} 个在线 SSH 会话");
        OtherWindows.Visibility = others.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Command.Text = text;
        Ending.Text = append ? Ui.T("末尾带回车。") : Ui.T("末尾不追加回车。");
        Confirm.Content = Ui.T("确认发送");
        Cancel.Content = Ui.T("取消");
        RefreshTargets();
        Loaded += (_, _) => Cancel.Focus();
    }

    private void RefreshTargets()
    {
        var targets = OtherWindows.IsChecked == true ? local.Concat(others).ToArray() : local;
        Heading.Text = Ui.F($"发送前，请核对命令和下方 {targets.Length} 个 SSH 会话。");
        Recipients.Text = string.Join(Environment.NewLine, targets);
        Recipients.ScrollToHome();
    }

    private void ScopeChanged(object sender, RoutedEventArgs e) => RefreshTargets();

    private void ReviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Dismiss();
    }

    private void CancelClicked(object sender, RoutedEventArgs e) => Dismiss();

    internal void Dismiss()
    {
        if (dispatch == null) return;
        dispatch = null;
        Dismissed?.Invoke();
        Dismissed = null;
    }

    private void PreventDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount > 1) e.Handled = true;
    }

    private void ConfirmClicked(object sender, RoutedEventArgs e)
    {
        var send = dispatch;
        Dismiss();
        send?.Invoke(OtherWindows.IsChecked == true, CompareOutput.IsChecked == true);
    }
}
