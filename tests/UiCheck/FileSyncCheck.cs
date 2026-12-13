using System.Diagnostics;
using System.IO;
using System.Windows;
using SshWorkbench.Core;
using SshWorkbench.Desktop;
using SyncState = SshWorkbench.Desktop.FileSyncWindow.Outcome;

internal static partial class Program
{
    // Called only by the isolated TabLatencyCase fixture. Each loopback server has
    // an independent chroot, host key and temporary test account.
    private static async Task CheckFileSync(MainWindow window, ServerProfile first, string data,
        PortableVault vault, string destination)
    {
        if (first.Host != "127.0.0.1" || first.Route != null || window.CommandSessions().Any())
            throw new InvalidOperationException("Expected an empty loopback fixture workspace.");
        var start = new ProcessStartInfo("python")
        {
            CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "fixture.py"));
        using var fixture = Process.Start(start) ?? throw new IOException("Cannot launch second loopback fixture.");
        FileSyncWindow? dialog = null;
        try
        {
            var hello = await fixture.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
            if (hello?.Split(' ') is not [var port, var fingerprint, var phrase]) throw new IOException("Second fixture failed.");
            var second = first with { Id = Guid.NewGuid(), Port = int.Parse(port), Name = "回环服务器 B" };
            new HostPins(data, vault).Verify(new(second.Host, second.Port, "ssh-ed25519", fingerprint), _ => true);
            new PortableCredentials(data, vault).Save(second, phrase);
            foreach (var profile in new[] { first, first, second })
                await window.OpenServerAsync(profile).WaitAsync(TimeSpan.FromSeconds(16));
            for (int i = 0; i < 120 && window.CommandSessions().Count(t => t.Pane.GetSyncTarget() != null) != 3; i++)
                await Task.Delay(50);
            if (window.CommandSessions().Count(t => t.Pane.GetSyncTarget() != null) != 3 || window.FileSyncTargets().Length != 2)
                throw new Exception("Expected three connected tabs, two distinct SFTP targets.");
            dialog = new FileSyncWindow(window) { ShowActivated = false };
            dialog.Show();
            dialog.UpdateLayout();
            var rows = dialog.Targets.Items.Cast<FileSyncWindow.Row>().ToArray();
            var a = rows.Single(row => row.Target.Profile.Port == first.Port);
            var b = rows.Single(row => row.Target.Profile.Port == second.Port);
            if (rows.Any(row => row.Selected) || dialog.Overwrite.IsChecked == true || dialog.Review.IsEnabled)
                throw new Exception("Unexpected selection or overwrite default.");
            string local = Path.Combine(data, "同步 demo.txt");
            const string remote = "/documents/同步 demo.txt";
            File.WriteAllText(local, "fixture original");
            dialog.SourcePath.Text = local;
            a.Selected = b.Selected = true;
            dialog.RemoteFolder.Text = "/documents/../";
            Press(dialog.Review);
            if (dialog.Confirm.IsVisible) throw new Exception("Path traversal was accepted.");
            dialog.RemoteFolder.Text = "/documents";
            void ReviewFiles()
            {
                Press(dialog.Review);
                dialog.UpdateLayout();
                if (!dialog.Confirm.IsVisible || !dialog.ReviewPaths.Text.Contains(remote) || dialog.Targets.Items.Count != 2)
                    throw new Exception("Incorrect upload preview: " + dialog.Summary.Text);
            }
            async Task ConfirmFiles(SyncState left, SyncState right)
            {
                Press(dialog.Confirm);
                Press(dialog.Confirm);
                for (int i = 0; i < 400 && !dialog.Review.IsVisible; i++) await Task.Delay(50);
                if (!dialog.Review.IsVisible || a.State != left || b.State != right || dialog.Overwrite.IsChecked == true)
                    throw new Exception($"Unexpected outcome {a.State} {a.Status} / {b.State} {b.Status}: {dialog.Summary.Text}");
            }
            async Task VerifyBytes(FileSyncWindow.Row row, string expected)
            {
                string copy = Path.Combine(data, Guid.NewGuid().ToString("N") + ".txt");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                await row.Target.Remote.DownloadAsync(remote, copy, false, timeout.Token);
                if (File.ReadAllText(copy) != expected ||
                    (await row.Target.Remote.ListAsync("/documents", timeout.Token)).Any(entry => entry.Name.EndsWith(".partial")))
                    throw new Exception("Incorrect remote bytes or leftover temporary file.");
            }
            ReviewFiles();
            Capture(dialog, Path.Combine(destination, "file-sync-review.png"));
            Press(dialog.Back);
            foreach (var row in rows)
                if (await row.Target.Remote.ExistsAsync(remote, CancellationToken.None))
                    throw new Exception("A canceled preview wrote to a server.");
            ReviewFiles();
            File.AppendAllText(local, " changed after review");
            await ConfirmFiles(SyncState.Failed, SyncState.Failed);
            foreach (var row in rows)
                if (await row.Target.Remote.ExistsAsync(remote, CancellationToken.None))
                    throw new Exception("Changed source was uploaded without a fresh confirmation.");
            File.WriteAllText(local, "fixture original");
            ReviewFiles();
            await ConfirmFiles(SyncState.Completed, SyncState.Completed);
            foreach (var row in rows) await VerifyBytes(row, "fixture original");
            File.WriteAllText(local, "fixture replacement");
            ReviewFiles();
            await ConfirmFiles(SyncState.Skipped, SyncState.Skipped);
            foreach (var row in rows) await VerifyBytes(row, "fixture original");
            dialog.Overwrite.IsChecked = true;
            ReviewFiles();
            await ConfirmFiles(SyncState.Completed, SyncState.Completed);
            foreach (var row in rows) await VerifyBytes(row, "fixture replacement");
            Console.WriteLine("PASS two isolated SFTP roots, duplicate tabs, invalid directory, dismiss, changed source, upload, skip and one-shot overwrite.");
            File.WriteAllText(local, "only A");
            dialog.Overwrite.IsChecked = true;
            ReviewFiles();
            b.Target.Pane.Disconnect();
            await b.Target.Pane.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(16));
            for (int i = 0; i < 100 && b.Target.Pane.GetSyncTarget() == null; i++) await Task.Delay(60);
            var replacement = b.Target.Pane.GetSyncTarget() ?? throw new Exception("No replacement SFTP session.");
            await ConfirmFiles(SyncState.Completed, SyncState.Failed);
            await VerifyBytes(a, "only A");
            await VerifyBytes(new FileSyncWindow.Row(replacement), "fixture replacement");
            dialog.UpdateLayout();
            Capture(dialog, Path.Combine(destination, "file-sync-results.png"));
            Console.WriteLine("PASS one target succeeded, reconnected peer was excluded and retained old bytes.");
        }
        finally
        {
            dialog?.Close();
            foreach (var entry in window.CommandSessions().ToArray()) entry.Pane.Disconnect();
            fixture.StandardInput.Close();
            await fixture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
        }
    }
}
