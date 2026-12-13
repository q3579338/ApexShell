using System.ComponentModel;
using System.IO;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal sealed record SshKeySelection(Guid? Id, string? Path, string Label)
{
    public static SshKeySelection Managed(SshKeyInfo key) => new(key.Id, null, key.Name);
    public static SshKeySelection File(string path) => new(null, path, path);
}

internal partial class SshKeyWindow : Window
{
    private readonly SshKeyLibrary library;
    private readonly Func<Guid, int> uses;
    private readonly bool selecting;
    private readonly string importDirectory;
    private readonly Func<Window, string, Task<KeyFolderFeedback>> importFolder;
    private bool readingFolder;
    internal SshKeyInfo? SelectedKey => KeyGrid.SelectedItem as SshKeyInfo;

    internal SshKeyWindow(Window owner, SshKeyLibrary library, Func<Guid, int> uses, bool selecting,
        string importDirectory, Func<Window, string, Task<KeyFolderFeedback>> importFolder, Guid? current = null)
    {
        this.library = library;
        this.uses = uses;
        this.selecting = selecting;
        this.importDirectory = importDirectory;
        this.importFolder = importFolder;
        InitializeComponent();
        Owner = owner;
        Title = selecting ? Ui.T("选择私钥") : Ui.T("密钥管理器");
        Dismiss.Content = selecting ? Ui.T("取消") : Ui.T("关闭");
        Accept.Visibility = selecting ? Visibility.Visible : Visibility.Collapsed;
        Refresh(current);
    }

    private void Refresh(Guid? select)
    {
        var entries = library.Entries.Values.OrderBy(k => k.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        KeyGrid.ItemsSource = entries;
        KeyGrid.SelectedItem = entries.FirstOrDefault(k => k.Id == select);
        if (SelectedKey != null) KeyGrid.ScrollIntoView(SelectedKey);
        Empty.Visibility = entries.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtons();
    }

    private void UpdateButtons() => Edit.IsEnabled = Remove.IsEnabled = Accept.IsEnabled = SelectedKey != null;
    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void OpenImportMenu(object sender, RoutedEventArgs e)
    {
        Import.ContextMenu.PlacementTarget = Import;
        Import.ContextMenu.IsOpen = true;
    }

    private void ImportClicked(object sender, RoutedEventArgs e) => EditKey(null);
    private async void ImportFolderClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Ui.T("选择 FinalShell 安装目录或 conn 文件夹") };
        if (Directory.Exists(importDirectory)) dialog.InitialDirectory = importDirectory;
        if (dialog.ShowDialog(this) == true) await ReadFolderAsync(dialog.FolderName);
    }

    internal async Task ReadFolderAsync(string folder)
    {
        if (readingFolder) return;
        readingFolder = true;
        Panel.IsEnabled = false;
        var focus = SelectedKey?.Id;
        Feedback.Text = Ui.T("正在读取 FinalShell 私钥…");
        try
        {
            var result = await importFolder(this, folder);
            Feedback.Text = result.Text;
            if (selecting) focus = result.SuggestedId;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { Feedback.Text = error.Message; }
        finally
        {
            Refresh(focus);
            readingFolder = false;
            Panel.IsEnabled = true;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (readingFolder) e.Cancel = true;
    }

    private void EditClicked(object sender, RoutedEventArgs e) { if (SelectedKey != null) EditKey(SelectedKey); }
    private void EditKey(SshKeyInfo? key)
    {
        if (Dialogs.EditPrivateKey(this, library, key) is { } saved)
        {
            Refresh(saved.Id);
            Feedback.Text = "";
        }
    }
    private void DeleteClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedKey is not { } key) return;
        int count = uses(key.Id);
        string message = Ui.F($"删除密钥「{key.Name}」？");
        if (count > 0) message += Ui.F($"\n有 {count} 条连接使用这把密钥，下次登录时需要重新选择。");
        if (Dialogs.ConfirmChoice(this, message, Ui.T("删除私钥"), MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { library.Delete(key.Id); Refresh(null); Feedback.Text = ""; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Feedback.Text = error.Message; }
    }
    private void AcceptClicked(object sender, RoutedEventArgs e) { if (selecting && SelectedKey != null) DialogResult = true; }
    private void RowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source || ItemsControl.ContainerFromElement(KeyGrid, source) is not DataGridRow row ||
            row.Item is not SshKeyInfo key) return;
        e.Handled = true;
        if (selecting) { KeyGrid.SelectedItem = key; DialogResult = true; }
        else EditKey(key);
    }
}
