using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckVlessDetails(string data, string destination)
    {
        var dir = Path.Combine(data, "vless-details", "Data");
        using var vault = PortableWorkspace.Create(dir, null, null).Vault;
        var store = new WorkspaceStore(dir, vault);
        var owner = Application.Current.Windows.OfType<MainWindow>().First(w => w.IsVisible);
        string sample = Guid.NewGuid().ToString();
        foreach (var options in new[] { "type=tcp&security=none", "type=raw&security=reality&pbk=demo&sid=9c&spx=%2Fx&pqv=test&flow=xtls-rprx-vision",
            "type=ws&security=tls&path=%2Fdemo%3Fone%3D1%26two%3D2&host=ws.invalid&alpn=h2%2Chttp%2F1.1&fp=chrome",
            "type=grpc&serviceName=demo%20service&authority=example.invalid&mode=multi&security=tls",
            "type=xhttp&mode=auto&path=%2Fx%2By&security=tls", "type=httpupgrade&path=%2F&security=tls" })
        {
            var parsed = VlessNode.Parse($"vless://{sample}@[::1]:443?{options}#demo");
            var form = VlessForm.From(parsed);
            if (!JsonNode.DeepEquals(parsed.Outbound, form.ToNode().Outbound)) throw new Exception("VLESS form roundtrip changed configuration.");
        }
        Console.WriteLine("PASS VLESS form roundtrip: IPv6, TCP, WS, gRPC, XHTTP, HTTPUpgrade, TLS, REALITY, encoded queries.");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var node = new SavedVlessNode("开发环境", VlessNode.Parse($"vless://{sample}@edge.example:443?type=ws&security=tls&sni=demo.example&path=%2Fproject&host=demo.example").Protect(vault), "开发组共用");
        var local = new SavedVlessNode("本地测试", VlessNode.Parse($"vless://{sample}@127.0.0.1:{port}").Protect(vault));
        var server = new ServerProfile(Guid.NewGuid(), "开发服务器", "192.0.2.10", 22, "demo", Route: node.Route);
        var oldNode = System.Text.Json.JsonSerializer.SerializeToNode(new { node.Name, node.Route })!;
        var prior = System.Text.Json.JsonSerializer.Deserialize<SavedVlessNode>(oldNode);
        if (prior == null || prior.Notes != "" || prior.Route != node.Route)
            throw new Exception("r31 node without a notes property did not reopen.");
        var draft = new Workspace { Servers = [server], DeletedServers = [server with { Id = Guid.NewGuid(), Name = "旧服务器" }], VlessNodes = [node, local] };
        T Control<T>(Window w, string name) where T : FrameworkElement => Visuals<T>(w).Single(t => t.Name == name);
        void Nested(Window w, string name, string title, Action<Window> action)
        {
            var task = NextDialog<Window>(w, Ui.T(title), action);
            Press(Control<Button>(w, name));
            if (!task.IsCompleted) throw new Exception("Missing dialog: " + name);
            task.GetAwaiter().GetResult();
        }
        var manage = NextDialog<Window>(owner, Ui.T("VLESS 节点管理"), manager =>
        {
            var info = Control<TextBlock>(manager, "VlessRelated");
            if (!info.Text.Contains("开发服务器") || !info.Text.Contains("旧服务器") ||
                !Control<TextBlock>(manager, "VlessProtocol").Text.Contains("demo.example"))
                throw new Exception("VLESS server association or SNI missing.");
            Capture(manager, Path.Combine(destination, "vless-manager.png"));
            Nested(manager, "EditVless", "编辑 VLESS 节点", form =>
            {
                if (Control<TextBox>(form, "VlessHost").Text != "edge.example" || Control<TextBox>(form, "VlessPort").Text != "443" ||
                    Control<PasswordBox>(form, "VlessUserId").Password != sample ||
                    Control<TextBox>(form, "VlessSni").Text != "demo.example" ||
                    Control<TextBox>(form, "VlessPath").Text != "/project" ||
                    Visuals<TextBox>(form).Any(b => b.Text.Contains(sample))) throw new Exception("Invalid or unmasked node prefill.");
                Capture(form, Path.Combine(destination, "vless-fields.png"));
                Control<TextBox>(form, "VlessNotes").Text = "测试备注";
                Press(DialogDefault(form));
                if (form.IsVisible) throw new Exception("Note only edit did not save.");
            });
            if (draft.VlessNodes.First().Route != node.Route || draft.VlessNodes.First().Notes != "测试备注")
                throw new Exception("Metadata edit changed protected route.");
            Nested(manager, "EditVless", "编辑 VLESS 节点", form =>
            {
                Control<TextBox>(form, "VlessPort").Text = "7443";
                foreach (var decision in new[] { "否", "是" })
                {
                    var confirm = NextDialog<Window>(form, Ui.T("编辑 VLESS 节点"), prompt =>
                    {
                        Press(Visuals<Button>(prompt).Single(b => b.Content.Equals(decision)));
                    });
                    Press(DialogDefault(form));
                    if (!confirm.IsCompleted) throw new Exception("No shared-change confirmation.");
                    confirm.GetAwaiter().GetResult();
                    if (decision == "否" && (!form.IsVisible || draft.Servers.Single().Route != node.Route))
                        throw new Exception("Declining shared update modified a server.");
                }
                if (form.IsVisible || draft.Servers.Single().Route?.Port != 7443 ||
                    draft.Servers.Single().Route != draft.DeletedServers.Single().Route)
                    throw new Exception("Confirmed shared change did not reach every linked profile.");
            });
            var list = Control<ListBox>(manager, "VlessList");
            list.SelectedItem = local;
            var delay = Control<TextBlock>(manager, "VlessLatency");
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            int ticks = 0;
            timer.Tick += (_, _) => { if (delay.Text.EndsWith(" ms") || ++ticks > 150) frame.Continue = false; };
            timer.Start();
            Press(Control<Button>(manager, "TestVlessLatency"));
            Dispatcher.PushFrame(frame);
            timer.Stop();
            if (!delay.Text.EndsWith(" ms") || !listener.Pending()) throw new Exception("Loopback node latency test failed.");
            Nested(manager, "EditVless", "编辑 VLESS 节点", form =>
            {
                Control<TextBox>(form, "VlessPort").Text = "65536";
                Press(DialogDefault(form));
                if (!form.IsVisible) throw new Exception("Invalid port accepted.");
                Control<TextBox>(form, "VlessPort").Text = "8443";
                Control<ComboBox>(form, "VlessSecurity").SelectedIndex = 1;
                Control<TextBox>(form, "VlessSni").Text = "updated.example";
                Press(DialogDefault(form));
                if (form.IsVisible) throw new Exception("Individual VLESS changes not saved.");
            });
            Press(DialogDefault(manager));
        });
        var ok = Dialogs.VlessLibrary(owner, draft, null, vault);
        await manage;
        if (!ok) throw new Exception("VLESS node manager did not save.");
        store.Save(draft);
        var loaded = store.Load();
        var changed = VlessForm.From(VlessNode.Load(loaded.VlessNodes.Last().Route, vault));
        if (loaded.VlessNodes.First().Notes != "测试备注" || changed.Port != 8443 || changed.Options["sni"] != "updated.example" ||
            changed.UserId != sample || changed.Options["security"] != "tls") throw new Exception("VLESS changes not restored.");
        Console.WriteLine("PASS VLESS manager details, masked user ID, associations, notes-only updates, manual port validation, TCP loopback latency and encrypted restart.");
        var main = new MainWindow(store) { ShowActivated = false, ShowInTaskbar = false };
        main.Show();
        try
        {
            Click(main, "FolderManager");
            var manager = main.OwnedWindows.OfType<Window>().Single(w => w.IsVisible);
            manager.UpdateLayout();
            var tree = main.ServerTree;
            var first = tree.Items.OfType<ServerTreeNode>().Single(n => n.Server?.Id == server.Id);
            main.SelectRow((TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(first), System.Windows.Input.ModifierKeys.None);
            var popup = NextDialog<ServerEditor>(manager, Ui.T("编辑连接"), editor =>
            {
                editor.Categories.SelectedIndex = 2;
                editor.UpdateLayout();
                var picker = Control<ComboBox>(editor, "VlessNodePicker");
                var button = Control<Button>(editor, "ManageVlessPicker");
                if (!button.IsVisible || !button.IsEnabled) throw new Exception("No VLESS manager shortcut.");
                Capture(editor, Path.Combine(destination, "vless-picker.png"));
                Nested(editor, "ManageVlessPicker", "VLESS 节点管理", library =>
                {
                    Nested(library, "EditVless", "编辑 VLESS 节点", form =>
                    {
                        Control<TextBox>(form, "VlessName").Text = "已改名";
                        Press(DialogDefault(form));
                    });
                    Press(DialogDefault(library));
                });
                if (picker.SelectedIndex != 1 || picker.SelectedItem?.ToString() != "已改名") throw new Exception("Manage did not refresh selection.");
                var link = Visuals<PasswordBox>(editor.ProxyFields).Single();
                link.Password = "unsaved";
                Nested(editor, "ManageVlessPicker", "VLESS 节点管理", library => Press(DialogDefault(library)));
                if (link.Password != "unsaved" || picker.SelectedIndex != 0) throw new Exception("Manager discarded unsaved input.");
                editor.Close();
            });
            main.MenuEdit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, main.MenuEdit));
            await popup;
            if (store.Load().VlessNodes.First().Name != "已改名" || store.Load().Servers.Single().Route != loaded.Servers.Single().Route)
                throw new Exception("Nested manager failed to preserve its independent save and the original server route.");
            manager.UpdateLayout();
            var row = tree.Items.OfType<ServerTreeNode>().Single(n => n.Server?.Id == server.Id);
            main.SelectRow((TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(row), System.Windows.Input.ModifierKeys.None);
            var save = NextDialog<ServerEditor>(manager, Ui.T("编辑连接"), editor =>
            {
                editor.Categories.SelectedIndex = 2;
                editor.UpdateLayout();
                Nested(editor, "ManageVlessPicker", "VLESS 节点管理", library =>
                {
                    Nested(library, "EditVless", "编辑 VLESS 节点", form =>
                    {
                        Control<TextBox>(form, "VlessPort").Text = "9443";
                        var confirm = NextDialog<Window>(form, Ui.T("编辑 VLESS 节点"), prompt =>
                            Press(Visuals<Button>(prompt).Single(b => b.Content.Equals(Ui.T("是")))));
                        Press(DialogDefault(form));
                        if (!confirm.IsCompleted) throw new Exception("No nested shared-change confirmation.");
                        confirm.GetAwaiter().GetResult();
                    });
                    Press(DialogDefault(library));
                });
                editor.Notes.Text = "keep draft";
                editor.ProxyFields.Children.OfType<ComboBox>().Single().SelectedIndex = 0;
                Press(editor.Accept);
            });
            main.MenuEdit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, main.MenuEdit));
            await save;
            var updated = store.Load();
            if (updated.VlessNodes.First().Route.Port != 9443 || updated.Servers.Single() is not { Route: null, Notes: "keep draft" })
                throw new Exception("Nested route edit blocked a subsequent direct selection.");
            manager.Close();
        }
        finally { main.Close(); }
        Console.WriteLine("PASS nested VLESS manager saves the library, refreshes the selected node and preserves unsubmitted link.");
    }
}
