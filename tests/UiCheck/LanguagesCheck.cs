using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Text.Json;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckLanguages(string root, string destination)
    {
        var dir = Path.Combine(root, "languages", "Data");
        using var vault = PortableWorkspace.Create(dir, null, null).Vault;
        var store = new WorkspaceStore(dir, vault);
        var local = new LocalTools(dir, vault);
        if (Ui.Resolve("system", new CultureInfo("zh-HK")) != "zh-TW" ||
            Ui.Resolve("system", new CultureInfo("fr-FR")) != "en" || Ui.Resolve("unknown") != "zh-CN")
            throw new Exception("Language fallback failed.");
        var view = new MainWindow(store) { ShowActivated = false, ShowInTaskbar = false, Width = 1100, Height = 730 };
        view.Show();
        local.SetPreferences(local.Preferences with
        {
            Shortcuts = new() { ["manager"] = new(0x42, System.Windows.Input.ModifierKeys.Alt) }
        });
        int appearanceChanges = 0;
        local.AppearanceChanged += () => appearanceChanges++;
        var dialog = new OptionsWindow(local) { Owner = view, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            dialog.Show();
            await Task.Delay(110);
            if (dialog.LanguageChoice.SelectedIndex != 0) throw new Exception("Old workspaces must start in Simplified Chinese.");
            Capture(dialog, Path.Combine(destination, "settings-zh-125.png"));
            foreach (var (index, code, title) in new[] { (2, "en", "Settings"), (1, "zh-TW", "選項"), (0, "zh-CN", "选项") })
            {
                dialog.LanguageChoice.SelectedIndex = index;
                if (Ui.Language == code) throw new Exception("Language changed before Apply.");
                Click(dialog, "ApplyButton");
                await Task.Delay(80);
                if (dialog.Title != title || Ui.Language != code || dialog.LanguageChoice.SelectedIndex != index ||
                    new LocalTools(dir, vault).Preferences.UiLanguage != code)
                    throw new Exception($"Language {code} failed: {dialog.Title} / {Ui.Language} / {dialog.Error.Text}");
                if (index == 2)
                {
                    if (!Equals(view.WorkspaceActions.Header, "Workspace") || !Equals(view.ViewActions.Header, "View") ||
                        !Equals(view.ManagerMenuItem.Header, "Connection Manager") || !view.InventoryStatus.Text.Contains("Connections") ||
                        !Equals(view.DuplicateTab.Header, "Duplicate tab") || !Equals(dialog.ApplyButton.Content, "Apply") ||
                        Ui.F($"已创建分组「{"测试设置{0}"}」。") != "Created group “测试设置{0}”.")
                        throw new Exception("Menus, counters or protected user strings failed to update.");
                    VerifyHeading(view, "Quick Connect");
                    Capture(view, Path.Combine(destination, "home-en.png"));
                    var editorCheck = NextDialog<ServerEditor>(view, Ui.T("新建连接"), editor =>
                    {
                        editor.UpdateLayout();
                        if (editor.KeepHint.IsVisible || editor.Port.Text != "22") throw new Exception("Wrong new SSH defaults.");
                        Capture(editor, Path.Combine(destination, "editor-en.png"));
                        editor.Close();
                    });
                    Dialogs.EditServer(view, null, [new(null, Ui.T("未分组"))], null, [], vault);
                    await editorCheck;
                    for (int i = 0; i < 7; i++)
                    {
                        dialog.Categories.SelectedIndex = i;
                        dialog.UpdateLayout();
                        if (!dialog.Pages.Children[i].IsVisible) throw new Exception("Hidden settings page.");
                        Capture(dialog, Path.Combine(destination, $"settings-en-{i}.png"));
                    }
                    dialog.Width = dialog.MinWidth;
                    dialog.Height = dialog.MinHeight;
                    dialog.Categories.SelectedIndex = 0;
                    await Task.Delay(70);
                    Capture(dialog, Path.Combine(destination, "settings-small.png"));
                    dialog.Width = 752;
                    dialog.Height = 572;
                }
                if (index == 1)
                {
                    if (!Equals(view.WorkspaceActions.Header, "工作區") || !Equals(view.ViewActions.Header, "檢視") ||
                        !Equals(view.ManagerMenuItem.Header, "連線管理器") || !Ui.F($"已创建分组「{"设置{0}"}」。").Contains("设置{0}"))
                        throw new Exception("Traditional Chinese UI touched user data or did not refresh.");
                    Capture(dialog, Path.Combine(destination, "settings-tw.png"));
                }
            }
            if (appearanceChanges != 0 || local.Preferences.Shortcuts?["manager"].VirtualKey != 0x42)
                throw new Exception("Language change reloaded appearance or reset shortcuts.");
            dialog.LanguageChoice.SelectedIndex = 2;
            dialog.Close();
            if (Ui.Language != "zh-CN" || new LocalTools(dir, vault).Preferences.UiLanguage != "zh-CN")
                throw new Exception("Closing settings saved an unapplied language.");
            // A restored backup includes encrypted preferences but no unlock hint.
            local.SetPreferences(local.Preferences with { UiLanguage = "en" });
            var restored = new MainWindow(store) { ShowActivated = false, ShowInTaskbar = false };
            restored.Show();
            restored.Close();
            Ui.SetLanguage("zh-CN");
            Ui.ReadLanguage(dir);
            if (Ui.Language != "en") throw new Exception("Unlock language hint was not read.");
            var assembly = typeof(MainWindow).Assembly;
            var keys = new HashSet<string>();
            var traditional = new Dictionary<string,string>();
            foreach (var file in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Locales/") && n.EndsWith("zh-TW.json")))
            {
                using var tw = assembly.GetManifestResourceStream(file)!;
                foreach (var (key,value) in JsonSerializer.Deserialize<Dictionary<string,string>>(tw)!)
                    if (!traditional.TryAdd(key,value) && traditional[key] != value)
                        throw new Exception($"Conflicting Traditional Chinese entry {key}");
            }
            foreach (var file in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Locales/") && n.EndsWith(".en.json")))
            {
                using var stream = assembly.GetManifestResourceStream(file)!;
                foreach (var (key, value) in JsonSerializer.Deserialize<Dictionary<string,string>>(stream)!)
                {
                    if (string.IsNullOrWhiteSpace(value) || Ui.T(key) != value)
                        throw new Exception($"Conflicting or empty translation for {key} in {file}");
                    if (key.Contains("{0") && System.Text.CompositeFormat.Parse(key).MinimumArgumentCount != System.Text.CompositeFormat.Parse(value).MinimumArgumentCount)
                        throw new Exception($"Format argument mismatch in {file}: {key}");
                    keys.Add(key);
                    if (!traditional.TryGetValue(key, out var localized) || string.IsNullOrWhiteSpace(localized))
                        throw new Exception($"Missing Traditional Chinese entry {key}");
                }
            }
            if (!keys.SetEquals(traditional.Keys)) throw new Exception("Locale catalogs diverged.");
            Console.WriteLine($"PASS {keys.Count} unique bilingual catalog keys; language Apply, persistence, cancel, restored unlock hint, custom shortcut retained without appearance reload, menu refresh, seven settings pages, compact window, system fallback and opaque user data.");
        }
        finally { Ui.SetLanguage("zh-CN"); dialog.Close(); view.Close(); }
    }
}
