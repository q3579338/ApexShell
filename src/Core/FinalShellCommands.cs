using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SshWorkbench.Core;

public sealed record LegacyShortcut(string Id, string Name, string Text, bool AppendReturn);
public sealed record LegacyCommandGroup(string Id, string Name, List<LegacyShortcut> Items);
public readonly record struct LegacyKeyStroke(int KeyCode, int Modifiers);
public sealed record LegacyUiOptions(int? Size = null, string? Font = null, bool? AutoSelect = null,
    bool? CloseOnConnect = null, bool? ConfirmClose = null, bool? CloseToTray = null,
    IReadOnlyDictionary<string, LegacyKeyStroke>? Hotkeys = null);
public sealed record LegacyCommandSet(List<LegacyCommandGroup> Groups, string Selected, int SidebarWidth, int BottomHeight,
    int Skipped, bool HasConfiguration, LegacyUiOptions? Options = null)
{
    public int Count => Groups.Sum(group => group.Items.Count);
}

public static class FinalShellCommands
{
    private static string Field(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => ""
        };
    }

    private static long Number(JsonElement item, string field) =>
        long.TryParse(Field(item, field), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static Dictionary<string, LegacyKeyStroke>? ReadHotkeys(JsonElement root)
    {
        if (!root.TryGetProperty("hotkeys2", out var keys) || keys.ValueKind != JsonValueKind.Object) return null;
        var parsed = new Dictionary<string, LegacyKeyStroke>();
        foreach (var field in keys.EnumerateObject())
        {
            string? action = field.Name switch
            {
                "100" => "copy", "110" => "paste", "120" => "find", "140" => "fullscreen", "141" => "reconnect",
                "301" => "previous", "302" => "next", "303" => "close", "401" => "manager", _ => null
            };
            if (action != null && int.TryParse(Field(field.Value, "key_code"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int key) &&
                int.TryParse(Field(field.Value, "modifiers"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int modifiers))
                parsed[action] = new(key, modifiers);
        }
        return parsed.Count > 0 ? parsed : null;
    }

    private static string StableId(JsonElement item, string fallback)
    {
        string id = Field(item, "id");
        if (string.IsNullOrWhiteSpace(id))
            id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fallback)));
        return "fs:" + id;
    }

    public static LegacyCommandSet Read(string folder)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(folder));
        if (directory.Name.Equals("conn", StringComparison.OrdinalIgnoreCase) && directory.Parent is { } parent)
            directory = parent;
        var file = new FileInfo(Path.Combine(directory.FullName, "config.json"));
        if (!file.Exists) return new([], "", 0, 0, 0, false);
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > 64L * 1024 * 1024)
            throw new InvalidDataException(CoreMessages.T("快捷命令主配置包含链接或超过 64 MiB。"));
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException(CoreMessages.T("无法识别 FinalShell 主配置。"));
        root.TryGetProperty("layout", out var layout);
        int width = (int)Math.Clamp(Number(layout, "left_side_width"), 0, 420);
        int height = (int)Math.Clamp(Number(layout, "center_bottom_height"), 0, 720);
        string selected = Field(root, "selected_cmd_group");
        if (selected.Length > 0) selected = "fs:" + selected;
        int skipped = 0;
        List<LegacyCommandGroup> groups = [];
        if (root.TryGetProperty("quick_commands", out var library) && library.ValueKind == JsonValueKind.Array)
        {
            int ordinal = 0;
            foreach (var group in library.EnumerateArray().OrderBy(x => Number(x, "order")))
            {
                if (Number(group, "delete_time") > 0) continue;
                if (group.ValueKind != JsonValueKind.Object || !group.TryGetProperty("commands", out var commands) ||
                    commands.ValueKind != JsonValueKind.Array) { skipped++; continue; }
                var name = Field(group, "name");
                ordinal++;
                if (string.IsNullOrWhiteSpace(name)) name = $"分组 {ordinal}";
                var identifier = StableId(group, $"{ordinal}\n{name}");
                List<LegacyShortcut> items = [];
                int index = 0;
                foreach (var item in commands.EnumerateArray().OrderBy(x => Number(x, "order")))
                {
                    index++;
                    if (Number(item, "delete_time") > 0) continue;
                    var title = Field(item, "name");
                    var body = Field(item, "command");
                    if (string.IsNullOrWhiteSpace(body) || body.Length > 1024 * 1024 ||
                        body.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) { skipped++; continue; }
                    if (string.IsNullOrWhiteSpace(title)) title = $"命令 {index}";
                    var id = StableId(item, $"{identifier}\n{index}\n{title}\n{body}");
                    items.Add(new LegacyShortcut(id, title, body, Field(item, "append_cr") is not ("false" or "0")));
                }
                groups.Add(new LegacyCommandGroup(identifier, name, items));
            }
        }
        bool? Flag(string key) => Field(root, key) switch { "true" or "1" => true, "false" or "0" => false, _ => null };
        var size = Number(root, "font_size");
        // Only known font names are mapped. Never load a font path from an imported profile.
        string? font = Field(root, "en_font_name").ToLowerInvariant() switch
        {
            "dejavusansmono.ttf" or "dejavu sans mono" => "DejaVu Sans Mono",
            "consola.ttf" or "consolas" => "Consolas",
            "cascadia mono" or "cascadiamono.ttf" => "Cascadia Mono",
            _ => null
        };
        var options = new LegacyUiOptions(size is >= 10 and <= 32 ? (int)size : null, font, Flag("auto_select_tab"),
            Flag("close_window_after_connect"), Flag("confirm_close"), Flag("close_to_tray"), ReadHotkeys(root));
        return new(groups, selected, width, height, skipped, true, options);
    }
}
