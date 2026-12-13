using System.Security.Cryptography;
using System.Text.Json;
using ApexShell.Bridge;

internal static class CommandHistoryChecks
{
    public static void Run()
    {
        var root = Directory.CreateTempSubdirectory("apex-manual-history-").FullName;
        try
        {
            const string slot = "local-tools.apx", sample = "manual-history-fixture";
            var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            JsonElement Call(WorkspaceHost host, string method, object? args = null) =>
                JsonSerializer.SerializeToElement(host.Handle(method, JsonSerializer.SerializeToElement(args ?? new { }, wire)), wire);
            static void Check(bool ok, string label)
            {
                if (!ok) throw new Exception("Manual history check failed: " + label);
            }
            static void Reject(Action action)
            {
                try { action(); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException) { return; }
                throw new Exception("Unexpected history operation success.");
            }
            string workspaceId, path, library;
            Guid oldVersion;
            byte[] commands;
            using (var host = new WorkspaceHost(root))
            {
                workspaceId = Call(host, "workspace.create", new { name = "History fixtures" }).GetProperty("id").GetString()!;
                path = Path.Combine(root, workspaceId, slot);
                library = Path.Combine(root, workspaceId, "command-library.apx");
                JsonElement List(bool statusOnly = false) => Call(host, "commandHistory.list", new { workspaceId, statusOnly });
                Check(!List().GetProperty("enabled").GetBoolean() && !File.Exists(path), "fresh workspace has no history file");
                Call(host, "command.save", new { name = "Saved fixture", text = "shortcut-only" });
                commands = File.ReadAllBytes(library);
                var legacy = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    Appearance = new { Size = 17 }, Desktop = new { UnknownSetting = 91 }, RecordHistory = true,
                    Snippets = new[] { new { Name = "Legacy", Text = "legacy-snippet" } },
                    History = Enumerable.Range(0, 500).Select(i => $"legacy-history-{i}").ToArray()
                });
                var original = host.Vault.Protect(legacy, slot);
                File.WriteAllBytes(path, original);
                var revision = Call(host, "workspace.state").GetProperty("revision").GetInt64();
                var first = List();
                var version = first.GetProperty("version").GetGuid();
                bool Record(string text, string source = "editor", bool sent = true, bool appendReturn = true) =>
                    Call(host, "commandHistory.record", new { workspaceId, version, text, source, sent, appendReturn })
                        .GetProperty("saved").GetBoolean();
                Check(!first.GetProperty("enabled").GetBoolean() && first.GetProperty("items").GetArrayLength() == 0 &&
                    !Record(sample), "Windows default cannot enable or disclose history");
                Reject(() => Call(host, "commandHistory.list", new { workspaceId = "other" }));
                Reject(() => Call(host, "commandHistory.toggle", new { workspaceId, version, enabled = true }));
                Reject(() => Call(host, "commandHistory.clear", new { workspaceId, version, confirmed = true }));
                Check(original.SequenceEqual(File.ReadAllBytes(path)), "no mutation before opt-in");
                Call(host, "commandHistory.toggle", new { workspaceId, version, confirmed = true, enabled = true });
                Reject(() => Record(sample));
                version = List(true).GetProperty("version").GetGuid();
                Check(List(true).GetProperty("items").GetArrayLength() == 0 && List().GetProperty("items").GetArrayLength() == 500,
                    "status hides entries while explicit list can read prior history");
                var enabled = File.ReadAllBytes(path);
                foreach (var value in new[] { "", " hidden", "\u2003hidden", "a\nb", "a\rb", "a\u2028b", "a\0b",
                    "{{参数:测试}}", "{{参数：测试=值}}", new string('x', 2049) })
                    Check(!Record(value), "ineligible command ignored");
                Check(!Record(sample, "shortcut") && !Record(sample, "terminal") && !Record(sample, "password") &&
                    !Record(sample, sent: false) && !Record(sample, appendReturn: false) && enabled.SequenceEqual(File.ReadAllBytes(path)),
                    "unrelated sources, failed sends and missing return ignored");
                Check(Record(sample), "manual record");
                var saved = File.ReadAllBytes(path);
                Check(saved.AsSpan().IndexOf("manual-history-fixture"u8) < 0 && Record(sample) &&
                    saved.SequenceEqual(File.ReadAllBytes(path)), "encrypted storage and repeated head avoids a write");
                Check(Record("second-fixture") && Record(sample), "reorder");
                var items = List().GetProperty("items");
                Check(items.GetArrayLength() == 500 && items[0].GetString() == sample && items[1].GetString() == "second-fixture" &&
                    items.EnumerateArray().Count(x => x.GetString() == sample) == 1, "bounded deduplication");
                var state = Call(host, "workspace.state");
                Check(state.GetProperty("revision").GetInt64() == revision && !state.GetRawText().Contains(sample),
                    "history neither changes revision nor appears in workspace snapshots");
                Call(host, "settings.save", new { size = 19, theme = 3 });
                oldVersion = version;
            }

