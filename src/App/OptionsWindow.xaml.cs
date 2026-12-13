using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace SshWorkbench.Desktop;

public partial class OptionsWindow : Window
{
    private readonly LocalTools tools;
    private readonly Dictionary<string, ShortcutChord> shortcuts;
    private sealed record ShortcutRow(ShortcutDefinition Action, string Label) { public string Name => Action.Name; }
    private bool ready;
    private static readonly string[] Languages = ["zh-CN", "zh-TW", "en", "system"];
    private static readonly string[] MouseActions = ["无操作", "复制选区", "粘贴到命令输入栏", "打开命令输入栏", "显示快捷菜单", "粘贴到终端"];
    private static readonly (string Name, string Background)[] Schemes =
    [
        ("明亮白", "#FFFFFF"), ("柔和米色", "#FAF6EB"), ("深海蓝", "#13243A"), ("墨黑", "#111418"), ("经典黑", "#0E1011")
    ];

    internal OptionsWindow(LocalTools tools, int page = 0)
    {
        this.tools = tools;
        shortcuts = new(tools.Preferences.Shortcuts ?? []);
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        MasterSection.Visibility = tools.Vault == null ? Visibility.Collapsed : Visibility.Visible;
        AtLogin.IsChecked = StartsAtLogin();
        var p = tools.Preferences;
        AutoSelect.IsChecked = p.AutoSelect;
        CloseToTray.IsChecked = p.CloseToTray;
        ConfirmClose.IsChecked = p.ConfirmClose;
        CursorBlink.IsChecked = p.CursorBlink;
        Scrollback.ItemsSource = new[] { 1000, 3000, 6000, 10000, 20000, 50000 }.Append(p.Scrollback).Distinct().Order().ToArray();
        Scrollback.SelectedItem = p.Scrollback;
        CopyOnSelect.IsChecked = p.CopyOnSelect;
        ClipboardKeys.IsChecked = p.ClipboardKeys;
        DoubleCtrl.IsChecked = p.DoubleCtrl;
        AltHistory.IsChecked = p.AltHistory;
        var appearance = tools.Appearance;
        PopulateLists(Array.IndexOf(Languages, p.UiLanguage), p.RightClick, p.MiddleClick, appearance.Theme);
        FontChoice.ItemsSource = Fonts.SystemFontFamilies.Select(f => f.Source).Append("DejaVu Sans Mono")
            .Append(appearance.Font).Distinct().Order().ToArray();
        FontChoice.SelectedItem = appearance.Font;
        SizeChoice.ItemsSource = Enumerable.Range(10, 23).ToArray();
        SizeChoice.SelectedItem = appearance.Size;
        ImageAlpha.Value = appearance.Opacity;
        ImagePath.Text = appearance.Image;
        ready = true;
        Categories.SelectedIndex = Math.Clamp(page, 0, Pages.Children.Count - 1);
        UpdateImage();
        PreviewChanged(this, new RoutedEventArgs());
        Ui.Changed += LanguageChanged;
        Closed += (_, _) => Ui.Changed -= LanguageChanged;
    }

    private void LanguageChanged() =>
        PopulateLists(LanguageChoice.SelectedIndex, RightClick.SelectedIndex, MiddleClick.SelectedIndex, Themes.SelectedIndex);

    private void PopulateLists(int language, int right, int middle, int theme)
    {
        // Keep pending selections independent of the display text, including the native language names.
        LanguageChoice.ItemsSource = new[] { "简体中文", "繁體中文", "English", Ui.T("跟随系统") };
        LanguageChoice.SelectedIndex = Math.Clamp(language, 0, Languages.Length - 1);
        RightClick.ItemsSource = MiddleClick.ItemsSource = MouseActions.Select(key => Ui.T(key)).ToArray();
        RightClick.SelectedIndex = Math.Clamp(right, 0, MouseActions.Length - 1);
        MiddleClick.SelectedIndex = Math.Clamp(middle, 0, MouseActions.Length - 1);
        Themes.ItemsSource = Schemes.Select(s => Ui.T(s.Name)).ToArray();
        Themes.SelectedIndex = Math.Clamp(theme, 0, Schemes.Length - 1);
        ShowShortcuts((ShortcutTable.SelectedItem as ShortcutRow)?.Action.Id);
    }

