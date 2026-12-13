using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    // Run through the same isolated-desktop gate as the full UI suite. No SSH
    // transport is opened and the pane never initializes its terminal browser.
    private static int CheckDirectoryTreeOnly()
    {
        var scratch = Directory.CreateTempSubdirectory("apex-tree-");
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/ApexShell;component/Theme.xaml")
            });
            using var vault = PortableVault.Create(scratch.FullName,Guid.NewGuid().ToString("N"));
            var pane = new SessionPane(new ServerProfile(Guid.NewGuid(),"tree","127.0.0.1",22,"demo"),
                new SshTransport(new HostPins(scratch.FullName,vault)),PortableCredentials.Create(scratch.FullName,vault),
                scratch.FullName,_ => null,new LocalTools(scratch.FullName,vault));
            var window = new Window { Width = 940, Height = 700, Content = pane, ShowActivated = false, ShowInTaskbar = false };
            int rounds = int.TryParse(Environment.GetEnvironmentVariable("APEXSHELL_TREE_ROUNDS"),out int value)
                ? Math.Clamp(value,1,50) : 3;
            int status = 1;
            app.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    window.Show();
                    await pane.Dispatcher.InvokeAsync(pane.UpdateLayout,DispatcherPriority.Loaded);
                    if (!pane.RemoteTree.IsVisible) throw new Exception("Remote tree is hidden in the isolated pane.");
                    typeof(SessionPane).GetMethod("SyncDirectoryTree",BindingFlags.NonPublic|BindingFlags.Instance)!
                        .Invoke(pane,["/",Array.Empty<RemoteEntry>()]);
                    await pane.Dispatcher.InvokeAsync(pane.UpdateLayout,DispatcherPriority.ContextIdle);
                    Console.WriteLine($"Isolated directory tree, {rounds} rounds, viewport {pane.RemoteTree.ActualWidth:F0} x {pane.RemoteTree.ActualHeight:F0}.");
                    for (int i=1; i<=rounds; i++)
                    {
                        Console.WriteLine($"Directory tree round {i}/{rounds}.");
                        await CheckLargeFolderTree(pane,(SessionPane.FolderNode)pane.RemoteTree.Items[0]);
                    }
                    status = 0;
                }
                catch (Exception error) { Console.Error.WriteLine(error); }
                finally { pane.Close(); window.Close(); app.Shutdown(); }
            });
            app.Run();
            return status;
        }
        finally { scratch.Delete(true); }
    }

    private static async Task CheckDirectoryTracking(SessionPane pane,string destination)
    {
        async Task WaitPath(string path,int count)
        {
            for (int i=0;i<110;i++)
            {
                if (pane.RemoteLocation.Text == path && pane.FileGrid.Items.Count == count && pane.FileToolbar.IsEnabled &&
                    pane.RemoteTree.SelectedItem is SessionPane.FolderNode { Path:var current } && current == path) return;
                await Task.Delay(35);
            }
            throw new Exception($"Expected {path}, saw {pane.RemoteLocation.Text}, tree={(pane.RemoteTree.SelectedItem as SessionPane.FolderNode)?.Path}, count={pane.FileGrid.Items.Count}, {pane.FileStatus.Text}");
        }
        const string path = "/documents/.config demo";
        var session = pane.ActiveShell!;
        await WaitPath("/",2);
        if (pane.AutoPath.IsChecked!=true || pane.FollowPath.IsChecked || !pane.RemoteTree.IsVisible) throw new Exception("Unexpected default folder sync.");
        var root = (SessionPane.FolderNode)pane.RemoteTree.Items[0];
        var docs = root.Children.Single(t => t.Path=="/documents");
        TreeViewItem Row(SessionPane.FolderNode node) => Visuals<TreeViewItem>(pane.RemoteTree).Single(t => t.Header == node);
        pane.FocusTerminal();
        session.Send("fixture-cwd\r");
        await WaitPath(path,3);
        if (!docs.IsExpanded || !await TerminalOwnsInput(pane) || !pane.FileGrid.Items.Cast<SessionPane.FileRow>().Any(x=>x.Kind=="YAML 文件"))
            throw new Exception("Prompt navigation changed input focus or failed to expand path.");
        await Task.Delay(240);
        if (!Visuals<System.Windows.Shapes.Path>(pane.RemoteTree).Any(element => element.Fill is System.Windows.Media.SolidColorBrush brush &&
            brush.Color.ToString() is "#FFFFF7D2" or "#FFFBDA79")) throw new Exception("Missing folder icons.");
        CaptureElement(pane.FileArea,Path.Combine(destination,"live-folders-125.png"));
        var source = pane.FileGrid.ItemsSource;
        pane.FileGrid.SelectedItem = pane.FileGrid.Items.Cast<SessionPane.FileRow>().Single(x => x.Name == "report.json");
        Click(pane,"FileFilterButton");
        pane.FileFilter.Text = "YaMl";
        if (!pane.FileFilterBar.IsVisible || pane.FileGrid.Items.Cast<SessionPane.FileRow>().Single().Name != "settings.yaml" ||
            pane.FileGrid.SelectedItems.Count != 0 || pane.DownloadButton.IsEnabled || pane.FileFilterCount.Text != "1 / 3" ||
            !ReferenceEquals(source,pane.FileGrid.ItemsSource) || !docs.Children.Single(x => x.Path == path).Children.Any(x => x.Name == "logs"))
            throw new Exception("Local file filtering changed the source, hid a tree node or kept a hidden selection.");
        pane.FileArea.UpdateLayout();
        CaptureElement(pane.FileArea,Path.Combine(destination,"live-file-filter-125.png"));
        pane.RefreshRemote.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,pane.RefreshRemote));
        await WaitPath(path,1);
        if (ReferenceEquals(source,pane.FileGrid.ItemsSource) || pane.FileFilter.Text != "YaMl" || pane.FileFilterCount.Text != "1 / 3")
            throw new Exception("Same-directory refresh lost the file filter.");
        pane.FileFilter.Text = "absent.fixture";
        if (pane.FileGrid.Items.Count != 0 || pane.FileFilterCount.Text != "0 / 3")
            throw new Exception("Empty file filter result was not shown.");
        var escape = new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(pane.FileFilter)!,Environment.TickCount,Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        pane.FileFilter.RaiseEvent(escape);
        if (!escape.Handled || pane.FileFilterBar.IsVisible || pane.FileGrid.Items.Count != 3)
            throw new Exception("Escape did not close the filter and restore the file list.");
        Click(pane,"FileFilterButton");
        pane.FileFilter.Text = "logs";
        Click(pane,"ClearFileFilter");
        if (pane.FileFilterBar.IsVisible || pane.FileGrid.Items.Count != 3) throw new Exception("Clear filter failed.");
        Click(pane,"FileFilterButton");
        pane.FileFilter.Text = "report";
        Row(docs).IsSelected = true;
        await WaitPath("/documents",1);
        if (pane.FileFilterBar.IsVisible || pane.FileFilter.Text.Length != 0) throw new Exception("Filter leaked to another folder.");
        Console.WriteLine("PASS SFTP local name filter, hidden selection, full tree, refresh, no matches, Escape, clear and folder change.");
        var hidden = docs.Children.Single(t=>t.Path==path);
        Row(hidden).IsSelected = true;
        await WaitPath(path,3);
        pane.AutoPath.IsChecked=false;
        pane.AutoPath.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,pane.AutoPath));
        session.Send("fixture-home\r");
        await Task.Delay(350);
        await WaitPath(path,3);
        pane.AutoPath.IsChecked=true;
        pane.AutoPath.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,pane.AutoPath));
        await WaitPath("/",2);
        session.Send("fixture-osc\r");
        await WaitPath(path+"/logs",0);
        await Task.Delay(200);
        await WaitPath(path+"/logs",0);
        session.Send("fixture-osc-home\r");
        await WaitPath("/",2);
        if (await TerminalHas(pane,"unexpected-input")=="true") throw new Exception("Implicit terminal command sent by directory navigation.");
        Console.WriteLine("PASS live SFTP folder tree, hidden directories with spaces, colored Bash prompt, no focus theft, click navigation, pause/resume, OSC 7 precedence, no injected command.");
        await CheckLargeFolderTree(pane,root);
    }

    private static async Task CheckLargeFolderTree(SessionPane pane,SessionPane.FolderNode root)
    {
        const int count = 12000;
        var sync = typeof(SessionPane).GetMethod("SyncDirectoryTree",BindingFlags.NonPublic|BindingFlags.Instance)!;
        var original = pane.FileGrid.Items.Cast<SessionPane.FileRow>().Select(r => r.Entry).ToArray();
        var entries = Enumerable.Range(0,count).Select(i => new RemoteEntry($"dir-{i:D5}",$"/dir-{i:D5}",true,false,0,DateTime.UnixEpoch))
            .Append(new RemoteEntry("link","/link",true,true,0,DateTime.UnixEpoch))
            .Append(new RemoteEntry("text","/text",false,false,0,DateTime.UnixEpoch)).ToArray();
        async Task Sync(string path,RemoteEntry[] listing)
        {
            var tree = pane.RemoteTree;
            var viewport = Visuals<ScrollViewer>(tree).First();
            var content = Visuals<ScrollContentPresenter>(viewport).First();
            var watch = Stopwatch.StartNew();
            double Ms() => watch.Elapsed.TotalMilliseconds;
            double loaded = -1, selected = -1, input = -1, layout = -1, visible = -1;
            double lastBeat = 0, maxGap = 0, longest = 0;
            int passes = 0, operations = 0;
            var running = new Dictionary<DispatcherOperation,double>();
            var slowest = DispatcherPriority.Inactive;
            var heartbeat = new DispatcherTimer(DispatcherPriority.Input,tree.Dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
            void Beat(object? sender,EventArgs e)
            {
                double now = Ms();
                maxGap = Math.Max(maxGap,now-lastBeat);
                lastBeat = now;
            }
            void Started(object? sender,DispatcherHookEventArgs e) => running[e.Operation] = Ms();
            void Ended(object? sender,DispatcherHookEventArgs e)
            {
                if (!running.Remove(e.Operation,out var begin)) return;
                operations++;
                double length = Ms()-begin;
                if (length > longest) { longest = length; slowest = e.Operation.Priority; }
            }
            bool IsTarget(TreeViewItem row) => row.IsSelected && row.Header is SessionPane.FolderNode n && n.Path == path;
            bool InView(TreeViewItem row)
            {
                var header = row.Template.FindName("PART_Header",row) as FrameworkElement ?? row;
                var position = header.TranslatePoint(new Point(),content);
                return header.IsVisible && position.Y >= -1 && position.Y + Math.Min(21,header.ActualHeight) <= content.ActualHeight+1 &&
                    position.X < content.ActualWidth && position.X + header.ActualWidth > 0;
            }
            void Selected(object sender,RoutedPropertyChangedEventArgs<object> e)
            {
                if (e.NewValue is SessionPane.FolderNode node && node.Path == path) selected = Ms();
            }
            void LaidOut(object? sender,EventArgs e) => passes++;
            tree.SelectedItemChanged += Selected;
            tree.LayoutUpdated += LaidOut;
            tree.Dispatcher.Hooks.OperationStarted += Started;
            tree.Dispatcher.Hooks.OperationCompleted += Ended;
            heartbeat.Tick += Beat;
            heartbeat.Start();
            try
            {
                // This marker is queued immediately before the application's Loaded-priority
                // selection callback. Separate UI work from a potentially starved idle queue.
                _ = tree.Dispatcher.InvokeAsync(() => { loaded = Ms(); },DispatcherPriority.Loaded);
                sync.Invoke(pane,[path,listing]);
                double model = Ms();
                await tree.Dispatcher.InvokeAsync(() =>
                {
                    input = Ms();
                    tree.UpdateLayout();
                    layout = Ms();
                    var row = Visuals<TreeViewItem>(tree).FirstOrDefault(IsTarget);
                    if (row != null && InView(row)) visible = Ms();
                },DispatcherPriority.Input);
                if (path != "/") Console.WriteLine($"Tree input {path}: visible={visible:F1} ms, viewport={viewport.VerticalOffset:F1}+{viewport.ViewportHeight:F1}/{viewport.ExtentHeight:F1}.");
                var idleCheck = tree.Dispatcher.InvokeAsync(tree.UpdateLayout,DispatcherPriority.ContextIdle);
                try { await idleCheck.Task.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (TimeoutException) { idleCheck.Abort(); }
                double idle = Ms();
                Beat(null,EventArgs.Empty);
                var rows = Visuals<TreeViewItem>(tree).ToArray();
                var target = rows.SingleOrDefault(IsTarget);
                double y = target?.TranslatePoint(new Point(),tree).Y ?? double.NaN;
                if (visible < 0 && target != null && InView(target)) visible = idle;
                var selection = selected < 0 ? "unchanged" : selected.ToString("F1");
                Console.WriteLine($"Synthetic folder tree: {listing.Length} entries, {path}, cumulative ms: model={model:F1} loaded={loaded:F1} selected={selection} input={input:F1} layout={layout:F1} visible={visible:F1} idle={idle:F1}, max input gap={maxGap:F1} ms, ops={operations} longest={slowest}/{longest:F1} ms, passes={passes} rows={rows.Length} y={y:F1}/{tree.ActualHeight:F1}.");
                if (!idleCheck.Task.IsCompletedSuccessfully || visible > 800 || maxGap > 800 || idle > 2000)
                    throw new Exception($"Directory tree stalled at {path}.");
                if (rows.Length is < 1 or > 200 || target == null || !InView(target) || tree.SelectedItem != target.Header)
                    throw new Exception($"Virtual folder selection or viewport failed for {path}.");
            }
            finally
            {
                heartbeat.Stop();
                heartbeat.Tick -= Beat;
                tree.Dispatcher.Hooks.OperationStarted -= Started;
                tree.Dispatcher.Hooks.OperationCompleted -= Ended;
                tree.SelectedItemChanged -= Selected;
                tree.LayoutUpdated -= LaidOut;
            }
        }
        try
        {
            await Sync("/",entries);
            var children = root.Children;
            int realized = Visuals<TreeViewItem>(pane.RemoteTree).Count();
            if (children.Length != count || realized is < 2 or > 200)
                throw new Exception($"Expected {count} virtual folders, got {children.Length} and {realized} realized controls.");
            await Sync(children[^1].Path,[]);
            if (!Visuals<TreeViewItem>(pane.RemoteTree).Any(t => t.Header == children[^1] && t.IsSelected))
                throw new Exception("Last directory was not realized and selected.");
            await Sync("/",entries);
            if (root.Children != children || !children[^1].LoadedChildren)
                throw new Exception("Refreshing unchanged folders replaced their loaded subtrees.");

            var middle = children[count/2];
            var branch = Enumerable.Range(0,80).Select(i => new RemoteEntry($"d-{i}",$"{middle.Path}/d-{i}",true,false,0,DateTime.UnixEpoch)).ToArray();
            await Sync(middle.Path,branch);
            var nested = middle.Children[^1];
            await Sync(nested.Path,[new RemoteEntry("leaf",nested.Path+"/leaf",true,false,0,DateTime.UnixEpoch)]);
            var leaf = nested.Children.Single();
            await Sync(leaf.Path,[]);
            await Sync(middle.Path,branch);
            var middleRow = Visuals<TreeViewItem>(pane.RemoteTree).Single(t => t.Header == middle);
            if (middleRow.Template.FindName("Arrow",middleRow) is not ToggleButton { IsChecked:true, IsVisible:true } arrow)
                throw new Exception("The expanded branch did not expose an open disclosure button.");
            arrow.SetCurrentValue(ToggleButton.IsCheckedProperty,false);
            await pane.Dispatcher.InvokeAsync(pane.RemoteTree.UpdateLayout,DispatcherPriority.Input);
            if (middle.IsExpanded || pane.RemoteTree.SelectedItem != middle)
                throw new Exception("Collapsing the selected branch lost selection or retained the expanded flag.");
            async Task TreeKey(Key key,bool expanded)
            {
                var tree = pane.RemoteTree;
                var press = new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(tree)!,Environment.TickCount,key)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                tree.RaiseEvent(press);
                await tree.Dispatcher.InvokeAsync(tree.UpdateLayout,DispatcherPriority.Input);
                if (!press.Handled || middle.IsExpanded != expanded || tree.SelectedItem != middle)
                    throw new Exception($"Folder key {key} lost selection or set the wrong expansion state.");
            }
            await TreeKey(Key.Right,true);
            await TreeKey(Key.Left,false);
            await TreeKey(Key.Right,true);
            if (!middle.IsExpanded || middle.Children[^1] != nested || !nested.IsExpanded || nested.Children.Single() != leaf)
                throw new Exception("Reopening a branch replaced an expanded descendant.");
            await Sync("/",entries);
            var viewer = Visuals<ScrollViewer>(pane.RemoteTree).First();
            viewer.ScrollToBottom();
            await pane.Dispatcher.InvokeAsync(pane.RemoteTree.UpdateLayout,DispatcherPriority.Input);
            if (pane.RemoteTree.SelectedItem != root || !Visuals<TreeViewItem>(pane.RemoteTree).Any(t => t.Header == children[^1]))
                throw new Exception("Scrolling alone should expose the last row without changing selection.");
            viewer.ScrollToTop();
            await pane.Dispatcher.InvokeAsync(pane.RemoteTree.UpdateLayout,DispatcherPriority.Input);
            if (viewer.VerticalOffset != 0 || pane.RemoteTree.SelectedItem != root)
                throw new Exception("Scrolling back lost the root.");

            // A later directory notification supersedes both pending selections before the next layout.
            bool stale = false;
            void Changed(object sender,RoutedPropertyChangedEventArgs<object> e)
            {
                if (e.NewValue == children[2] || e.NewValue == children[^1]) stale = true;
            }
            pane.RemoteTree.SelectedItemChanged += Changed;
            try
            {
                sync.Invoke(pane,[children[2].Path,Array.Empty<RemoteEntry>()]);
                sync.Invoke(pane,[children[^1].Path,Array.Empty<RemoteEntry>()]);
                await Sync(leaf.Path,[]);
            }
            finally { pane.RemoteTree.SelectedItemChanged -= Changed; }
            if (stale || pane.RemoteTree.SelectedItem != leaf || !middle.IsExpanded || !nested.IsExpanded)
                throw new Exception("A stale selection won over a nested destination.");
            await Sync("/",[new RemoteEntry("added","/added",true,false,0,DateTime.UnixEpoch),..entries]);
            await Sync(leaf.Path,[]);
            if (pane.RemoteTree.SelectedItem != leaf || root.Children[count/2+1] != middle)
                throw new Exception("A parent refresh replaced the active branch.");
            Console.WriteLine($"PASS SFTP {count} folders, {realized} realized rows, last row, scrolling, nested expansion, arrow, Left/Right, latest selection, subtree reuse and refresh, links and files excluded.");
        }
        finally { await Sync("/",original); }
    }
}
