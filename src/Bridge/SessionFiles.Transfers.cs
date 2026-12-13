using System.Text.Json;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class SessionHost
{
    private readonly Dictionary<string, ManualResetEventSlim> pauses = new(StringComparer.Ordinal);
    private readonly HashSet<string> discardOnCancel = new(StringComparer.Ordinal);
    private sealed class TransferProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long bytes) => report(bytes);
    }

    private static bool TransferFlag(JsonElement args, string name) =>
        args.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.True;

    private static TransferRequest NewTransfer(string method, JsonElement args)
    {
        var local = args.GetProperty("localPath").GetString();
        bool upload = method is "sftp.upload" or "sftp.uploadFolder";
        bool folder = method is "sftp.uploadFolder" or "sftp.downloadMany";
        if (string.IsNullOrWhiteSpace(local) || !Path.IsPathFullyQualified(local) || folder != Directory.Exists(local) ||
            upload && !folder && !File.Exists(local) || (!folder || upload) && Path.GetFileName(Path.TrimEndingDirectorySeparator(local)) == "")
            throw new ArgumentException("请重新选择本机文件或目录。");
        local = Path.GetFullPath(local);
        var remote = method == "sftp.downloadMany"
            ? args.GetProperty("remotePaths").EnumerateArray().Select(RemotePath).ToArray()
            : new[] { RemotePath(args.GetProperty("remotePath")) };
        if (remote.Length == 0) throw new ArgumentException("请选择要下载的项目。");
        // Older direct single-file callers used replace itself as confirmation.
        // Desktop download tokens and queued downloads require both flags.
        bool direct = method == "sftp.download" && !TransferFlag(args, "progress") && !TransferFlag(args, "queueOnly") &&
            !args.TryGetProperty("confirmed", out _);
        var replace = TransferFlag(args, "replace") && (upload || direct || TransferFlag(args, "confirmed"));
        var file = new FileInfo(local);
        return new(Guid.NewGuid(), DateTime.UtcNow.Ticks, upload, folder, local, remote, replace,
            file.Exists ? file.Length : null, file.Exists ? file.LastWriteTimeUtc.Ticks : null);
    }

    private static async Task<SavedTransfer> PrepareTransferAsync(RemoteFiles files, TransferRequest request, CancellationToken ct)
    {
        // Plan the entire selection before writing. Network names are always
        // single safe children of the directory authorized by the native picker.
        var plans = new List<TransferPlan>();
        var targets = TransferTargets(request);
        for (int i = 0; i < request.Remote.Length; i++)
        {
            var items = await files.PlanAsync(request.Upload, request.Upload ? request.Local : targets[i], request.Remote[i], ct);
            if (!request.Folder)
            {
                if (items is not [{ Directory: false } plan])
                    throw new FileActionException("所选项目不是普通文件，请使用文件夹传输。");
                if ((request.Upload ? plan.Size : plan.PreviousSize) != request.LocalSize ||
                    (request.Upload ? plan.Modified : plan.PreviousModified) != request.LocalModified)
                    throw new FileActionException(request.Upload ? "源文件已改变，请取消任务后重新添加。" : "目标文件已改变，已停止覆盖。请重新添加任务。");
            }
            plans.AddRange(items);
        }
        int skipped = request.Replace ? 0 : plans.RemoveAll(p => p.Replace);
        if (skipped > 0 && !request.Folder) throw new FileActionException("目标文件已存在，未覆盖。");
        return new(request, plans.ToArray(), skipped);
    }

    private async Task<object> PlannedTransferAsync(string method, JsonElement args, string operationId, CancellationToken token)
    {
        var tab = Find(Identifier(args.GetProperty("sessionId"))) ?? throw new InvalidOperationException("该 SSH 标签尚未连接或已关闭。");
        var journal = new TransferJournal(workspace, tab);
        if (method == "sftp.queue") return RestoreTransfers(tab, journal);

        bool discard = method == "sftp.discard";
        bool saved = discard || method == "sftp.continue";
        Guid id;
        SavedTransfer item;
        int index = 0;
        if (saved)
        {
            if (!TransferFlag(args, "confirmed") || !args.GetProperty("transferId").TryGetGuid(out id) ||
                args.TryGetProperty("remotePath", out _) || args.TryGetProperty("remotePaths", out _) || args.TryGetProperty("localPath", out _))
                throw new FileActionException(InvalidTransfer);
            lock (gate)
            {
                // An explicit cancellation can already have removed this job by
                // the time the renderer acknowledges the end of the operation.
                if (discard && !queueOwners.ContainsKey(id) && !journal.Exists(id)) return Ok;
                if (!queueOwners.TryGetValue(id, out var owner) || owner.Tab != tab || !runningTransfers.Add(id))
                    throw new FileActionException(InvalidTransfer);
            }
            try { (item, index) = journal.Read(id); }
            catch { lock (gate) runningTransfers.Remove(id); throw; }
        }
        else
        {
            item = new(NewTransfer(method, args));
            id = item.Request.Id;
            if (TransferFlag(args, "queueOnly"))
            {
                // This path does not wait for the SFTP gate. Additional selections
                // are durable even while the active job is paused.
                RegisterTransfer(tab, journal, item, false);
                return new { transferId = id, item.Request.Local };
            }
        }

        using var resume = new ManualResetEventSlim(true);
        try
        {
            if (discard && (item.Plans == null || index == item.Plans.Length || item.Plans[index].Directory))
            {
                ForgetTransfer(journal, id);
                return Ok;
            }
            if (!discard) lock (gate) pauses.Add(operationId, resume);
            return await WithFilesAsync(tab, async (files, ct) =>
            {
                async Task DiscardAsync(CancellationToken cleanup)
                {
                    try
                    {
                        if (item.Plans != null && index < item.Plans.Length)
                            await files.DiscardPartialAsync(item.Plans[index], cleanup);
                        ForgetTransfer(journal, id);
                    }
                    catch { throw new FileActionException("未能清理临时文件，请重试取消。"); }
                }

                if (discard)
                {
                    await DiscardAsync(ct);
                    return Ok;
                }
                try
                {
                    if (item.Plans == null)
                    {
                        item = await PrepareTransferAsync(files, item.Request, ct);
                        if (saved) journal.Save(item);
                        else
                        {
                            RegisterTransfer(tab, journal, item, true);
                            saved = true;
                        }
                    }
                    var plans = item.Plans!;
                    long total = plans.Sum(plan => plan.Size), done = plans.Take(index).Sum(plan => plan.Size), last = 0;
                    while (index < plans.Length)
                    {
                        var plan = plans[index];
                        void Report(long offset)
                        {
                            resume.Wait(ct);
                            long now = Environment.TickCount64;
                            if (last != 0 && now - last < 100 && (index + 1 < plans.Length || done + offset < total)) return;
                            last = now;
                            emit(new { @event = "sftp.bytes", sessionId = tab.Id, operationId, transferId = id, bytes = done + offset, total,
                                index = index + 1, count = plans.Length, name = Path.GetFileName(plan.Local) });
                        }
                        resume.Wait(ct);
                        if (plan.Directory) Report(0);
                        await files.TransferAsync(plan, new TransferProgress(Report), ct);
                        done += plan.Size;
                        index++;
                        if (index < plans.Length) journal.Advance(id, index);
                    }
                    ForgetTransfer(journal, id);
                    return new { ok = true, completed = plans.Length, item.Skipped };
                }
                catch
                {
                    // A tab closing, a lost transport, and process shutdown must
                    // keep the same partial name. Only a user cancellation deletes it.
                    bool cancelled;
                    lock (gate) cancelled = discardOnCancel.Contains(operationId);
                    if (saved && cancelled && !tab.Token.IsCancellationRequested)
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                        await DiscardAsync(cleanup.Token);
                    }
                    throw;
                }
            }, token);
        }
        finally { lock (gate) { pauses.Remove(operationId); runningTransfers.Remove(id); } }
    }
}
