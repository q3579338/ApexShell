using System.Text.Json;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class SessionHost
{
    private readonly Dictionary<string, ManualResetEventSlim> pauses = new(StringComparer.Ordinal);
    private sealed class TransferProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long bytes) => report(bytes);
    }

    private async Task<object> PlannedTransferAsync(string method, JsonElement args, string operationId, CancellationToken token)
    {
        var id = Identifier(args.GetProperty("sessionId"));
        var local = args.GetProperty("localPath").GetString();
        bool upload = method is "sftp.upload" or "sftp.uploadFolder";
        bool folder = method is "sftp.uploadFolder" or "sftp.downloadMany";
        if (string.IsNullOrWhiteSpace(local) || !Path.IsPathFullyQualified(local) || folder != Directory.Exists(local) ||
            upload && !folder && !File.Exists(local) || (!folder || upload) && Path.GetFileName(Path.TrimEndingDirectorySeparator(local)) == "")
            throw new ArgumentException("请重新选择本机文件或目录。");
        var remote = method == "sftp.downloadMany"
            ? args.GetProperty("remotePaths").EnumerateArray().Select(RemotePath).ToArray()
            : new[] { RemotePath(args.GetProperty("remotePath")) };
        if (remote.Length == 0) throw new ArgumentException("请选择要下载的项目。");
        var replace = upload && args.TryGetProperty("replace", out var flag) && flag.GetBoolean();
        var tab = Find(id);
        using var resume = new ManualResetEventSlim(true);
        lock (gate) pauses.Add(operationId, resume);
        try
        {
            return await WithFilesAsync(tab, async (files, ct) =>
            {
                // Plan before writing. Names from the network are always a single safe child
                // of the picked directory. No renderer-supplied absolute local paths.
                var plans = new List<TransferPlan>();
                var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in remote)
                {
                    string target = local;
                    if (!upload && folder)
                    {
                        try { target = RemoteFiles.LocalChild(local, path[(path.LastIndexOf('/') + 1)..]); }
                        catch (IOException) { throw new FileActionException("文件名无法安全保存，请先在远端重命名。"); }
                        if (!roots.Add(target)) throw new FileActionException("多个项目在本机同名，请分开下载。");
                    }
                    var items = await files.PlanAsync(upload, target, path, ct);
                    if (!folder && (items.Count != 1 || items[0].Directory))
                        throw new FileActionException("所选项目不是普通文件，请使用文件夹传输。");
                    plans.AddRange(items);
                }
                int skipped = 0;
                if (!replace)
                {
                    skipped = plans.RemoveAll(p => p.Replace);
                    if (skipped > 0 && !folder)
                        throw new FileActionException("目标文件已存在，未覆盖。");
                }
                long total = plans.Sum(plan => plan.Size), done = 0, last = 0;
                for (int i = 0; i < plans.Count; i++)
                {
                    var plan = plans[i];
                    void Report(long offset)
                    {
                        resume.Wait(ct);
                        long now = Environment.TickCount64;
                        if (last != 0 && now - last < 100 && (i + 1 < plans.Count || done + offset < total)) return;
                        last = now;
                        emit(new { @event = "sftp.bytes", sessionId = id, operationId, bytes = done + offset, total,
                            index = i + 1, count = plans.Count, name = Path.GetFileName(plan.Local) });
                    }
                    Report(0);
                    try { await files.TransferAsync(plan, new TransferProgress(Report), ct); }
                    catch
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                        try { await files.DiscardPartialAsync(plan, cleanup.Token); }
                        catch { /* Preserve the original error if the connection is gone. */ }
                        throw;
                    }
                    done += plan.Size;
                }
                return new { ok = true, completed = plans.Count, skipped };
            }, token);
        }
        finally { lock (gate) pauses.Remove(operationId); }
    }
}
