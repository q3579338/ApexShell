using System.Text.Json;

namespace ApexShell.Bridge;

internal sealed partial class WorkspaceHost
{
    private sealed record Visit(string Path, bool Folder);
    private sealed record VisitList(string Version, List<Visit> Items);

    private object FileHistory(JsonElement args)
    {
        if (Text(args, "workspaceId") != Current.Id || Id(args, "serverId") is not Guid serverId)
            throw new InvalidOperationException("工作区已切换。");
        var server = Workspace.Servers.Find(s => s.Id == serverId);
        if (server == null || Text(args, "expectedVersion") != ConnectionVersion(server))
            throw new InvalidOperationException("连接已更改，请重新打开。");
        var file = $"file-history-{serverId:N}.apx";
        var version = ConnectionVersion(server);
        var saved = LoadProtected<VisitList>(file);
        List<Visit> items = saved?.Version == version ? saved.Items : [];
        if (Flag(args, "clear"))
        {
            items.Clear();
            // Rotate the cleared list through both slots, including the previous protected copy.
            SaveProtected(file, new VisitList(version, items));
            SaveProtected(file, new VisitList(version, items));
        }
        else if (args.TryGetProperty("visit", out var visit))
        {
            var path = Text(visit, "path");
            if (path is not { Length: > 0 and < 8192 } || !path.StartsWith('/') || path.Any(char.IsControl))
                throw new ArgumentException("请输入有效的远端路径。");
            var recent = new Visit(path, Flag(visit, "folder"));
            if (items.FirstOrDefault() != recent)
            {
                items.RemoveAll(item => item.Path == path);
                items.Insert(0, recent);
                if (items.Count > 60) items.RemoveRange(60, items.Count - 60);
                SaveProtected(file, new VisitList(version, items));
            }
        }
        return new { Items = items };
    }
}
