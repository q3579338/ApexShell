using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Navigation;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static void CheckAbout(MainWindow owner, string destination)
    {
        const string repository = "https://github.com/q3579338/ApexShell";
        var version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0];
        var language = Ui.Language;
        var title = Ui.T("关于 ApexShell");
        var item = owner.MainMenuButton.ContextMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, title));
        var next = NextDialog<AboutWindow>(owner, title, dialog =>
        {
            var opened = new List<string>();
            dialog.OpenBrowser = uri => opened.Add(uri.AbsoluteUri);
            if (string.IsNullOrWhiteSpace(version) || dialog.VersionText.Text != version || dialog.Logo.Source == null ||
                !dialog.Dismiss.IsCancel || dialog.Fallback.IsVisible)
                throw new Exception("Incorrect About version, icon, Escape action or initial link state.");

            static string Caption(Hyperlink link) => new TextRange(link.ContentStart, link.ContentEnd).Text.Trim();
            foreach (var (code, heading, license, source, releases) in new[]
            {
                ("zh-CN", "关于 ApexShell", "MIT 许可证", "GitHub 仓库", "版本发布页"),
                ("zh-TW", "關於 ApexShell", "MIT 授權條款", "GitHub 儲存庫", "版本發布頁"),
                ("en", "About ApexShell", "MIT License", "GitHub repository", "Releases")
            })
            {
                Ui.SetLanguage(code);
                dialog.UpdateLayout();
                if (dialog.Title != heading || !Equals(item.Header, heading) || dialog.License.Text != license ||
                    Caption(dialog.Repository) != source || Caption(dialog.Releases) != releases)
                    throw new Exception($"About translation failed for {code}.");
                Capture(dialog, Path.Combine(destination, $"about-{code}.png"));
            }

            static void Navigate(Hyperlink link)
            {
                var request = new RequestNavigateEventArgs(link.NavigateUri, "") { RoutedEvent = Hyperlink.RequestNavigateEvent };
                link.RaiseEvent(request);
                if (!request.Handled) throw new Exception("About did not handle link navigation.");
            }
            Navigate(dialog.Repository);
            Navigate(dialog.Releases);
            if (!opened.SequenceEqual([repository, repository + "/releases"]) || dialog.Fallback.IsVisible)
                throw new Exception("About links did not target the repository and releases.");

            dialog.OpenBrowser = _ => throw new Win32Exception(1155);
            Navigate(dialog.Releases);
            dialog.UpdateLayout();
            if (!dialog.Address.IsVisible || !dialog.Address.IsReadOnly || dialog.Address.SelectedText != repository + "/releases")
                throw new Exception("Browser failure did not expose a selectable address.");
            Capture(dialog, Path.Combine(destination, "about-browser-error.png"));
            dialog.Close();
        });
        try
        {
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            if (!next.IsCompleted) throw new Exception("The About menu did not open a modal dialog.");
            next.GetAwaiter().GetResult();
        }
        finally { Ui.SetLanguage(language); }
        Console.WriteLine($"PASS About ApexShell {version}, three languages, GitHub links and copy fallback with a simulated browser.");
    }
}
