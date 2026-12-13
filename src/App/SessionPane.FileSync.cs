using System.IO;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class SessionPane
{
    // Pin the actual SFTP client reviewed by the user. Never substitute a different tab
    // or a reconnected transport, even if its profile and displayed address match.
    internal sealed record SyncTarget(SessionPane Pane, ServerProfile Profile, RemoteFiles Remote, CancellationToken Lifetime)
    {
        internal string Position { get; init; } = "";
        internal bool IsCurrent => !Lifetime.IsCancellationRequested && Pane.ActiveShell != null &&
            ReferenceEquals(Pane.files, Remote);

        internal async Task<bool> UploadAsync(FileInfo source, string destination, bool overwrite,
            IProgress<long> progress, CancellationToken cancellation)
        {
            if (!IsCurrent) throw new IOException(Ui.T("连接已断开"));
            if (Pane.transfers.Rows.Any(row => row.Plan.Upload && row.Plan.Remote == destination &&
                row.State is not (TransferState.Cancelled or TransferState.Finished)))
                throw new IOException(Ui.T("传输队列中已有相同目标。"));

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(Lifetime, cancellation);
            var token = linked.Token;
            bool sent = await Task.Run(async () =>
            {
                var plans = await Remote.PlanAsync(true, source.FullName, destination, token);
                if (plans is not [{ Directory: false } plan] || plan.Size != source.Length ||
                    plan.Modified != source.LastWriteTimeUtc.Ticks)
                    throw new IOException(Ui.T("本地文件已变化，请重新确认。"));
                if (plan.Replace && !overwrite) return false;
                try { await Remote.TransferAsync(plan, progress, token); }
                catch
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    try { await Remote.DiscardPartialAsync(plan, cleanup.Token); }
                    catch (Exception error)
                    {
                        throw new IOException(Ui.F($"未确认完成，请检查远端及临时文件 {plan.Partial}。{error.Message}"), error);
                    }
                    throw;
                }
                return true;
            }, token);
            if (sent && IsCurrent && Pane.currentPath == RemoteFiles.Parent(destination) && Pane.fileAction == null)
                _ = Pane.NavigateAsync(Pane.currentPath);
            return sent;
        }
    }

    internal SyncTarget? GetSyncTarget() =>
        ActiveShell != null && files != null && connection is { IsCancellationRequested: false } live
            ? new(this, server, files, live.Token) : null;
}
