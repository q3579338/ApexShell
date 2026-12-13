using System.Security.Cryptography;
using System.Text.Json;
using ApexShell.Bridge;

internal static class CommandImportChecks
{
    public static void Run()
    {
        var root = Directory.CreateTempSubdirectory("apex-command-import-").FullName;
        try
        {
            var app = Path.Combine(root, "app");
            using var host = new WorkspaceHost(app);
            var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            JsonElement Call(string method, object? args = null) =>
                JsonSerializer.SerializeToElement(host.Handle(method, JsonSerializer.SerializeToElement(args ?? new { }, wire)), wire);
            static void Check(bool valid, string label)
            {
                if (!valid) throw new Exception("Command import check failed: " + label);
            }
            var id = Call("workspace.create", new { name = "Command fixtures" }).GetProperty("id").GetString()!;
            var folder = Directory.CreateDirectory(Path.Combine(root, "fixture", "conn")).FullName;
            var config = Path.Combine(root, "fixture", "config.json");
            var library = Path.Combine(app, id, "command-library.apx");
            var connections = Path.Combine(app, id, "connections.apx");
            var original = File.ReadAllBytes(connections);
            JsonElement ReadLibrary()
            {
                var bytes = File.ReadAllBytes(library);
                Check(bytes.AsSpan().IndexOf("fixture-private"u8) < 0, "encrypted command file");
                var plain = host.Vault.Unprotect(bytes, Path.GetFileName(library));
                try { return JsonSerializer.Deserialize<JsonElement>(plain); }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
            JsonElement Preview()
            {
                var result = Call("import.folder", new { source = "FinalShell", path = folder, previewCommands = true });
                Check(!result.GetRawText().Contains("fixture-private"), "no command names or bodies in preview");
                return result;
            }
            void Apply(JsonElement preview) => Call("import.apply", new
            {
                previewId = preview.GetProperty("previewId"), indexes = Array.Empty<int>(), includeCommands = true
            });
            const string first = """
                {"selected_cmd_group":"C","layout":{"left_side_width":273,"center_bottom_height":321},
                 "quick_commands":[
                   {"id":"A","name":"fixture-private-group","commands":[
                     {"id":"same","name":"fixture-private-title","command":"fixture-private-body\r\n\tsecond","append_cr":false},
                     {"id":"same","command":"fixture-private-duplicate"},
                     {"id":"removed","delete_time":1,"command":"fixture-private-removed"},
                     {"id":"bad","command":"fixture-private-\u0000"}]},
                   {"id":"B","name":"Empty","commands":[]},
                   {"id":"C","name":"Other","commands":[{"id":"same","command":"fixture-private-other"}]}]}
                """;
            File.WriteAllText(config, first);
            var automatic = Call("import.folder", new { source = "FinalShell", path = folder });
            Check(automatic.GetProperty("commands").ValueKind == JsonValueKind.Null, "command import requires opt-in");
            try { Apply(automatic); throw new Exception("Command import without opt-in."); }
            catch (ArgumentException) { }
            var preview = Preview();
            var counts = preview.GetProperty("commands");
            Check(counts.GetProperty("newGroups").GetInt32() == 3 && counts.GetProperty("newCommands").GetInt32() == 2 &&
                counts.GetProperty("duplicates").GetInt32() == 1 && counts.GetProperty("skipped").GetInt32() == 1,
                "group, duplicate, deleted and invalid row counts");
            Check(!File.Exists(library) && Call("workspace.state").GetProperty("commands").GetArrayLength() == 0, "read-only preview");
            File.WriteAllText(config, first.Replace("fixture-private-body", "fixture-private-changed"));
            try { Apply(preview); throw new Exception("Changed source command accepted."); }
            catch (IOException) { }
            Check(!File.Exists(library), "changed command source rejected before writing");
            File.WriteAllText(config, first);
            Apply(Preview());
            var saved = ReadLibrary();
            var items = saved.GetProperty("Items");
            Check(items.GetArrayLength() == 2 && saved.GetProperty("Groups").GetArrayLength() == 3 &&
                items[0].GetProperty("Text").GetString() == "fixture-private-body\r\n\tsecond" &&
                !items[0].GetProperty("AppendReturn").GetBoolean() && items[1].GetProperty("AppendReturn").GetBoolean(),
                "empty group, multiline body and return flags");
            Check(saved.GetProperty("Selected").GetString() == "fs:C" && saved.GetProperty("Width").GetInt32() == 273 &&
                saved.GetProperty("Height").GetInt32() == 321, "first import desktop settings");

            var beforeFailure = File.ReadAllBytes(library);
            File.WriteAllText(config, first.Replace("same", "blocked"));
            preview = Preview();
            Directory.CreateDirectory(library + ".bak");
            try
            {
                try { Apply(preview); throw new Exception("Import with a blocked backup succeeded."); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                Check(File.ReadAllBytes(library).SequenceEqual(beforeFailure) &&
                    Call("workspace.state").GetProperty("commands").GetArrayLength() == 2 &&
                    !Directory.EnumerateFiles(Path.Combine(app, id), "command-library.apx.*.tmp").Any(),
                    "failed save left memory and disk unchanged");
            }
            finally { Directory.Delete(library + ".bak"); }

            Call("commandGroup.save", new { id = "fs:A", name = "Renamed" });
            Call("command.save", new { id = "fs:same", originalGroupId = "fs:A", groupId = "fs:B",
                text = "local edit", appendReturn = true });
            var later = first.Replace("[]", """[{"id":"same","command":"fixture-private-later"}]""")
                .Replace("273", "280").Replace("321", "350");
            File.WriteAllText(config, later);
            preview = Preview();
            counts = preview.GetProperty("commands");
            Check(counts.GetProperty("newGroups").GetInt32() == 0 && counts.GetProperty("newCommands").GetInt32() == 1 &&
                counts.GetProperty("duplicates").GetInt32() == 3, "moved source ID deduplicated");
            Apply(preview);
            saved = ReadLibrary();
            items = saved.GetProperty("Items");
            Check(items.GetArrayLength() == 3 && items[0].GetProperty("Text").GetString() == "local edit" &&
                items[0].GetProperty("AppendReturn").GetBoolean() && items[0].GetProperty("GroupId").GetString() == "fs:B" &&
                items[2].GetProperty("Text").GetString() == "fixture-private-later" &&
                items[2].GetProperty("Id").GetString() != items[0].GetProperty("Id").GetString(),
                "moved command and newly occupied ID remain independently editable");
            Check(saved.GetProperty("Groups")[0].GetProperty("Name").GetString() == "Renamed" &&
                saved.GetProperty("Selected").GetString() == "fs:B" && saved.GetProperty("Width").GetInt32() == 273 &&
                saved.GetProperty("Height").GetInt32() == 321, "user changes retained");
            Call("workspace.lock");
            Call("workspace.unlock", new { id });
            counts = Preview().GetProperty("commands");
            Check(counts.GetProperty("newCommands").GetInt32() == 0 && counts.GetProperty("duplicates").GetInt32() == 4,
                "source IDs survive reopen");
            Check(File.ReadAllBytes(connections).SequenceEqual(original), "command-only import left connections untouched");

            File.WriteAllText(config, later.Replace("same", "next"));
            preview = Preview();
            byte[] damaged = [1, 2, 3];
            File.WriteAllBytes(library, damaged);
            try { Apply(preview); throw new Exception("Import replaced a modified library."); }
            catch (IOException) { }
            Call("workspace.lock");
            Check(Call("workspace.unlock", new { id }).GetProperty("commandError").GetString() != null, "damaged library warning");
            preview = Preview();
            Check(preview.GetProperty("commands").ValueKind == JsonValueKind.Null &&
                !string.IsNullOrEmpty(preview.GetProperty("migrationWarning").GetString()), "damaged library blocks command preview");
            try { Apply(preview); throw new Exception("Import replaced an unreadable library."); }
            catch (ArgumentException) { }
            Check(File.ReadAllBytes(library).SequenceEqual(damaged), "damaged library kept intact");
            Console.WriteLine("PASS FinalShell command preview, encrypted import, moved IDs, user edits and damaged libraries.");
        }
        finally { Directory.Delete(root, true); }
    }
}
