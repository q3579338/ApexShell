using System.Security.Cryptography;
using System.Text.Json;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class WorkspaceHost
{
    private static readonly JsonSerializerOptions LayoutWire = new(JsonSerializerDefaults.Web);
    private sealed record SavedTab(Guid ServerId, string Version, string? Directory, bool Follow);
    private sealed record SavedView(SavedTab[] Tabs, int Active, int[]? Split, bool Vertical, int Ratio,
        int Sidebar, int DockHeight, bool Commands, bool Collapsed, int Width, int Height);
    private sealed record SavedScene(int Version, DateTimeOffset SavedAt, SavedView[] Windows);

    private T? LoadProtected<T>(string name) where T : class
    {
        var path = Path.Combine(Current.Store.DirectoryPath, name);
        if (!File.Exists(path)) return null;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).Length > 8 * 1024 * 1024)
            throw new InvalidDataException("工作区记录无法读取。");
        var bytes = Vault.Unprotect(File.ReadAllBytes(path), name);
        try { return JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException("工作区记录不完整。"); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private object Recent(string method, JsonElement args)
    {
        const string file = "recent.apx";
        var visits = method == "history.clear" ? [] : LoadProtected<Dictionary<Guid, long>>(file) ?? [];
        if (method == "history.visit")
        {
            var id = Id(args) ?? throw new ArgumentException("请选择一个连接。");
            if (Workspace.Servers.Any(s => s.Id == id)) visits[id] = DateTime.UtcNow.Ticks;
        }
        if (method != "history.list") SaveProtected(file, visits);
        var visible = Workspace.Servers.Select(s => s.Id).ToHashSet();
        return new { Ids = visits.Where(p => visible.Contains(p.Key)).OrderByDescending(p => p.Value).Take(Flag(args, "all") ? int.MaxValue : 40).Select(p => p.Key).ToArray() };
    }

    private static string LayoutName(JsonElement args) =>
        Flag(args, "lastExit") ? "desktop-last.apx" : "desktop-saved.apx";

    private static void CheckViews(SavedView[]? windows)
    {
        if (windows is not { Length: > 0 and <= 32 } || windows.Any(w => w?.Tabs is not { Length: > 0 and <= 512 }) ||
            windows.Sum(w => w.Tabs.Length) > 512)
            throw new InvalidDataException("工作现场需要 1 至 32 个窗口，合计最多 512 个标签。");
        foreach (var t in windows.SelectMany(w => w.Tabs))
            if (t == null || t.ServerId == Guid.Empty || t.Version is not { Length: 64 } || !t.Version.All(char.IsAsciiHexDigit) ||
                t.Directory is { } path && (path.Length > 4096 || !path.StartsWith('/') || path.Any(char.IsControl)))
                throw new InvalidDataException("工作现场中的标签或目录无效。");
    }

    private object SaveLayout(JsonElement args)
    {
        if (Text(args, "workspaceId") != Current.Id) throw new InvalidOperationException("工作区已切换。");
        var windows = args.GetProperty("windows").Deserialize<SavedView[]>(LayoutWire) ?? [];
        CheckViews(windows);
        var scene = new SavedScene(1, DateTimeOffset.UtcNow, windows);
        SaveProtected(LayoutName(args), scene);
        return new { Windows = windows.Length, Tabs = windows.Sum(w => w.Tabs.Length) };
    }

    private object ReadLayout(JsonElement args)
    {
        var data = LoadProtected<SavedScene>(LayoutName(args)) ?? throw new IOException("还没有保存这份工作现场。");
        if (data.Version != 1) throw new InvalidDataException("工作现场格式不受支持。");
        CheckViews(data.Windows);
        return data;
    }
}