            using (var host = new WorkspaceHost(root))
            {
                var state = Call(host, "workspace.unlock", new { id = workspaceId });
                JsonElement List() => Call(host, "commandHistory.list", new { workspaceId });
                var version = List().GetProperty("version").GetGuid();
                Check(version != oldVersion && List().GetProperty("items")[0].GetString() == sample &&
                    state.GetProperty("settings").GetProperty("size").GetInt32() == 19, "restart and settings round trip");
                Reject(() => Call(host, "commandHistory.clear", new { workspaceId, version = oldVersion, confirmed = true }));
                Call(host, "commandHistory.toggle", new { workspaceId, version, confirmed = true, enabled = false });
                var off = List();
                version = off.GetProperty("version").GetGuid();
                Check(!off.GetProperty("enabled").GetBoolean() && off.GetProperty("items").GetArrayLength() == 0,
                    "stopping hides saved history");
                JsonElement Read(string file)
                {
                    var plain = host.Vault.Unprotect(File.ReadAllBytes(file), slot);
                    try { return JsonSerializer.Deserialize<JsonElement>(plain); }
                    finally { CryptographicOperations.ZeroMemory(plain); }
                }
                Check(Read(path).GetProperty("History")[0].GetString() == sample, "stop preserves prior entries");
                Reject(() => Call(host, "commandHistory.clear", new { workspaceId, version }));
                Call(host, "commandHistory.clear", new { workspaceId, version, confirmed = true });
                var clean = Read(path);
                Check(clean.GetProperty("History").GetArrayLength() == 0 && Read(path + ".bak").GetProperty("History").GetArrayLength() == 0 &&
                    !clean.GetProperty("RecordHistory").GetBoolean(), "confirmed clear also clears rolling backup");
                Check(clean.GetProperty("Desktop").GetProperty("UnknownSetting").GetInt32() == 91 &&
                    clean.GetProperty("Snippets")[0].GetProperty("Text").GetString() == "legacy-snippet" &&
                    commands.SequenceEqual(File.ReadAllBytes(library)), "unknown preferences, old snippets and command library preserved");
                Reject(() => Call(host, "commandHistory.toggle", new { workspaceId, version, confirmed = true, enabled = true }));
                version = List().GetProperty("version").GetGuid();
                byte[] damaged = [1, 2, 3];
                File.WriteAllBytes(path, damaged);
                Reject(() => Call(host, "commandHistory.toggle", new { workspaceId, version, confirmed = true, enabled = true }));
                Check(File.ReadAllBytes(path).SequenceEqual(damaged), "unreadable preferences preserved");
                Call(host, "workspace.lock");
                Reject(() => List());
            }
            Console.WriteLine("PASS optional manual history, filtering, compatibility, restart, stale requests and clear.");
        }
        finally { Directory.Delete(root, true); }
    }
}