    private void CategoryChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        for (int i = 0; i < Pages.Children.Count; i++)
            Pages.Children[i].Visibility = i == Categories.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
        Swatch.Visibility = Categories.SelectedIndex >= 4 ? Visibility.Visible : Visibility.Collapsed;
        OptionsScroller.ScrollToTop();
    }

    private void ShowShortcuts(string? selected = null)
    {
        var rows = ShortcutBindings.All.Select(a => new ShortcutRow(a, ShortcutBindings.Get(a, shortcuts).Label)).ToArray();
        ShortcutTable.ItemsSource = rows;
        ShortcutTable.SelectedItem = rows.FirstOrDefault(r => r.Action.Id == selected);
    }

    private void ShortcutSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ModifyShortcut is not null) ModifyShortcut.IsEnabled = ShortcutTable.SelectedItem is ShortcutRow;
    }

    private void TableKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || ShortcutTable.SelectedItem is null) return;
        e.Handled = true;
        EditShortcut(sender, e);
    }

    private void EditRowDoubleClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(ShortcutTable, source) is ListBoxItem)
            EditShortcut(sender, e);
    }

    internal string? SetShortcut(ShortcutDefinition action, ShortcutChord chord)
    {
        if (ShortcutBindings.Validate(action, chord, shortcuts) is { } problem) return problem;
        if (action.Default == chord) shortcuts.Remove(action.Id);
        else shortcuts[action.Id] = chord;
        ShowShortcuts(action.Id);
        return null;
    }

    private void EditShortcut(object sender, RoutedEventArgs e)
    {
        if (ShortcutTable.SelectedItem is not ShortcutRow row) return;
        var chord = ShortcutBindings.Get(row.Action, shortcuts);
        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
        var dialog = new Window { Title = Ui.T("修改快捷键"), Owner = this, Width = 436, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Content = panel };
        var input = new TextBox { Text = chord.Label, IsReadOnly = true, Margin = new Thickness(0, 12, 0, 5),
            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), FontSize = 16, Padding = new Thickness(10, 8, 10, 8) };
        var error = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, MinHeight = 29 };
        panel.Children.Add(new TextBlock { Text = Ui.F($"为「{row.Name}」按下新的组合键"), TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold, FontSize = 14 });
        panel.Children.Add(input);
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var reset = new Button { Content = Ui.T("恢复默认") };
        var clear = new Button { Content = Ui.T("清除") };
        var ok = new Button { Content = Ui.T("确定"), IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
        var cancel = new Button { Content = Ui.T("取消"), IsCancel = true };
        foreach (var button in new[] { reset, clear, ok, cancel })
        { button.Margin = new Thickness(6, 0, 0, 0); button.MinWidth = 64; buttons.Children.Add(button); }
        panel.Children.Add(buttons);
        void Preview(ShortcutChord value)
        {
            chord = value;
            input.Text = value.Label;
            error.Text = ShortcutBindings.Validate(row.Action, value, shortcuts) ?? "";
            ok.IsEnabled = error.Text.Length == 0;
        }
        input.PreviewKeyDown += (_, key) =>
        {
            if (key.Key == Key.Escape || key.Key == Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift) return;
            key.Handled = true;
            var value = ShortcutChord.From(key);
            if (value.VirtualKey is not (16 or 17 or 18 or >= 160 and <= 165)) Preview(value);
        };
        reset.Click += (_, _) => Preview(row.Action.Default);
        clear.Click += (_, _) => Preview(default);
        ok.Click += (_, _) => { if (SetShortcut(row.Action, chord) is null) dialog.DialogResult = true; };
        dialog.Loaded += (_, _) => input.Focus();
        dialog.ShowDialog();
    }

    private void PreviewChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        int index = Math.Clamp(Themes.SelectedIndex, 0, Schemes.Length - 1);
        Sample.FontFamily = new FontFamily((FontChoice.SelectedItem as string ?? "Consolas") + ", Consolas, Microsoft YaHei UI");
        Sample.FontSize = SizeChoice.SelectedItem as int? ?? 14;
        // Follow the foreground, cursor and ANSI colors used by Terminal/terminal.js.
        static Brush SwatchBrush(string color) => (Brush)new BrushConverter().ConvertFromString(color)!;
        PreviewSurface.Background = SwatchBrush(Schemes[index].Background);
        Sample.Foreground = SwatchBrush(index < 2 ? "#1D3048" : index == 4 ? "#7C8FA4" : "#DCE7FB");
        Prompt.Foreground = NextPrompt.Foreground = SwatchBrush(index < 2 ? "#087956" : index == 4 ? "#5EB83C" : "#74DFA8");
        FolderSample.Foreground = SwatchBrush(index < 2 ? "#1D54C3" : index == 4 ? "#359DDF" : "#82B5FF");
        CursorSample.Foreground = SwatchBrush(index < 2 ? "#215FE1" : index == 4 ? "#708284" : "#82B9FF");
        SwatchImage.Opacity = ImageAlpha.Value / 100;
    }

    private void BrowseImage(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = Ui.T("图片") + "|*.png;*.jpg;*.jpeg", CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        ImagePath.Text = picker.FileName;
        UpdateImage();
    }

    private void ClearImage(object sender, RoutedEventArgs e) { ImagePath.Clear(); UpdateImage(); }

    private void UpdateImage()
    {
        SwatchImage.Source = null;
        Error.Text = "";
        RemoveImage.IsEnabled = ImagePath.Text.Length > 0;
        if (ImagePath.Text.Length == 0) return;
        try
        {
            _ = LocalTools.Background(ImagePath.Text);
            var image = new BitmapImage();
            using var stream = File.OpenRead(ImagePath.Text);
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 780;
            image.EndInit();
            image.Freeze();
            SwatchImage.Source = image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
        { Error.Text = ex.Message; }
    }

    private void ManageMaster(object sender, RoutedEventArgs e)
    {
        if (tools.Vault == null) return;
        try { Dialogs.ManageMaster(this, tools.DataDirectory, tools.Vault); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { Error.Text = ex.Message; }
    }

    private void SaveClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ImagePath.Text.Length > 0 && ImagePath.Text != tools.Appearance.Image && SwatchImage.Source is null)
                throw new IOException(Ui.T("无法使用该背景图片。"));
            var appearance = new TerminalAppearance(FontChoice.SelectedItem as string ?? "DejaVu Sans Mono",
                SizeChoice.SelectedItem as int? ?? 14, Themes.SelectedIndex, ImagePath.Text, (int)ImageAlpha.Value);
            tools.ApplyOptions(appearance, tools.Preferences with
            {
                UiLanguage = Languages[LanguageChoice.SelectedIndex],
                AutoSelect = AutoSelect.IsChecked == true, CloseToTray = CloseToTray.IsChecked == true,
                ConfirmClose = ConfirmClose.IsChecked == true, CursorBlink = CursorBlink.IsChecked == true,
                Scrollback = Scrollback.SelectedItem as int? ?? 6000, CopyOnSelect = CopyOnSelect.IsChecked == true,
                RightClick = RightClick.SelectedIndex, MiddleClick = MiddleClick.SelectedIndex,
                ClipboardKeys = ClipboardKeys.IsChecked == true, DoubleCtrl = DoubleCtrl.IsChecked == true,
                AltHistory = AltHistory.IsChecked == true, Shortcuts = shortcuts.Count == 0 ? null : new(shortcuts)
            });
            if (AtLogin.IsChecked == true != StartsAtLogin()) SetStartup(AtLogin.IsChecked == true);
            Error.Text = "";
            if (sender == OkButton) DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { Error.Text = ex.Message; }
    }
}
