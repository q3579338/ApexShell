using System.Text.Json;
using ApexShell.Bridge;

internal static class ImportPreferencesChecks
{
    public static void Run()
    {
        var root = Directory.CreateTempSubdirectory("apex-preference-import-").FullName;
        try
        {
            var app = Path.Combine(root, "app");
            using var host = new WorkspaceHost(app);
            var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            JsonElement Call(string method, object? args = null) =>
                JsonSerializer.SerializeToElement(host.Handle(method, JsonSerializer.SerializeToElement(args ?? new { }, wire)), wire);
            static void Check(bool valid, string label)
            {
                if (!valid) throw new Exception("Preference import check failed: " + label);
            }
            var id = Call("workspace.create", new { name = "Preference fixtures" }).GetProperty("id").GetString()!;
            var folder = Directory.CreateDirectory(Path.Combine(root, "fixture", "conn")).FullName;
            var config = Path.Combine(root, "fixture", "config.json");
            var tools = Path.Combine(app, id, "local-tools.apx");
            var connections = Path.Combine(app, id, "connections.apx");
            var original = File.ReadAllBytes(connections);
            JsonElement Preview() => Call("import.folder", new { source = "FinalShell", path = folder, previewCommands = true });
            static bool CanImport(JsonElement preview) => preview.GetProperty("canImportSettings").GetBoolean();
            void Apply(JsonElement preview) => Call("import.apply", new
            {
                previewId = preview.GetProperty("previewId"), indexes = Array.Empty<int>(), includeSettings = true
            });

            Call("settings.save", new
            {
                size = 16, theme = 2, scrollback = 2800, opacity = 37, confirmClose = true, uiLanguage = "en",
                shortcuts = new { manager = new { virtualKey = 119, modifiers = 0 } }
            });
            var before = File.ReadAllBytes(tools);
            const string input = """
                {"font_size":18,"en_font_name":"CascadiaMono.ttf","confirm_close":false,"close_to_tray":1,
                 "hotkeys2":{"100":{"key_code":86,"modifiers":192},"110":{"key_code":67,"modifiers":3},
                   "120":{"key_code":67,"modifiers":128},"140":{"key_code":52,"modifiers":512},
                   "141":{"key_code":0,"modifiers":0},"301":{"key_code":91,"modifiers":8},
                   "302":{"key_code":61440,"modifiers":64},"303":{"key_code":119,"modifiers":0},
                   "401":{"key_code":118,"modifiers":0}}}
                """;
            File.WriteAllText(config, input);
            var preview = Preview();
            Check(CanImport(preview) && before.SequenceEqual(File.ReadAllBytes(tools)), "settings-only preview is read-only");
            Apply(preview);
            Check(original.SequenceEqual(File.ReadAllBytes(connections)) &&
                !File.Exists(Path.Combine(app, id, "command-library.apx")), "settings-only import leaves other slots unchanged");
            Call("workspace.lock");
            var settings = Call("workspace.unlock", new { id }).GetProperty("settings");
            Check(settings.GetProperty("size").GetInt32() == 18 && settings.GetProperty("font").GetString() == "Cascadia Mono" &&
                !settings.GetProperty("confirmClose").GetBoolean() && settings.GetProperty("closeToTray").GetBoolean(),
                "font and close preferences survive reopen");
            Check(settings.GetProperty("theme").GetInt32() == 2 && settings.GetProperty("scrollback").GetInt32() == 2800 &&
                settings.GetProperty("opacity").GetInt32() == 37 && settings.GetProperty("uiLanguage").GetString() == "en",
                "unrelated preferences retained");
            var keys = settings.GetProperty("shortcuts");
            bool Is(string action, int key, int modifiers) => keys.TryGetProperty(action, out var chord) &&
                chord.GetProperty("virtualKey").GetInt32() == key && chord.GetProperty("modifiers").GetInt32() == modifiers;
            Check(Is("copy", 86, 6) && Is("paste", 67, 6), "clipboard swap with legacy and extended AWT modifiers");
            Check(Is("previous", 219, 1) && Is("next", 124, 4) && Is("reconnect", 0, 0), "bracket, F13 and unbound shortcut");
            Check(Is("manager", 119, 0) && !keys.TryGetProperty("close", out _) &&
                !keys.TryGetProperty("find", out _) && !keys.TryGetProperty("fullscreen", out _),
                "local shortcut, assigned keys, Ctrl+C and Alt+number protected");
            Check(!CanImport(Preview()), "unchanged preferences not offered again");

            File.WriteAllText(config, """
                {"font_size":99,"en_font_name":"../unknown.ttf","hotkeys2":{
                  "120":{"key_code":10,"modifiers":512},"140":{"key_code":81,"modifiers":512},
                  "303":{"key_code":75,"modifiers":192}}}
                """);
            Check(!CanImport(Preview()), "default shortcut conflicts cascade and unknown fonts are ignored");
            File.WriteAllText(config, """
                {"hotkeys2":{"120":{"key_code":112,"modifiers":0},"140":{"key_code":112,"modifiers":0},
                  "303":{"key_code":70,"modifiers":8192}}}
                """);
            Check(!CanImport(Preview()), "two candidates sharing one key and unsupported modifiers ignored");
            byte[] damaged = [1, 2, 3];
            File.WriteAllBytes(tools, damaged);
            File.WriteAllText(config, input);
            Check(!CanImport(Preview()) && damaged.SequenceEqual(File.ReadAllBytes(tools)), "unreadable preferences kept intact");
            Console.WriteLine("PASS FinalShell preferences, shortcut translation, conflicts and settings-only import.");
        }
        finally { Directory.Delete(root, true); }
    }
}
