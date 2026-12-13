using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace SshWorkbench.Desktop;

public partial class CommandPanel : UserControl
{
    private LocalTools? tools;
    private Action<SavedCommand>? insert;
    private bool changing;
    private SavedCommand? draftSource;
    private bool draftEdited;
    private bool loadingDraft;
    private Action<string, bool, bool>? send;
    private bool enabled;
    internal void SetConnected(bool value)
    {
        enabled = value;
        UpdateSendButtons();
    }

    private readonly Action<string> copyText;
    public CommandPanel() : this(Clipboard.SetText) { }
    internal CommandPanel(Action<string> copyText)
    {
        this.copyText = copyText;
        InitializeComponent();
    }

    internal void Bind(LocalTools source, Action<SavedCommand>? insertAction = null, Action<string, bool, bool>? sendAction = null)
    {
        if (tools == source && insert is not null) return;
        Unbind();
        tools = source;
        insert = insertAction;
        send = sendAction;
        LeftSend.Visibility = RightSend.Visibility = send is null ? Visibility.Collapsed : Visibility.Visible;
        Status.Visibility = send is null ? Visibility.Visible : Visibility.Collapsed;
        Insert.Visibility = insert is null ? Visibility.Collapsed : Visibility.Visible;
        tools.LibraryChanged += Reload;
        Ui.Changed += RefreshLanguage;
        Reload();
    }

    internal void Unbind()
    {
        Ui.Changed -= RefreshLanguage;
        if (tools is not null) tools.LibraryChanged -= Reload;
        tools = null;
        insert = null;
        send = null;
        LoadDraft(null);
    }

    private void Reload()
    {
        if (tools is null) return;
        changing = true;
        Groups.ItemsSource = tools.Groups;
        Groups.SelectedValue = tools.SelectedGroup;
        if (Groups.SelectedItem is null && tools.Groups.Count > 0) Groups.SelectedIndex = 0;
        changing = false;
        LoadItems();
    }

