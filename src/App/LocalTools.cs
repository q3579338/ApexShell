using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public sealed record TerminalAppearance(string Font = "DejaVu Sans Mono", int Size = 14, int Theme = 4, string Image = "", int Opacity = 14);
public sealed record SavedCommand(string Name, string Text, string Id = "", string GroupId = "personal", bool AppendReturn = true,
    string? SourceGroupId = null, string? SourceId = null);

public sealed record DesktopPreferences(bool AutoSelect = true, bool CloseToTray = false, bool ConfirmClose = false,
    bool CloseOnConnect = true, bool CursorBlink = true, int Scrollback = 6000, bool CopyOnSelect = false,
    int RightClick = 4, int MiddleClick = 0, bool ClipboardKeys = true, bool DoubleCtrl = true, bool AltHistory = true,
    string DownloadPath = "", string ImportFolder = "", Dictionary<string, ShortcutChord>? Shortcuts = null, string XrayPath = "",
    bool ImportedFinalShellHotkeys = false, string UiLanguage = "zh-CN");

public sealed partial class LocalTools
{
    private sealed record Data(TerminalAppearance Appearance, List<SavedCommand> Snippets, List<string> History, bool RecordHistory, int AppearanceVersion = 0, DesktopPreferences? Desktop = null);
    private readonly string path;
    internal PortableVault? Vault { get; }
    internal string DataDirectory => Path.GetDirectoryName(path)!;
    private readonly string portableRoot;
    private Data data = new(new(), [], [], true);
    public TerminalAppearance Appearance => data.Appearance;
    public DesktopPreferences Preferences => data.Desktop ?? new();
    public string DownloadDirectory => string.IsNullOrEmpty(Preferences.DownloadPath)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "fsdownload") : Preferences.DownloadPath;
    public string ImportDirectory => string.IsNullOrEmpty(Preferences.ImportFolder) ? @"D:\finalshell" : Preferences.ImportFolder;
    public void SetPreferences(DesktopPreferences preferences) => Save(data with { Desktop = preferences });
    public void ApplyOptions(TerminalAppearance appearance, DesktopPreferences preferences)
    {
        var previous = Preferences;
        bool sameBindings = (previous.Shortcuts?.Count ?? 0) == (preferences.Shortcuts?.Count ?? 0)
            && (previous.Shortcuts == null || previous.Shortcuts.All(pair =>
                preferences.Shortcuts != null && preferences.Shortcuts.TryGetValue(pair.Key, out var chord) && chord == pair.Value));
        bool updateTerminal = Appearance != appearance || !sameBindings ||
            previous with { UiLanguage = preferences.UiLanguage, Shortcuts = preferences.Shortcuts } != preferences;
        Save(data with { Appearance = appearance, AppearanceVersion = 1, Desktop = preferences });
        Ui.SetLanguage(preferences.UiLanguage);
        if (previous.UiLanguage != preferences.UiLanguage) Ui.RememberLanguage(DataDirectory, preferences.UiLanguage);
        if (updateTerminal) AppearanceChanged?.Invoke();
    }
    public void RememberImportDirectory(string folder, LegacyUiOptions? source)
    {
        var root = new DirectoryInfo(folder);
        if (root.Name.Equals("conn", StringComparison.OrdinalIgnoreCase) && root.Parent != null) root = root.Parent;
        var next = Preferences with { ImportFolder = root.FullName };
        var incomingKeys = next.ImportedFinalShellHotkeys ? null : source?.Hotkeys;
        if (incomingKeys is { Count: > 0 }) next = next with
        {
            Shortcuts = ShortcutBindings.ImportFinalShell(incomingKeys, next.Shortcuts),
            ImportedFinalShellHotkeys = true
        };
        if (source != null && data.Desktop == null)
        {
            next = next with
            {
                AutoSelect = source.AutoSelect ?? next.AutoSelect, CloseOnConnect = source.CloseOnConnect ?? next.CloseOnConnect,
                ConfirmClose = source.ConfirmClose ?? next.ConfirmClose, CloseToTray = source.CloseToTray ?? next.CloseToTray
            };
            if (data.AppearanceVersion == 0)
            {
                ApplyOptions(Appearance with { Size = source.Size ?? Appearance.Size, Font = source.Font ?? Appearance.Font }, next);
                return;
            }
        }
        if (next != Preferences) SetPreferences(next);
        if (incomingKeys is { Count: > 0 }) AppearanceChanged?.Invoke();
    }
    public IReadOnlyList<SavedCommand> Snippets => library.Items;
    public IReadOnlyList<string> History => data.History;
    public bool RecordHistory => data.RecordHistory;
    public event Action? AppearanceChanged;
    public string? LoadError { get; private set; }

    public LocalTools(string directory, PortableVault? vault = null)
    {
        Vault = vault;
        portableRoot = Path.GetDirectoryName(Path.GetFullPath(directory))!;
        path = Path.Combine(directory, "local-tools" + WorkspaceFiles.Extension(vault));
        if (!File.Exists(path)) { LoadLibrary(directory); return; }
        try
        {
            data = WorkspaceFiles.Read<Data>(path, Vault);
            if (Vault != null) data = ConvertPaths(data, path => WorkspaceStore.ResolvePath(portableRoot, path)!);
            if (data.AppearanceVersion == 0 && data.Appearance is { Font: "Consolas", Size: 14, Theme: 0 or 4, Image: "" })
                data = data with { Appearance = new TerminalAppearance() };
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException or IOException or JsonException or UnauthorizedAccessException)
        {
            LoadError = Ui.T("无法读取本机终端偏好，已暂时使用默认设置。");
        }
        LoadLibrary(directory);
    }

    public void SetAppearance(TerminalAppearance settings)
    {
        Save(data with { Appearance = settings, AppearanceVersion = 1 });
        AppearanceChanged?.Invoke();
    }

    public void ClearHistory() => Save(data with { History = [] });
    public void ToggleHistory() => Save(data with { RecordHistory = !data.RecordHistory });

    public void Remember(string command)
    {
        if (!RecordHistory || command.Length == 0 || char.IsWhiteSpace(command[0])) return;
        var entries = data.History.Where(x => x != command).Prepend(command).Take(500).ToList();
        Save(data with { History = entries });
    }

    private void Save(Data updated)
    {
        if (LoadError is not null) throw new IOException(LoadError);
        var stored = Vault == null ? updated : ConvertPaths(updated, path => WorkspaceStore.StorePath(portableRoot, path)!);
        WorkspaceFiles.Write(path, stored, Vault);
        data = updated;
    }

    private static Data ConvertPaths(Data value, Func<string, string> convert) => value with
    {
        Appearance = value.Appearance with { Image = convert(value.Appearance.Image) },
        Desktop = value.Desktop is { } d ? d with
        { DownloadPath = convert(d.DownloadPath), ImportFolder = convert(d.ImportFolder), XrayPath = convert(d.XrayPath) } : null
    };

    public static string? Background(string file)
    {
        if (string.IsNullOrEmpty(file)) return null;
        if (!Path.IsPathFullyQualified(file) || file.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(file)!).DriveType == DriveType.Network)
            throw new IOException(Ui.T("请选择本机磁盘上的图片。"));
        if (!File.Exists(file)) throw new IOException(Ui.T("本机背景图片不存在。"));
        var info = new FileInfo(file);
        if (info.Length > 8 * 1024 * 1024) throw new IOException(Ui.T("请选择 8 MiB 以内的本机图片。"));
        var bytes = File.ReadAllBytes(file);
        var format = bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? "png" :
            bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) ? "jpeg" : throw new IOException(Ui.T("仅支持 PNG 和 JPEG 背景图。"));
        return $"data:image/{format};base64,{Convert.ToBase64String(bytes)}";
    }
}

internal static partial class Dialogs
{
    public static void Appearance(Window owner, LocalTools tools)
        => new OptionsWindow(tools, 4) { Owner = owner }.ShowDialog();
}
