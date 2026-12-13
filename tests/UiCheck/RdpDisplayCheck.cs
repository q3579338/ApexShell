using System.IO;
using System.Reflection;
using System.Windows.Controls;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckRdpDisplay(MainWindow owner, WorkspaceStore store, string destination)
    {
        static void CheckOutput(ServerProfile server, RdpDisplaySettings? expected)
        {
            if (server.Protocol != ProtocolKind.Rdp || server.RdpDisplay != expected)
                throw new Exception($"RDP display mismatch: expected {expected}, got {server.RdpDisplay}.");
            var lines = RemoteDesktop.Configuration(server).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            void Field(string key, int? value)
            {
                var actual = lines.SingleOrDefault(line => line.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase));
                if (actual != (value == null ? null : $"{key}:i:{value}"))
                    throw new Exception($"RDP field {key}: expected {value}, got {actual}.");
            }
            Field("screen mode id", expected?.FullScreen == true ? 2 : 1);
            Field("desktopwidth", expected?.Width);
            Field("desktopheight", expected?.Height);
            Field("dynamic resolution", expected?.Width == null ? null : 0);
        }

        var legacyPath = Path.Combine(store.DirectoryPath, "r33-profile.apx");
        JsonFile.Write(legacyPath, new
        {
            Id = Guid.NewGuid(), Name = "Legacy", Host = "legacy.invalid", Port = 3389, Username = "demo", Protocol = ProtocolKind.Rdp
        }, store.Vault);
        var legacy = JsonFile.Read<ServerProfile>(legacyPath, store.Vault)!;
        CheckOutput(legacy, null);
        var title = "办公桌面 07";
        string? firstPath = null, secondPath = null;
        var named = legacy with { Name = title };
        try
        {
            RemoteDesktop.Open(named, store.DirectoryPath, info =>
            {
                firstPath = info.ArgumentList.Single();
                if (Path.GetFileName(firstPath) != title + ".rdp" || !File.Exists(firstPath))
                    throw new Exception("mstsc did not get a readable connection title.");
                RemoteDesktop.Open(named, store.DirectoryPath, other =>
                {
                    secondPath = other.ArgumentList.Single();
                    if (Path.GetDirectoryName(firstPath) == Path.GetDirectoryName(secondPath) || !File.Exists(firstPath) ||
                        Path.GetFileName(secondPath) != title + ".rdp" || !File.Exists(secondPath))
                        throw new Exception("Same-name RDP launches collided.");
                    return null;
                });
                throw new Exception("Expected launch failure.");
            });
        }
        catch (IOException) when (secondPath != null) { }
        if (secondPath == null || Directory.Exists(Path.GetDirectoryName(firstPath)) || Directory.Exists(Path.GetDirectoryName(secondPath)))
            throw new Exception("RDP failure left temporary files.");
        foreach (var example in new[] { "../a:b\\c", "NUL.txt", "COM1", " . ", "desk.rdp", new string('x', 79) + "😀" })
        {
            var name = RemoteDesktop.DesktopFileName(example);
            if (RemoteFiles.LocalChild("", name) != name || name.Length > 85 || name.EndsWith(".rdp.rdp") || name.Contains('�'))
                throw new Exception("Invalid RDP filename.");
        }
        Console.WriteLine("PASS readable mstsc titles, simultaneous duplicate names, invalid names and launch failure cleanup.");
        CheckOutput(legacy with { RdpDisplay = new(8192, 200) }, new(8192, 200));
        foreach (var size in new RdpDisplaySettings[] { new(199, 900), new(1600, 8193), new(1600, null), new(null, 900) })
        {
            try { RemoteDesktop.Configuration(legacy with { RdpDisplay = size }); }
            catch (ArgumentException) { continue; }
            throw new Exception($"Invalid stored RDP size exported: {size}.");
        }

        const string host = "desktop.invalid";
        const string preset = "1920 × 1080";
        static bool Editable(TextBox box) => box.IsEnabled && !box.IsReadOnly;
        async Task<ServerProfile> Save(ServerProfile? previous, Action<ServerEditor> change)
        {
            var dialog = NextDialog<ServerEditor>(owner, Ui.T(previous == null ? "新建连接" : "编辑连接"), w =>
            {
                change(w);
                Press(w.Accept);
                if (w.IsVisible) throw new Exception("RDP editor did not save: " + w.Error.Text);
            });
            if (previous == null) Click(owner, "NewConnection");
            else typeof(MainWindow).GetMethod("EditServer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, [previous]);
            await dialog;
            var saved = store.Load().Servers.Single(s => s.Host == host);
            if (previous != null && saved.Id != previous.Id) throw new Exception("RDP edit replaced the connection.");
            return saved;
        }

        var profile = await Save(null, w =>
        {
            if (w.RdpDisplayPanel.IsVisible) throw new Exception("New SSH connection exposed RDP display controls.");
            w.Protocol.SelectedIndex = 1;
            w.ProfileName.Text = "Windows 桌面";
            w.Host.Text = host;
            w.Username.Text = "demo";
            w.UpdateLayout();
            if (!w.RdpDisplayPanel.IsVisible || !w.Resolution.IsVisible || !w.RdpFullScreen.IsVisible ||
                w.Resolution.SelectedIndex != 0 || w.Resolution.SelectedItem as string != Ui.T("系统默认") ||
                w.RdpFullScreen.IsChecked != false || w.Port.Text != "3389")
                throw new Exception("New RDP connection did not start with system defaults.");
            w.Resolution.SelectedItem = preset;
            if (w.RdpWidth.Text != "1920" || w.RdpHeight.Text != "1080" || Editable(w.RdpWidth) || Editable(w.RdpHeight))
                throw new Exception("RDP preset did not show fixed dimensions.");
        });
        CheckOutput(profile, new(1920, 1080));

        profile = await Save(profile, w =>
        {
            if (w.Resolution.SelectedItem as string != preset) throw new Exception("RDP preset did not reopen.");
            w.Resolution.SelectedIndex = w.Resolution.Items.Count - 1;
            if (w.Resolution.SelectedItem as string != Ui.T("自定义") || !Editable(w.RdpWidth) || !Editable(w.RdpHeight))
                throw new Exception("Custom RDP dimensions are not editable.");
            foreach (var (width, height) in new[] { ("", "900"), ("1600", ""), ("abc", "900"), ("1600", "1.5"),
                ("199", "900"), ("8193", "900"), ("1600", "199"), ("1600", "8193") })
            {
                w.RdpWidth.Text = width;
                w.RdpHeight.Text = height;
                Press(w.Accept);
                if (!w.IsVisible || w.Categories.SelectedIndex != 0 || string.IsNullOrWhiteSpace(w.Error.Text))
                    throw new Exception($"Missing RDP validation for '{width}' × '{height}'.");
            }
            w.RdpWidth.Text = "1537";
            w.RdpHeight.Text = "967";
            w.RdpFullScreen.IsChecked = true;
            w.Resolution.SelectedItem = preset;
            w.Resolution.SelectedItem = Ui.T("自定义");
            if (w.RdpWidth.Text != "1537" || w.RdpHeight.Text != "967")
                throw new Exception("Switching RDP presets discarded the custom draft.");
        });
        CheckOutput(profile, new(1537, 967, true));

        profile = await Save(profile, w =>
        {
            if (w.Resolution.SelectedItem as string != Ui.T("自定义") || w.RdpWidth.Text != "1537" ||
                w.RdpHeight.Text != "967" || w.RdpFullScreen.IsChecked != true)
                throw new Exception("Custom RDP dimensions or full screen did not reopen.");
            w.RdpDisplayPanel.BringIntoView();
            Capture(w, Path.Combine(destination, "rdp-display.png"));
            w.Resolution.SelectedIndex = 0;
        });
        CheckOutput(profile, new(FullScreen: true));
        profile = await Save(profile, w =>
        {
            if (w.Resolution.SelectedIndex != 0 || w.RdpFullScreen.IsChecked != true)
                throw new Exception("Full screen without a fixed size did not reopen.");
            w.RdpFullScreen.IsChecked = false;
        });
        CheckOutput(profile, null);
        profile = await Save(profile, w =>
        {
            w.Resolution.SelectedItem = Ui.T("自定义");
            w.RdpWidth.Text = "200";
            w.RdpHeight.Text = "8192";
        });
        CheckOutput(profile, new(200, 8192));
        profile = await Save(profile, w =>
        {
            w.RdpWidth.Clear();
            w.Protocol.SelectedIndex = 0;
            w.UpdateLayout();
            if (w.RdpDisplayPanel.IsVisible || !w.Password.IsVisible || w.Port.Text != "22")
                throw new Exception("Switching from RDP did not restore SSH controls.");
        });
        if (profile.Protocol != ProtocolKind.Ssh || profile.RdpDisplay != null)
            throw new Exception("SSH retained RDP settings or validated hidden dimensions.");
        Console.WriteLine("PASS RDP editor create/edit, presets, custom validation and bounds, full screen, defaults, SSH conversion, legacy profile and .rdp output.");
    }
}
