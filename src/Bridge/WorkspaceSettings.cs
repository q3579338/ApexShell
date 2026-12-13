using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ApexShell.Bridge;

internal sealed partial class WorkspaceHost
{
    private void MoveServers(JsonElement args)
    {
        var ids = args.GetProperty("ids").EnumerateArray().Select(x => x.GetGuid()).ToHashSet();
        var destination = Id(args, "groupId");
        var next = Workspace.Copy();
        if (destination != null && next.Groups.All(g => g.Id != destination))
            throw new ArgumentException("目标分组不存在。");
        if (ids.Count == 0 || next.Servers.Count(s => ids.Contains(s.Id)) != ids.Count)
            throw new ArgumentException("选中的连接已更改，请重新选择。");
        for (var i = 0; i < next.Servers.Count; i++)
            if (ids.Contains(next.Servers[i].Id)) next.Servers[i] = next.Servers[i] with { GroupId = destination };
        Commit(next);
    }

    // Maintain the same property names and key codes as LocalTools in the Windows client.
    // Only send the fields the renderer needs. History, path settings and snippets stay private.
    private const string OptionsFile = "local-tools.apx";
    private static readonly string[] ShortcutNames = ["copy","paste","find","fullscreen","reconnect","previous",
        "next","close","manager","quick","newWindow"];
    private sealed record Binding(int VirtualKey, int Modifiers);
    private sealed record Preferences(string Font = "DejaVu Sans Mono", int Size = 14, int Theme = 4,
        int Scrollback = 6000, bool CursorBlink = true, bool CopyOnSelect = false, int RightClick = 4,
        int MiddleClick = 0, bool DoubleCtrl = true, bool AltHistory = true, bool ConfirmClose = false,
        Dictionary<string, Binding>? Shortcuts = null, string UiLanguage = "zh-CN");

    private JsonObject ToolsData()
    {
        var file = Path.Combine(Current.Store.DirectoryPath, OptionsFile);
        if (!File.Exists(file)) return new JsonObject();
        var bytes = Vault.Unprotect(File.ReadAllBytes(file), OptionsFile);
        try { return JsonNode.Parse(bytes)?.AsObject() ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static Preferences Sanitize(Preferences p)
    {
        var keys = new Dictionary<string, Binding>();
        foreach (var key in ShortcutNames)
        {
            if (p.Shortcuts?.GetValueOrDefault(key) is { VirtualKey: >= 0 and <= 254, Modifiers: >= 0 and <= 7 } b)
                keys[key] = b;
        }
        return p with
        {
            Font = !string.IsNullOrWhiteSpace(p.Font) && p.Font.Length <= 100 &&
                !p.Font.Any(char.IsControl) ? p.Font : "DejaVu Sans Mono",
            Size = Math.Clamp(p.Size, 8, 48), Theme = Math.Clamp(p.Theme, 0, 4),
            Scrollback = Math.Clamp(p.Scrollback, 100, 50000),
            RightClick = Math.Clamp(p.RightClick, 0, 5), MiddleClick = Math.Clamp(p.MiddleClick, 0, 5),
            UiLanguage = p.UiLanguage is "zh-TW" or "en" or "system" ? p.UiLanguage : "zh-CN",
            Shortcuts = keys
        };
    }

    private Preferences? ReadOptions()
    {
        try
        {
            var root = ToolsData();
            var view = root["Appearance"]?.AsObject();
            var d = root["Desktop"]?.Deserialize<Preferences>() ?? new();
            return Sanitize(d with
            {
                Font = view?["Font"]?.GetValue<string>() ?? "DejaVu Sans Mono",
                Size = view?["Size"]?.GetValue<int>() ?? 14,
                Theme = view?["Theme"]?.GetValue<int>() ?? 4
            });
        }
        catch (Exception e) when (e is JsonException or CryptographicException or IOException or InvalidOperationException or UnauthorizedAccessException or InvalidDataException or FormatException)
        { return null; }
    }

    private void SaveOptions(JsonElement args)
    {
        if (ReadOptions() is null) throw new InvalidDataException("原终端设置无法读取，已保留原文件。");
        var prefs = Sanitize(args.Deserialize<Preferences>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("请检查终端设置。"));
        var root = ToolsData();
        root["History"] ??= new JsonArray();
        root["Snippets"] ??= new JsonArray();
        root["RecordHistory"] ??= true;
        root["AppearanceVersion"] = 1;
        var appearance = (root["Appearance"] ??= new JsonObject()).AsObject();
        var desktop = (root["Desktop"] ??= new JsonObject()).AsObject();
        foreach (var pair in JsonSerializer.SerializeToNode(prefs)!.AsObject())
        {
            if (pair.Key == "Shortcuts")
            {
                var dict = (desktop["Shortcuts"] ??= new JsonObject()).AsObject();
                foreach (var name in ShortcutNames) dict.Remove(name);
                foreach (var entry in pair.Value!.AsObject()) dict[entry.Key] = entry.Value?.DeepClone();
            }
            else (pair.Key is "Font" or "Size" or "Theme" ? appearance : desktop)[pair.Key] = pair.Value?.DeepClone();
        }
        SaveProtected(OptionsFile, root);
    }

    private void SaveProtected<T>(string filename, T value)
    {
        var path = Path.Combine(Current.Store.DirectoryPath, filename);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        var plain = JsonSerializer.SerializeToUtf8Bytes(value);
        try
        {
            var encrypted = Vault.Protect(plain, filename);
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(encrypted);
                file.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
            else File.Move(temp, path);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
