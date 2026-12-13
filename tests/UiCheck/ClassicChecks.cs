using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using SshWorkbench.Desktop;
using SshWorkbench.Core;

internal static partial class Program
{
    private static void CheckImportHotkeys(string data)
    {
        var source = Directory.CreateDirectory(Path.Combine(data, "input-hotkeys"));
        File.WriteAllText(Path.Combine(source.FullName, "config.json"), """
        {"hotkeys2":{"100":{"key_code":86,"modifiers":192},"110":{"key_code":67,"modifiers":192},
          "301":{"key_code":91,"modifiers":512},"302":{"key_code":93,"modifiers":512},
          "303":{"key_code":114,"modifiers":0},"401":{"key_code":115,"modifiers":0},
          "141":{"key_code":0,"modifiers":0},"140":{"key_code":49,"modifiers":512},
          "120":{"key_code":70,"modifiers":8192},"999":{"key_code":88,"modifiers":512}}}
        """);
        var incoming = FinalShellCommands.Read(source.FullName).Options!;
        var destination = Path.Combine(data, "saved-hotkeys");
        var local = new LocalTools(destination);
        var manager = new ShortcutChord(119, ModifierKeys.None);
        local.SetPreferences(local.Preferences with { Shortcuts = new() { ["manager"] = manager } });
        local.RememberImportDirectory(source.FullName, incoming);
        var imported = new LocalTools(destination);
        var keys = ShortcutBindings.Map(imported.Preferences);
        if (keys[new ShortcutChord(219, ModifierKeys.Alt).Code] != "previous" ||
            keys[new ShortcutChord(221, ModifierKeys.Alt).Code] != "next" || keys[manager.Code] != "manager" ||
            keys[new ShortcutChord(114, ModifierKeys.None).Code] != "close" ||
            keys[new ShortcutChord(86, ModifierKeys.Control | ModifierKeys.Shift).Code] != "copy" ||
            keys[new ShortcutChord(67, ModifierKeys.Control | ModifierKeys.Shift).Code] != "paste" ||
            keys[new ShortcutChord(49, ModifierKeys.Alt).Code] != "tab1" || keys.ContainsKey(13) ||
            keys[new ShortcutChord(70, ModifierKeys.Control | ModifierKeys.Shift).Code] != "find")
            throw new Exception("FinalShell key translation, local precedence or conflict handling failed.");
        imported.ApplyOptions(imported.Appearance, imported.Preferences with { Shortcuts = null });
        imported.RememberImportDirectory(source.FullName, incoming);
        if (!new LocalTools(destination).Preferences.ImportedFinalShellHotkeys || imported.Preferences.Shortcuts != null)
            throw new Exception("Reimport changed a user's restored default shortcuts.");
        Console.WriteLine("PASS FinalShell hotkeys2: nine recognized actions, swapped clipboard bindings, Java bracket keys, reserved and unsupported combinations, existing local shortcut and user reset across reimport.");
    }

