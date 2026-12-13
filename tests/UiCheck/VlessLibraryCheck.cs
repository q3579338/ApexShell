using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckVlessLibrary(string data)
    {
        var root = Path.Combine(data, "vless-library");
        var dir = Path.Combine(root, "Data");
        using var vault = PortableWorkspace.Create(dir, null, null).Vault;
        var store = new WorkspaceStore(dir, vault);
        RouteSettings Route(string id) => VlessNode.Parse($"vless://{id}@node.invalid:443?security=tls").Protect(vault);
        var route = Route(Guid.NewGuid().ToString());
        var legacy = new ServerProfile(Guid.NewGuid(), "Legacy", "legacy.invalid", 22, "demo", Route: route);
        var twin = legacy with { Id = Guid.NewGuid(), Name = "Twin" };
        var rdp = new ServerProfile(Guid.NewGuid(), "Windows", "desktop.invalid", 3395, @"LAB\demo",
            Protocol: ProtocolKind.Rdp, RequiresProxy: true, RdpDisplay: new(1600, 900, true), Notes: "keep desktop");
        var other = rdp with { Id = Guid.NewGuid(), Name = "Other", RequiresProxy = false, Route = Route(Guid.NewGuid().ToString()) };
        var archived = rdp with { Id = Guid.NewGuid(), Name = "Archived", RequiresProxy = false, Route = route };
        var incomplete = legacy with { Id = Guid.NewGuid(), Name = "Incomplete", Route = route with { ProtectedNode = null } };

        // Reproduce a portable file written before the node library existed.
        var path = Path.Combine(dir, "connections.apx");
        WorkspaceFiles.WriteBytes(path, JsonSerializer.SerializeToUtf8Bytes(
            new { servers = new[] { legacy, twin, other, archived, incomplete } }, JsonSerializerOptions.Web), vault);
        var workspace = store.Load();
        if (workspace.VlessNodes.Count != 2 || workspace.VlessNodes.Select(n => n.Name).Distinct().Count() != 2 ||
            !workspace.VlessNodes.Any(n => n.Route == other.Route))
            throw new Exception("Legacy VLESS discovery lost distinct routes, duplicated a shared one or included an incomplete one.");
        var shared = workspace.VlessNodes.Single(n => n.Route == route);
        workspace.CollectVlessNodes();
        if (workspace.VlessNodes.Count != 2) throw new Exception("VLESS discovery was not idempotent.");

        var pending = new ServerProfile(Guid.NewGuid(), "Pending", "pending.invalid", 2222, "demo", RequiresProxy: true,
            Forwards: [new(false, 8022, "target.invalid", 22)], Notes: "keep", EnableExecChannel: false);
        var socks = new ServerProfile(Guid.NewGuid(), "SOCKS", "socks.invalid", 22, "demo",
            Route: new(RouteKind.Socks5, "proxy.invalid", 1080));
        var deleted = socks with { Id = Guid.NewGuid(), Name = "Deleted" };
        workspace.Servers.AddRange([pending, socks, rdp, deleted]);
        workspace.MoveToDeleted(new HashSet<Guid> { twin.Id, archived.Id, deleted.Id }, new HashSet<Guid>());
        var ids = new HashSet<Guid> { pending.Id, socks.Id, legacy.Id, rdp.Id, deleted.Id, Guid.NewGuid() };
        var routedRdp = rdp with { Route = route, RequiresProxy = false };
        if (workspace.ApplyVlessNode(ids, shared) != 3 || workspace.ApplyVlessNode(ids, shared) != 0 ||
            !workspace.Servers.Contains(pending with { Route = route, RequiresProxy = false }) ||
            !workspace.Servers.Contains(socks with { Route = route }) || !workspace.Servers.Contains(routedRdp) ||
            !workspace.Servers.Contains(other) || !workspace.DeletedServers.Contains(deleted))
            throw new Exception("Batch VLESS selection changed unrelated profiles, dropped settings or miscounted changes.");

        var jumpTest = new Workspace { Servers = [socks with { Route = null },
            legacy with { Route = new(RouteKind.Jump, JumpId: socks.Id) }] };
        var jumpDraft = jumpTest.Copy();
        jumpDraft.ApplyVlessNode(new HashSet<Guid> { socks.Id }, shared);
        if (!jumpDraft.VlessJumpConflicts(jumpTest).SequenceEqual([legacy.Name]))
            throw new Exception("Changing a jump host would silently break a dependent connection.");
        jumpDraft.ApplyVlessNode(new HashSet<Guid> { legacy.Id }, shared);
        if (jumpDraft.VlessJumpConflicts(jumpTest).Length != 0)
            throw new Exception("Changing both ends should not leave a jump dependency.");

        var replacement = new SavedVlessNode("Updated", Route(Guid.NewGuid().ToString()));
        var unusedId = Guid.NewGuid().ToString();
        var unused = new SavedVlessNode("Spare", Route(unusedId));
        var copy = workspace.Copy();
        copy.AddVlessNode(unused);
        try { copy.ReplaceVlessNode(shared, unused); throw new Exception("Duplicate VLESS replacement was accepted."); }
        catch (ArgumentException) { }
        if (copy.VlessUsage(shared) != 6 || copy.VlessUsage(unused) != 0)
            throw new Exception("Rejected VLESS edit modified shared routes.");
        copy.ReplaceVlessNode(shared, replacement);
        if (workspace.VlessNodes.Count != 2 || workspace.VlessUsage(shared) != 6 || !workspace.VlessNodes.Contains(shared) ||
            copy.VlessUsage(replacement) != 6 || copy.VlessNodes.Contains(shared) || !copy.Servers.Contains(other) ||
            !copy.Servers.Contains(pending with { Route = replacement.Route, RequiresProxy = false }) ||
            !copy.Servers.Contains(routedRdp with { Route = replacement.Route }) ||
            !copy.DeletedServers.Contains(archived with { Route = replacement.Route }) ||
            !copy.DeletedServers.Contains(twin with { Route = replacement.Route }))
            throw new Exception("VLESS edit failed to isolate the copy or update active and deleted references.");
        store.Save(copy);
        if (JsonSerializer.Serialize(copy).Contains(unusedId) || Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(unused.Name))
            throw new Exception("VLESS node identity or library was saved in plaintext.");

        using var reopened = PortableVault.Open(dir, null);
        var loaded = new WorkspaceStore(dir, reopened).Load();
        if (loaded.VlessNodes.Count != 3 || !loaded.VlessNodes.Contains(replacement) || !loaded.VlessNodes.Contains(unused) ||
            loaded.RestoreDeleted(new HashSet<Guid> { twin.Id, archived.Id }, new HashSet<Guid>()) != 2 ||
            !loaded.Servers.Contains(archived with { Route = replacement.Route }) ||
            !loaded.Servers.Contains(routedRdp with { Route = replacement.Route }) ||
            !loaded.Servers.Contains(twin with { Route = replacement.Route }) || !loaded.DeletedServers.Contains(deleted))
            throw new Exception("Reopening lost an unused VLESS node, a node name or a restored connection's updated route.");
        var saved = loaded.VlessNodes.Single(n => n.Name == unused.Name);
        if (VlessNode.Load(saved.Route, reopened).Outbound["settings"]?["id"]?.GetValue<string>() != unusedId)
            throw new Exception("Reopened VLESS node lost its identity.");
        using var unrelated = PortableVault.Create(Path.Combine(root, "other"), null);
        try { VlessNode.Load(saved.Route, unrelated); throw new Exception("An unrelated vault opened a VLESS node."); }
        catch (Exception ex) when (ex is IOException or ArgumentException) { }

        var owner = Application.Current.Windows.OfType<MainWindow>().First(w => w.IsVisible);
        var selected = new HashSet<Guid> { pending.Id, socks.Id };
        var apply = NextDialog<Window>(owner, Ui.T("设置 VLESS 节点"), dialog =>
        {
            if (Visuals<TextBlock>(dialog).Any(t => t.Text == Ui.T("通过 VLESS 代理连接 Windows 远程桌面（RDP）时，每次都需手动输入密码。")))
                throw new Exception("SSH-only selection showed an RDP password hint.");
            Visuals<ListBox>(dialog).Single().SelectedItem = saved;
            Press(DialogDefault(dialog));
        });
        var draft = loaded.Copy();
        if (!Dialogs.VlessLibrary(owner, draft, selected, reopened) ||
            draft.Servers.Count(s => selected.Contains(s.Id) && s.Route == saved.Route) != 2)
            throw new Exception("Applying a saved node to two SSH servers failed.");
        await apply;
        var edit = NextDialog<ServerEditor>(owner, Ui.T("编辑连接"), w =>
        {
            w.Categories.SelectedIndex = 2;
            w.UpdateLayout();
            var picker = Visuals<ComboBox>(w.ProxyFields).Single(c => c.Name == "VlessNodePicker");
            var input = Visuals<PasswordBox>(w.ProxyFields).Single();
            if (!picker.IsVisible || picker.SelectedIndex != loaded.VlessNodes.IndexOf(replacement) + 1 || input.Password.Length != 0)
                throw new Exception("Editor did not preselect the saved VLESS route safely.");
            input.Password = "invalid";
            if (picker.SelectedIndex != 0) throw new Exception("Pasting a new link kept the previous node selected.");
            Press(w.Accept);
            if (!w.IsVisible || string.IsNullOrWhiteSpace(w.Error.Text))
                throw new Exception("Invalid VLESS input was accepted or lacked an error.");
            picker.SelectedIndex = loaded.VlessNodes.IndexOf(saved) + 1;
            if (input.Password.Length != 0) throw new Exception("Choosing a saved node left stale link input.");
            Press(w.Accept);
            if (w.IsVisible) throw new Exception("Saved VLESS selection failed: " + w.Error.Text);
        });
        var original = loaded.Servers.Single(s => s.Id == pending.Id);
        var result = Dialogs.EditServer(owner, original, [new(null, "Root")], null, loaded.Servers, reopened, savedNodes: loaded.VlessNodes);
        await edit;
        if (result == null || result.Profile.Route != saved.Route || result.Profile.RequiresProxy ||
            result.Profile.Forwards?.SequenceEqual(pending.Forwards!) != true)
            throw new Exception("Editor did not reuse the selected VLESS node and preserve forwarding rules.");

        var main = new MainWindow(store) { ShowActivated = false, ShowInTaskbar = false };
        main.Show();
        try
        {
            Click(main, "FolderManager");
            var manager = main.OwnedWindows.OfType<Window>().Single(w => w.IsVisible);
            var review = NextDialog<Window>(manager, Ui.T("VLESS 节点管理"), dialog =>
            {
                var list = Visuals<ListBox>(dialog).Single(b => b.Name == "VlessList");
                var related = Visuals<TextBlock>(dialog).Single(b => b.Name == "VlessRelated");
                list.SelectedItem = replacement;
                if (!related.Text.Contains(rdp.Name) || !related.Text.Contains(archived.Name))
                    throw new Exception("Node details omitted active or deleted RDP connections.");
                list.SelectedItem = loaded.VlessNodes.Single(n => n.Route == other.Route);
                if (!related.Text.Contains(other.Name) || Visuals<Button>(dialog).Single(b => b.Name == "RemoveVless").IsEnabled)
                    throw new Exception("An RDP-only node was missing its reference or could be deleted.");
                dialog.Close();
            });
            Click(main, "VlessManager");
            await review;

            async Task Pick(ServerProfile[] targets, SavedVlessNode? current, bool cancel)
            {
                manager.UpdateLayout();
                var tree = main.ServerTree;
                foreach (var target in targets)
                {
                    var row = tree.Items.OfType<ServerTreeNode>().Single(n => n.Server?.Id == target.Id);
                    main.SelectRow((TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(row),
                        target == targets[0] ? ModifierKeys.None : ModifierKeys.Control);
                }
                if (!main.MenuVless.IsEnabled || targets.Length > 1 && !main.MenuVless.Header.Equals(Ui.F($"为 {targets.Length} 条连接设置 VLESS…")))
                    throw new Exception("VLESS context menu ignored an RDP connection.");
                var pick = NextDialog<Window>(manager, Ui.T("设置 VLESS 节点"), dialog =>
                {
                    if (!Visuals<TextBlock>(dialog).Any(t => t.IsVisible && t.Text == Ui.T("通过 VLESS 代理连接 Windows 远程桌面（RDP）时，每次都需手动输入密码。")))
                        throw new Exception("Missing sign-in hint for RDP or mixed assignment.");
                    var names = Visuals<TextBox>(dialog).Single(t => t.Name == "VlessTargets").Text;
                    var list = Visuals<ListBox>(dialog).Single(b => b.Name == "VlessList");
                    if (targets.Any(t => !names.Contains(t.Name)) || !Equals(list.SelectedItem, current) ||
                        !DialogDefault(dialog).Content.Equals(Ui.F($"应用到 {targets.Length} 条连接")))
                        throw new Exception("Wrong VLESS targets or shared node preselection.");
                    list.SelectedItem = saved;
                    if (cancel) dialog.Close();
                    else Press(DialogDefault(dialog));
                });
                main.MenuVless.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, main.MenuVless));
                await pick;
            }

            await Pick([rdp, other], null, cancel: true);
            await Pick([rdp, pending], replacement, cancel: false);
            var applied = store.Load();
            if (!applied.Servers.Contains(routedRdp with { Route = saved.Route }) || !applied.Servers.Contains(other) ||
                applied.Servers.Single(s => s.Id == pending.Id).Route != saved.Route || applied.VlessUsage(saved) != 2 ||
                !applied.DeletedServers.Contains(archived with { Route = replacement.Route }))
                throw new Exception("Cancelled RDP or committed mixed selection changed the wrong saved routes.");
            manager.Close();
        }
        finally { main.Close(); }
        Console.WriteLine("PASS isolated SSH/RDP VLESS discovery, batch menu, shared edits, encrypted reload, restore and editor reuse.");
    }
}
