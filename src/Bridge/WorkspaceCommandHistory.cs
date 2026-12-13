using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ApexShell.Bridge;

internal sealed partial class WorkspaceHost
{
    private const int ManualHistoryLimit = 500;
    private sealed class HistorySession
    {
        public Guid Version = Guid.NewGuid();
        public readonly Queue<long> Writes = new();
    }

    private readonly ConditionalWeakTable<Session, HistorySession> historySessions = new();

    private static bool CanRemember(string? text) =>
        text is { Length: > 0 and <= 2048 } && !char.IsWhiteSpace(text[0]) && text[0] != '\uFEFF' &&
        !text.Contains("{{", StringComparison.Ordinal) &&
        !text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029');

    private object ManualHistory(string method, JsonElement args)
    {
        var session = Current;
        if (Text(args, "workspaceId") != session.Id) throw new InvalidOperationException("工作区已切换。");
        var state = historySessions.GetValue(session, _ => new HistorySession());
        if (method != "commandHistory.list" && Id(args, "version") != state.Version)
            throw new InvalidOperationException("另一窗口已更新工作区。当前输入仍保留，请核对后重新打开此项。");

        // RecordHistory defaults to true in old Windows workspaces. Only an explicit opt-in
        // here permits returning any entry or adding to that shared, encrypted history.
        var tools = LoadProtected<JsonObject>(OptionsFile) ?? new JsonObject();
        var optedIn = tools["PortableRecordHistory"]?.GetValue<bool>();
        bool enabled = optedIn == true && tools["RecordHistory"]?.GetValue<bool>() == true;
        if (method == "commandHistory.list")
        {
            string[] items = [];
            if (enabled && !Flag(args, "statusOnly") && tools["History"] is { } saved)
                items = saved.AsArray().Select(x => x?.GetValue<string>()).OfType<string>()
                    .Where(CanRemember).Distinct(StringComparer.Ordinal).Take(ManualHistoryLimit).ToArray();
            return new { Enabled = enabled, Configured = optedIn.HasValue, state.Version, Items = items };
        }

        if (method == "commandHistory.record")
        {
            if (!enabled || Text(args, "source") != "editor" || !Flag(args, "sent") || !Flag(args, "appendReturn"))
                return new { Saved = false };
            var text = Text(args, "text");
            if (!CanRemember(text)) return new { Saved = false };
            var items = (tools["History"] ??= new JsonArray()).AsArray();
            if (items.Count > 0 && items[0]?.GetValue<string>() == text) return new { Saved = true };
            long now = Environment.TickCount64;
            while (state.Writes.TryPeek(out var when) && now - when >= 1000) state.Writes.Dequeue();
            if (state.Writes.Count >= 8) return new { Saved = false };
            for (int i = items.Count - 1; i >= 0; i--)
                if (items[i]?.GetValue<string>() == text) items.RemoveAt(i);
            items.Insert(0, text);
            while (items.Count > ManualHistoryLimit) items.RemoveAt(items.Count - 1);
            SaveProtected(OptionsFile, tools);
            state.Writes.Enqueue(now);
            return new { Saved = true };
        }

        if (!Flag(args, "confirmed")) throw new ArgumentException("请先确认此操作。");
        if (method == "commandHistory.toggle" && args.TryGetProperty("enabled", out var choice))
        {
            bool requested = choice.GetBoolean();
            if (requested == enabled) return new { Enabled = enabled, state.Version };
            tools["Appearance"] ??= new JsonObject();
            tools["Snippets"] ??= new JsonArray();
            tools["History"] ??= new JsonArray();
            tools["PortableRecordHistory"] = requested;
            tools["RecordHistory"] = requested;
            enabled = requested;
        }
        else if (method == "commandHistory.clear" && optedIn.HasValue)
            tools["History"] = new JsonArray();
        else throw new ArgumentException("请先确认此操作。");
        SaveProtected(OptionsFile, tools);
        state.Version = Guid.NewGuid();
        // SaveProtected rotates the previous encrypted file to .bak. Rotate once more
        // so a successful clear also removes the old entries from the recovery copy.
        if (method == "commandHistory.clear") SaveProtected(OptionsFile, tools);
        return new { Enabled = enabled, state.Version };
    }
}
