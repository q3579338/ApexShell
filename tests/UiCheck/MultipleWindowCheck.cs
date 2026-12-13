using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckMultipleWindows(MainWindow first, ServerProfile server, WorkspaceStore store)
    {
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        static MainWindow[] Windows() => Application.Current.Windows.OfType<MainWindow>().ToArray();
        static MainWindow.SessionTab[] Tabs(MainWindow w) => w.SessionTabs.Items.Cast<MainWindow.SessionTab>().ToArray();
        static T Field<T>(MainWindow w, string name) => (T)typeof(MainWindow).GetField(name, privateInstance)!.GetValue(w)!;
        async Task OpenThree(MainWindow w)
        {
            for (int i = 0; i < 3; i++) await w.OpenServerAsync(server).WaitAsync(TimeSpan.FromSeconds(12));
            if (Tabs(w).Length != 3 || Tabs(w).Any(t => t.Pane.ActiveShell == null))
                throw new Exception("Expected three independently connected tabs.");
        }

        try
        {
            App.HandleRelaunch();
            var launched = Windows().Single(w => w != first);
            if (launched.SessionTabs.Items.Count != 0) throw new Exception("Relaunch duplicated a tab.");
            launched.Close();
            await OpenThree(first);
            first.NewWindowMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, first.NewWindowMenu));
            var second = Windows().Single(w => w != first);
            await OpenThree(second);
            await Tabs(second)[2].Pane.TerminalWeb.ExecuteScriptAsync("""
                terminal.textarea.dispatchEvent(new KeyboardEvent('keydown',
                    {key:'N',code:'KeyN',keyCode:78,which:78,ctrlKey:true,shiftKey:true,bubbles:true,cancelable:true}))
                """);
            for (int i = 0; i < 50 && Windows().Length < 3; i++) await Task.Delay(40);
            var third = Windows().Single(w => w != first && w != second);
            await OpenThree(third);
            var tools = Field<LocalTools>(first,"tools");
            tools.ApplyOptions(tools.Appearance, tools.Preferences with { Scrollback = 3000 });
            var next = store.Load();
            next.Groups.Add(new ServerGroup(Guid.NewGuid(), "common"));
            var commit = typeof(MainWindow).GetMethod("Commit", privateInstance)!;
            var shared = Field<object>(first,"group");
            var owner = shared.GetType().GetField("ImportOwner",privateInstance)!;
            owner.SetValue(shared,first);
            try
            {
                first.Close();
                if (!first.IsVisible || commit.Invoke(second, [next, "fixture"]) is not false || store.Load().Groups.Count != 0)
                    throw new Exception("A parallel workspace edit or close escaped the import guard.");
            }
            finally { owner.SetValue(shared,null); }
            var saved = commit.Invoke(second, [next, "fixture"]);
            if (saved is not true || store.Load().Groups.Count != 1) throw new Exception("Shared save failed.");
            for (int i=0; i<90 && Windows().Any(w=>!Tabs(w)[0].Pane.RendererSleeping); i++)
                await Task.Delay(100);
            int index = 0;
            foreach (var w in Windows())
            {
                var tabs = Tabs(w);
                if (w.Owner != null || !ReferenceEquals(tools,Field<LocalTools>(w,"tools")) ||
                    !ReferenceEquals(next,Field<Workspace>(w,"workspace")) ||
                    !w.ServerTree.Items.OfType<ServerTreeNode>().Any(t=>t.Name=="common"))
                    throw new Exception("One of the windows lost the shared workspace.");
                var hidden = tabs[0].Pane.TerminalWeb.CoreWebView2;
                if (!hidden.IsSuspended || hidden.MemoryUsageTargetLevel != CoreWebView2MemoryUsageTargetLevel.Low)
                    throw new Exception("Idle terminal did not enter low memory mode.");
                w.SessionTabs.SelectedIndex = index++;
                w.UpdateLayout();
                var pane = ((MainWindow.SessionTab)w.SessionTabs.SelectedItem).Pane;
                if (pane.TerminalWeb.CoreWebView2.IsSuspended || pane.TerminalWeb.CoreWebView2.MemoryUsageTargetLevel != CoreWebView2MemoryUsageTargetLevel.Normal ||
                    !pane.CommandSessions!().Where(t => !t.Other).Select(t => t.Pane).ToHashSet().SetEquals(tabs.Select(t => t.Pane)) ||
                    await pane.TerminalWeb.ExecuteScriptAsync("terminal.options.scrollback") != "3000")
                    throw new Exception("Window-local routing, memory target or preference propagation failed.");
            }
            var surviving = Tabs(third)[2].Pane;
            var live = surviving.ActiveShell;
            first.Close();
            second.Close();
            if (Windows().Length != 1 || !third.IsVisible || !ReferenceEquals(live, surviving.ActiveShell) || live == null)
                throw new Exception("Closing earlier windows changed the remaining shell.");
            live.Send("fixture-check\r");
            for (int i=0; i<60 && await TerminalHas(surviving,"input-received")!="true"; i++) await Task.Delay(40);
            if (await TerminalHas(surviving,"input-received")!="true") throw new Exception("Remaining SSH shell unresponsive.");
            Click(surviving, "FilesMode");
            for (int i=0; i<60 && surviving.RemoteTree.SelectedItem == null; i++) await Task.Delay(50);
            await CheckLargeFolderTree(surviving, (SessionPane.FolderNode)surviving.RemoteTree.Items[0]);
            Console.WriteLine("PASS 3 independent windows x 3 live SSH tabs via menu and Ctrl+Shift+N, relaunch, import guard, shared workspace and scrollback, low/normal memory hints, window-local command targets and surviving SSH after two closes.");
        }
        finally { foreach (var w in Windows()) w.Close(); }
    }
}
