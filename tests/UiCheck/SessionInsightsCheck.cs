using System.Windows;
using System.Windows.Controls;
using System.IO;
using SshWorkbench.Core;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckSessionInsights(MainWindow first, ServerProfile profile, string destination)
    {
        var peer = first.OpenWorkspaceWindow();
        try
        {
            await first.OpenServerBatchAsync([profile.Id, profile.Id]);
            await peer.OpenServerAsync(profile);
            var tabs = first.CommandSessions().Select(t=>t.Pane).ToArray();
            if (tabs.Length != 3 || tabs.Any(p=>p.ActiveShell == null)) throw new Exception("Missing sessions.");
            var source = ((MainWindow.SessionTab)first.SessionTabs.SelectedItem).Pane;
            var hidden = tabs.Single(t=>!t.IsVisible);
            var existing = hidden.ActiveShell;
            await Task.Delay(600);
            if (!await hidden.SleepRendererAsync() || !hidden.RendererSleeping ||
                await source.SleepRendererAsync() || hidden.ActiveShell!=existing)
                throw new Exception("Hidden renderer suspend or foreground exclusion failed.");
            Console.WriteLine("PASS suspended idle WebView only, live transport preserved.");
            source.ShowCommands();
            await Task.Delay(200);
            var commands = source.QuickCommands;
            commands.RightTarget.SelectedIndex = 1;
            commands.Preview.Text = "fixture-compare";
            Click(commands,"SendEdited");
            var review = source.PendingReview ?? throw new Exception("Review missing.");
            if (review.CompareOutput.IsChecked==true) throw new Exception("Compare must be opt-in.");
            review.CompareOutput.IsChecked = true;
            review.OtherWindows.IsChecked = true;
            Press(review.Confirm);
            SessionInsights View() => first.OwnedWindows.OfType<SessionInsights>().Single();
            var view = View();
            SessionInsights.Item[] Rows() => view.GridRows.Items.Cast<SessionInsights.Item>().ToArray();
            for(int i=0;i<65 && (Rows().Length!=3 || Rows().Any(r=>r.State!="prompt"));i++) await Task.Delay(70);
            foreach(var row in Rows()) Console.WriteLine($"{row.Source} {row.State} {row.Status} [{row.Text}]");
            if (Rows().Length!=3 || Rows().Any(r=>r.State!="prompt") ||
                Rows().Count(r=>r.Text=="回环结果 相同")!=2 || Rows().Count(r=>r.Text=="回环结果 唯一")!=1 ||
                Rows().Select(r=>r.Status).Distinct().Count()!=2 || hidden.RendererSleeping || hidden.ActiveShell!=existing)
                throw new Exception("Incorrect output grouping or wake.");
            Capture(view,Path.Combine(destination,"compare.png"));
            view.Close();
            Console.WriteLine("PASS 3 sessions, 2 matching, 1 different, incoming data woke the same idle SSH tab.");
            void Menu(int index) => first.SessionActions.Items.OfType<MenuItem>().ElementAt(index)
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Menu(0);
            view = View();
            view.Query.Text = "回环结果";
            await view.RunAsync();
            if (Rows().Length!=3) throw new Exception("Cross-window search incomplete.");
            await Task.Delay(160);
            Capture(view,Path.Combine(destination,"search.png"));
            view.GridRows.SelectedItem = Rows().Single(r=>r.Pane.TryGetTarget(out var p)&&p==hidden);
            await view.JumpAsync();
            if (((MainWindow.SessionTab)first.SessionTabs.SelectedItem).Pane!=hidden ||
                await hidden.QueryTerminalAsync("terminal.getSelection()==='回环结果'")!="true")
                throw new Exception("Search jump mismatch.");
            // Search across an xterm soft wrap, with the match ending on the next screen row.
            await hidden.QueryTerminalAsync("""terminal.write("\r\n"+"Z".repeat(terminal.cols-2)+"跨行匹配")""");
            await Task.Delay(200);
            Menu(0);
            view = View();
            view.Query.Text="跨行匹配";
            await view.RunAsync();
            if (Rows().Length!=1) throw new Exception("Missing soft-wrapped hit.");
            await view.JumpAsync();
            if (await hidden.QueryTerminalAsync("terminal.getSelection()==='跨行匹配'")!="true")
                throw new Exception("Soft wrap jump mismatch.");
            // The command bar must resolve templates too, and keep substituted values out of history.
            hidden.CommandInput.Text = "fixture-{{参数:操作=stream}}";
            var canceled = NextDialog<CommandParameters>(first,Ui.T("快捷命令参数"), dialog=>Press(dialog.Cancel));
            Press(hidden.SendButton);
            await canceled.WaitAsync(TimeSpan.FromSeconds(3));
            if (hidden.CommandInput.Text != "fixture-{{参数:操作=stream}}") throw new Exception("Canceled template lost.");
            var accepted = NextDialog<CommandParameters>(first,Ui.T("快捷命令参数"), dialog=>Press(dialog.Confirm));
            Press(hidden.SendButton);
            await accepted.WaitAsync(TimeSpan.FromSeconds(3));
            for (int i=0; i<80 && await TerminalHas(hidden,"stream-finished")!="true"; i++) await Task.Delay(50);
            var tools = (LocalTools)typeof(SessionPane).GetField("tools",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(hidden)!;
            if (await TerminalHas(hidden,"stream-finished")!="true" || tools.History.Any(h=>h.Contains("fixture-stream")))
                throw new Exception("Command-bar template send or history mismatch.");
            Console.WriteLine("PASS wrapped Chinese search, parameter dialog cancel, command-bar send and history exclusion.");
            Menu(1);
            view = View();
            await view.RunAsync();
            if (Rows().Length!=3 || Rows().Any(r=>r.State!="prompt" || r.Text.Contains("stream-"))) throw new Exception("Reopen failed.");
            view.Close();
            Console.WriteLine("PASS cross-window search, Unicode selection, jump and reopen comparison.");
        }
        finally { peer.Close(); }
    }
}
