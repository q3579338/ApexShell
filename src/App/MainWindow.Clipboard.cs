using System.IO;
using System.Windows;
using System.Windows.Controls;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    private sealed record ConnectionSelection(HashSet<Guid> Groups, HashSet<Guid> Servers, bool Cut);
    private ConnectionSelection? clipboard;

    private void UpdateClipboardMenu()
    {
        bool live = !importing && markedNodes.All(n => !n.IsDeleted);
        TreeCopy.IsEnabled = TreeCut.IsEnabled = live && markedNodes.Count > 0;
        TreePaste.IsEnabled = live && clipboard != null && markedNodes.Count <= 1;
        PasteRoot.IsEnabled = !importing && clipboard != null;
    }

    private void ConnectionClipboardClicked(object sender, RoutedEventArgs e) =>
        HandleConnectionClipboard((string)((MenuItem)sender).Tag);

    internal void HandleConnectionClipboard(string operation)
    {
        if (importing) return;
        UpdateClipboardMenu();
        if (operation is "X" or "C")
        {
            if (!TreeCopy.IsEnabled) return;
            clipboard = new(markedNodes.Where(n => n.Group != null).Select(n => n.Group!.Id).ToHashSet(),
                markedNodes.Where(n => n.Server != null).Select(n => n.Server!.Id).ToHashSet(), operation == "X");
            ManagerStatus.Text = Ui.F($"已{(clipboard.Cut ? Ui.T("剪切") : Ui.T("复制"))} {markedNodes.Count} 项，请选择目标分组粘贴");
            UpdateClipboardMenu();
            return;
        }
        if (clipboard is not { } clip || operation != "Root" && !TreePaste.IsEnabled) return;
        var target = operation == "Root" ? null : SelectedGroup;
        var next = workspace.Copy();
        if (!clip.Groups.IsSubsetOf(workspace.Groups.Select(g => g.Id)) ||
            !clip.Servers.IsSubsetOf(workspace.Servers.Select(s => s.Id)))
        {
            ManagerStatus.Text = Ui.T("源项目已改变，请重新选择。");
            clipboard = null;
            UpdateClipboardMenu();
            return;
        }
        var groups = new HashSet<Guid>(clip.Groups);
        foreach (var id in groups.ToArray()) IncludeChildren(id);
        void IncludeChildren(Guid parent)
        {
            foreach (var child in workspace.Groups.Where(g => g.ParentId == parent))
                if (groups.Add(child.Id)) IncludeChildren(child.Id);
        }
        if (clip.Cut && target is Guid dest && groups.Contains(dest))
        {
            ManagerStatus.Text = Ui.T("不能将分组移入自身或其子分组。");
            return;
        }
        var groupMap = groups.ToDictionary(id => id, id => clip.Cut ? id : Guid.NewGuid());
        Guid? Parent(Guid? parent) => parent is Guid id && groupMap.TryGetValue(id, out var mapped) ? mapped : target;
        var servers = workspace.Servers.Where(s => clip.Servers.Contains(s.Id) || s.GroupId is Guid id && groups.Contains(id)).ToArray();
        var serverMap = servers.ToDictionary(s => s.Id, s => clip.Cut ? s.Id : Guid.NewGuid());
        if (clip.Cut)
        {
            next.Groups.RemoveAll(g => groups.Contains(g.Id));
            next.Servers.RemoveAll(s => serverMap.ContainsKey(s.Id));
        }
        static string Unique(string name, IEnumerable<string> names)
        {
            var used = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!used.Contains(name)) return name;
            int suffix = 2;
            while (used.Contains($"{name} ({suffix})")) suffix++;
            return $"{name} ({suffix})";
        }
        foreach (var group in workspace.Groups.Where(g => groups.Contains(g.Id)))
        {
            var parent = Parent(group.ParentId);
            next.Groups.Add(group with { Id = groupMap[group.Id], ParentId = parent, ImportId = clip.Cut ? group.ImportId : null,
                Name = Unique(group.Name, next.Groups.Where(g => g.ParentId == parent).Select(g => g.Name)) });
        }
        foreach (var server in servers)
        {
            var parent = Parent(server.GroupId);
            var route = server.Route;
            if (route?.JumpId is Guid jump && serverMap.TryGetValue(jump, out var mapped)) route = route with { JumpId = mapped };
            next.Servers.Add(server with { Id = serverMap[server.Id], GroupId = parent, Route = route,
                ImportId = clip.Cut ? server.ImportId : null,
                Name = Unique(server.Name, next.Servers.Where(s => s.GroupId == parent).Select(s => s.Name)) });
        }
        if (Commit(next, Ui.F($"已粘贴 {groups.Count} 个分组、{servers.Length} 条连接。")) && clip.Cut) clipboard = null;
        UpdateClipboardMenu();
    }

    private void ClearVisitsClicked(object sender, RoutedEventArgs e)
    {
        if (Dialogs.ConfirmChoice(this, Ui.T("清空快速连接的访问记录？已保存的连接会保留。"), Ui.T("清空访问记录"), MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { tools.ClearVisits(); UpdateDirectory(); AppStatus.Text = Ui.T("快速连接记录已清空。"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ShowError(Ui.T("无法清空记录"), error); }
    }
}