    private static async Task CheckOptions(MainWindow owner, LocalTools local, string data, string destination, WebView2 view)
    {
        CheckImportHotkeys(data);
        var sampleData = Path.Combine(data, "import-options");
        var sample = new LocalTools(sampleData);
        var root = Path.Combine(data, "app");
        var incoming = new LegacyUiOptions(18, "DejaVu Sans Mono", false, false, true, false);
        sample.RememberImportDirectory(Path.Combine(root, "conn"), incoming);
        var migrated = new LocalTools(sampleData);
        if (migrated.Appearance.Size != 18 || migrated.Preferences is not { AutoSelect: false, CloseOnConnect: false, ConfirmClose: true } ||
            migrated.ImportDirectory != root) throw new Exception("Folder selection or initial options not saved.");
        migrated.ApplyOptions(migrated.Appearance with { Size = 17 }, migrated.Preferences with { AutoSelect = true });
        migrated.RememberImportDirectory(root, incoming);
        var retained = new LocalTools(sampleData);
        if (retained.Appearance.Size != 17 || !retained.Preferences.AutoSelect) throw new Exception("Reimport replaced custom settings.");
        Console.WriteLine("PASS import directory normalization and UI preference migration without overwriting local changes.");
        var appearance = local.Appearance;
        var saved = local.Preferences;
        if (await view.ExecuteScriptAsync("terminal.options.fontFamily.includes('DejaVu Sans Mono') && Array.from(document.fonts).some(f => f.family.includes('DejaVu') && f.status === 'loaded')") != "true")
            throw new Exception("Embedded terminal font did not load.");
        var dialog = new OptionsWindow(local) { Owner = owner, ShowInTaskbar = false };
        try
        {
            dialog.Show();
            await Task.Delay(160);
            Capture(dialog, Path.Combine(destination, "options-125.png"));
            if (dialog.Categories.Items.Count != 7 || dialog.AutoSelect.IsChecked != true ||
                dialog.CloseToTray.IsChecked != false || dialog.ConfirmClose.IsChecked != false) throw new Exception("General options defaults.");
            for (int i = 0; i < dialog.Categories.Items.Count; i++)
            {
                dialog.Categories.SelectedIndex = i;
                dialog.UpdateLayout();
                if (!dialog.Pages.Children[i].IsVisible || dialog.Pages.Children.Cast<UIElement>().Count(v => v.IsVisible) != 1)
                    throw new Exception($"Cannot select category {i}.");
            }
            dialog.Categories.SelectedIndex = 3;
            dialog.UpdateLayout();
            if (dialog.ShortcutTable.Items.Count != ShortcutBindings.All.Length || dialog.ModifyShortcut.IsEnabled)
                throw new Exception("Shortcut table defaults invalid.");
            var operation = FindHeading(dialog.ShortcutTable, "终端 - 复制");
            var gesture = FindHeading(dialog.ShortcutTable, "Ctrl + Shift + C");
            if (operation is null || gesture is null || operation.ActualWidth < 76 || gesture.ActualWidth < 115 ||
                gesture.TranslatePoint(new Point(), dialog.ShortcutTable).X - operation.TranslatePoint(new Point(), dialog.ShortcutTable).X < 96)
                throw new Exception("Shortcut text columns clipped on first open.");
            var manager = ShortcutBindings.All.Single(a => a.Id == "manager");
            if (dialog.SetShortcut(manager, new(0x46, ModifierKeys.Control | ModifierKeys.Shift)) is null ||
                dialog.SetShortcut(manager, new(0x31, ModifierKeys.Alt)) is null)
                throw new Exception("Shortcut conflicts should be rejected.");
            dialog.ShortcutTable.SelectedIndex = Array.IndexOf(ShortcutBindings.All, manager);
            Capture(dialog, Path.Combine(destination, "shortcuts.png"));
            var edit = dialog.Dispatcher.InvokeAsync(() =>
            {
                var capture = dialog.OwnedWindows.Cast<Window>().Single(w => w.Title == "修改快捷键");
                var controls = (StackPanel)capture.Content;
                var input = controls.Children.OfType<TextBox>().Single();
                input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(input)!, Environment.TickCount, Key.F8)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                if (input.Text != "F8") throw new Exception("Capture did not record F8.");
                var ok = controls.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.IsDefault);
                ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, ok));
            }, DispatcherPriority.ApplicationIdle);
            Click(dialog, "ModifyShortcut");
            await edit;
            if (new LocalTools(data).Preferences.Shortcuts?.ContainsKey("manager") == true)
                throw new Exception("Draft saved before Apply.");
            dialog.AutoSelect.IsChecked = false;
            dialog.CursorBlink.IsChecked = false;
            dialog.Scrollback.SelectedItem = 10000;
            dialog.MiddleClick.SelectedIndex = 3;
            dialog.DoubleCtrl.IsChecked = false;
            dialog.SizeChoice.SelectedItem = 16;
            Click(dialog, "ApplyButton");
            await Task.Delay(150);
            var reloaded = new LocalTools(data);
            if (reloaded.Preferences is not { AutoSelect: false, CursorBlink: false, Scrollback: 10000, MiddleClick: 3, DoubleCtrl: false } ||
                reloaded.Appearance.Size != 16 || await view.ExecuteScriptAsync("terminal.options.fontSize === 16 && !terminal.options.cursorBlink && terminal.options.scrollback === 10000") != "true")
                throw new Exception("Options did not refresh and persist.");
            if (ShortcutBindings.Get(manager, reloaded.Preferences.Shortcuts).Label != "F8" ||
                owner.ManagerMenuItem.InputGestureText != "F8" || await view.ExecuteScriptAsync("shortcutMap[119] === 'manager' && !shortcutMap[321] && !canReconnect") != "true")
                throw new Exception("Updated shortcuts did not reach the shell and main menu.");
            dialog.Hide();
            if (await view.ExecuteScriptAsync("!terminal.textarea.dispatchEvent(new KeyboardEvent('keydown', {key:'F8',code:'F8',keyCode:119,which:119,bubbles:true,cancelable:true}))") != "true")
                throw new Exception("Terminal did not intercept the edited key.");
            for (int i = 0; i < 30 && !owner.OwnedWindows.Cast<Window>().Any(w => w.Title == "连接管理器" && w.IsVisible); i++) await Task.Delay(30);
            var opened = owner.OwnedWindows.Cast<Window>().Single(w => w.Title == "连接管理器" && w.IsVisible);
            opened.Close();
            if (!owner.RunWindowShortcut("fullscreen") || owner.WindowStyle != WindowStyle.None || !owner.RunWindowShortcut("fullscreen") ||
                owner.WindowStyle == WindowStyle.None) throw new Exception("Full screen did not toggle and restore.");
            if (dialog.SetShortcut(manager, new(120, ModifierKeys.None)) != null) throw new Exception("F9 unavailable.");
            dialog.Close();
            if (ShortcutBindings.Get(manager, new LocalTools(data).Preferences.Shortcuts).Label != "F8")
                throw new Exception("Closing the options window saved an unapplied change.");
            Console.WriteLine("PASS shortcut table, edit dialog, reserved and duplicate keys, draft/apply/cancel, restart, WebView key opens manager, fullscreen restores.");
            Console.WriteLine("PASS seven options pages, embedded DejaVu Sans Mono, encrypted settings reload and live terminal updates.");
        }
        finally
        {
            dialog.Close();
            local.ApplyOptions(appearance, saved);
        }
    }
}