    private void LoadItems()
    {
        if (tools is null || changing) return;
        var group = Groups.SelectedItem as ShortcutGroup;
        string search = Search.Text.Trim();
        var items = tools.Snippets.Where(x => search.Length == 0 ? x.GroupId == group?.Id :
            x.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || x.Text.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
        Entries.ItemsSource = items;
        Entries.SelectedIndex = -1;
        Empty.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshLanguage();
        DisplayEntry();
    }

    private void RefreshLanguage()
    {
        if (tools is null) return;
        bool searching = Search.Text.Trim().Length > 0;
        Empty.Text = searching ? Ui.T("没有匹配的命令") : tools.Groups.Count == 0 ? Ui.T("通过“选项”新建命令，或导入 FinalShell 文件夹") : Ui.T("当前分组为空");
        string scope = searching ? Ui.T("搜索结果") : Ui.T("本组");
        Status.Text = Ui.F($"{tools.Groups.Count} 个分组   ·   共 {tools.Snippets.Count} 条    {scope} {Entries.Items.Count} 条");
        Preview.ToolTip = CommandParameters.Help;
        if (draftSource is null) Title.ToolTip = Ui.T("输入要发送的命令");
    }

    private void Change(Action<LocalTools> action)
    {
        if (tools is null) return;
        try { action(tools); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { MessageBox.Show(Window.GetWindow(this), ex.Message, Ui.T("命令库"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void GroupChanged(object sender, SelectionChangedEventArgs e)
    {
        if (changing || tools is null || Groups.SelectedItem is not ShortcutGroup group) return;
        Change(source => source.SelectGroup(group.Id));
        Search.Clear();
        LoadItems();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => LoadItems();
    private void EntryChanged(object sender, SelectionChangedEventArgs e) => DisplayEntry();
    private void DisplayEntry()
    {
        if (Preview is null) return;
        var item = Entries.SelectedItem as SavedCommand;
        if (send is null && !draftEdited) LoadDraft(item);
        UpdateEntryActions(item);
        UpdateSendButtons();
    }

    private void LoadDraft(SavedCommand? item)
    {
        draftSource = item;
        draftEdited = false;
        loadingDraft = true;
        try
        {
            Preview.Text = item?.Text ?? "";
            Preview.ScrollToHome();
        }
        finally { loadingDraft = false; }
        var group = tools?.Groups.FirstOrDefault(g => g.Id == item?.GroupId)?.Name;
        Title.ToolTip = item == null ? Ui.T("输入要发送的命令") : $"{group} / {item.Name}";
    }

    private void LoadSelectedClicked(object sender, RoutedEventArgs e)
    {
        if (Entries.SelectedItem is SavedCommand item) LoadDraft(item);
    }

    private void UpdateEntryActions(SavedCommand? item)
    {
        LoadSelected.IsEnabled = CopyEntry.IsEnabled = Edit.IsEnabled = Delete.IsEnabled = item is not null;
        Insert.IsEnabled = insert is not null && item is not null;
        MoveEntry.IsEnabled = item is not null && tools?.Groups.Any(g => g.Id != item.GroupId) == true;
    }

    private void UpdateSendButtons()
    {
        if (SendEdited is null || SendSelected is null) return;
        SendSelected.IsEnabled = enabled && Entries.SelectedItem is SavedCommand;
        SendEdited.IsEnabled = enabled && !string.IsNullOrWhiteSpace(Preview.Text);
    }

    private void DraftChanged(object sender, TextChangedEventArgs e)
    {
        if (!loadingDraft) draftEdited = true;
        UpdateSendButtons();
    }

    private void SendSelectedClicked(object sender, RoutedEventArgs e)
    {
        if (enabled && Entries.SelectedItem is SavedCommand item)
            send?.Invoke(item.Text, item.AppendReturn, LeftTarget.SelectedIndex == 1);
    }

    private void SendEditedClicked(object sender, RoutedEventArgs e)
    {
        if (enabled && !string.IsNullOrWhiteSpace(Preview.Text))
            send?.Invoke(Preview.Text, draftSource?.AppendReturn ?? true, RightTarget.SelectedIndex == 1);
    }

    private void GearClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SavedCommand item }) return;
        Entries.SelectedItem = item;
        EditCommand(item);
        e.Handled = true;
    }

    private void ToggleFind(object sender, RoutedEventArgs e)
    {
        Search.Visibility = Search.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        if (Search.IsVisible) { Search.Focus(); Search.SelectAll(); } else Search.Clear();
    }

    private void PanelKeys(object sender, KeyEventArgs e)
    {
        if ((e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) || (Search.IsVisible && e.Key == Key.Escape))
        { ToggleFind(sender, e); e.Handled = true; }
    }

    private void ChooseForMenu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list) return;
        if (e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(list, origin) is ListBoxItem row)
            row.IsSelected = true;
        else if (list == Entries) list.SelectedIndex = -1;
    }

    private void CommandMenuOpened(object sender, RoutedEventArgs e)
    {
        var item = Entries.SelectedItem as SavedCommand;
        UpdateEntryActions(item);
        MoveEntry.Items.Clear();
        if (item is not null && tools is not null)
        {
            foreach (var group in tools.Groups)
            {
                var destination = new MenuItem { Header = new TextBlock { Text = group.Name }, IsEnabled = group.Id != item.GroupId };
                destination.Click += (_, _) => Change(source => source.MoveSnippet(item, group.Id));
                MoveEntry.Items.Add(destination);
            }
        }
    }

    private void CopyEntryClicked(object sender, RoutedEventArgs e)
    {
        if (Entries.SelectedItem is not SavedCommand item) return;
        try { copyText(item.Text); }
        catch (System.Runtime.InteropServices.ExternalException)
        { MessageBox.Show(Window.GetWindow(this), Ui.T("剪贴板正忙，请重试。"), Ui.T("复制命令")); }
    }

    private void CommandNameClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SavedCommand item }) return;
        Entries.SelectedItem = item;
        if (enabled) send?.Invoke(item.Text, item.AppendReturn, false);
    }

    private void CommandNamePressed(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount < 2 || sender is not Button { DataContext: SavedCommand item } ||
            !Equals(Entries.SelectedItem, item)) return;
        // The first click already activated this name. A double-click must not run it twice.
        e.Handled = true;
        if (e.ClickCount == 2 && send is null)
        {
            if (insert is null) EditCommand(item);
            else insert(item);
        }
    }

    private void EntryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is Button || Entries.SelectedItem is not SavedCommand item) return;
        if (send is null && insert is null) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        if (send is null) insert?.Invoke(item);
        else if (enabled) send(item.Text, item.AppendReturn, false);
    }

    private void InsertClicked(object sender, RoutedEventArgs e)
    {
        if (Entries.SelectedItem is SavedCommand item && insert is not null) insert(item);
    }

    private GridLength savedWidth = new(31, GridUnitType.Star);
    private void PanelSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Groups.MaxHeight = Math.Max(24, Math.Min(145, Math.Floor((ActualHeight - 60) / 48) * 24 + 2));
        bool narrow = ActualWidth < 493;
        if (narrow == (Editor.Visibility == Visibility.Collapsed)) return;
        if (narrow) savedWidth = EditorWidth.Width;
        EditorWidth.MinWidth = narrow ? 0 : 265;
        EditorWidth.Width = narrow ? new GridLength(0) : savedWidth;
        Grip.Width = new GridLength(narrow ? 0 : 5);
        Editor.Visibility = EditorDivider.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        NarrowOptions.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
    }

    private void NarrowMenu(object sender, RoutedEventArgs e)
    {
        NarrowOptions.ContextMenu = Options.ContextMenu;
        GroupMenuClicked(NarrowOptions, e);
    }

    private void GroupMenuClicked(object sender, RoutedEventArgs e)
    {
        var b = (Button)sender;
        b.ContextMenu.Placement = PlacementMode.Top;
        b.ContextMenu.PlacementTarget = b;
        b.ContextMenu.IsOpen = true;
    }

    private void AddGroupClicked(object sender, RoutedEventArgs e)
    {
        if (Dialogs.AskText(Window.GetWindow(this), Ui.T("新建文件夹"), Ui.T("名称")) is { } name)
            Change(source => source.AddGroup(name));
    }

    private void RenameGroupClicked(object sender, RoutedEventArgs e)
    {
        if (Groups.SelectedItem is ShortcutGroup group && Dialogs.AskText(Window.GetWindow(this), Ui.T("重命名分组"), Ui.T("名称"), group.Name) is { } name)
            Change(source => source.RenameGroup(group, name));
    }

    private void RemoveGroupClicked(object sender, RoutedEventArgs e)
    {
        if (Groups.SelectedItem is ShortcutGroup group && Dialogs.ConfirmChoice(Window.GetWindow(this), Ui.F($"删除空分组「{group.Name}」？"),
            Ui.T("命令分组"), MessageBoxImage.Question) == MessageBoxResult.Yes)
            Change(source => source.RemoveGroup(group));
    }

    private void NewClicked(object sender, RoutedEventArgs e) => EditCommand(null);
    private void EditClicked(object sender, RoutedEventArgs e)
    {
        if (Entries.SelectedItem is SavedCommand item) EditCommand(item);
    }

    private void EditCommand(SavedCommand? original)
    {
        var fields = new StackPanel { Margin = new Thickness(15, 10, 15, 14) };
        var dialog = new Window
        {
            Title = original is null ? Ui.T("新建快捷命令") : Ui.T("编辑快捷命令"), Owner = Window.GetWindow(this), Width = 560,
            Content = fields, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Background = System.Windows.Media.Brushes.White
        };
        var name = new TextBox { Text = original?.Name ?? "", Margin = new Thickness(0, 4, 0, 8) };
        var input = new TextBox { Text = original?.Text ?? "", AcceptsReturn = true, AcceptsTab = true,
            FontFamily = new System.Windows.Media.FontFamily("Consolas, Microsoft YaHei UI"), Height = 178,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 7) };
        var append = new CheckBox { IsChecked = original?.AppendReturn ?? true, Content = Ui.T("发送时在末尾追加回车") };
        var save = new Button { Content = Ui.T("保存"), Style = (Style)FindResource("PrimaryButton"), HorizontalAlignment = HorizontalAlignment.Right };
        var actions = new DockPanel();
        DockPanel.SetDock(save, Dock.Right);
        actions.Children.Add(save);
        actions.Children.Add(append);
        fields.Children.Add(new TextBlock { Text = Ui.T("名称") });
        fields.Children.Add(name);
        fields.Children.Add(new TextBlock { Text = CommandParameters.Help, TextWrapping = TextWrapping.Wrap });
        fields.Children.Add(input);
        fields.Children.Add(actions);
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(input.Text) ||
                input.Text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            { MessageBox.Show(dialog, Ui.T("请填写名称和有效的命令内容。")); return; }
            dialog.DialogResult = true;
        };
        if (dialog.ShowDialog() != true) return;
        var template = original ?? new SavedCommand("", "", GroupId: (Entries.SelectedItem as SavedCommand)?.GroupId ??
            (Groups.SelectedItem as ShortcutGroup)?.Id ?? "personal");
        var updated = template with { Name = name.Text.Trim(), Text = input.Text, AppendReturn = append.IsChecked == true };
        Search.Clear();
        SavedCommand? saved = null;
        Change(source => saved = source.SetSnippet(updated));
        if (saved is not null) Entries.SelectedItem = saved;
    }

    private void DeleteClicked(object sender, RoutedEventArgs e)
    {
        if (Entries.SelectedItem is not SavedCommand item || Dialogs.ConfirmChoice(Window.GetWindow(this), Ui.F($"从本机移除「{item.Name}」？"),
            Ui.T("删除快捷命令"), MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        Change(source => source.DeleteSnippet(item));
    }
}
