using System.Text.Json;
using Renci.SshNet.Common;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class SessionHost
{
    private const int FileConcurrency = 3;
    private readonly SemaphoreSlim fileSlots = new(FileConcurrency, FileConcurrency);
    private readonly Dictionary<string, CancellationTokenSource> operations = new(StringComparer.Ordinal);
    private sealed record UploadResult(string SessionId, bool Ok, bool Cancelled, string? Error, bool Skipped = false);

    private async Task<object> FilesAsync(string method, JsonElement args, CancellationToken token)
    {
        if (method is "sftp.pause" or "sftp.resume")
        {
            var id = Identifier(args.GetProperty("operationId"));
            lock (gate)
            {
                if (!pauses.TryGetValue(id, out var resume)) return new { active = false };
                if (method == "sftp.pause") resume.Reset();
                else resume.Set();
                return new { active = true };
            }
        }
        if (method == "sftp.cancel")
        {
            var id = Identifier(args.GetProperty("operationId"));
            lock (gate)
            {
                if (!operations.TryGetValue(id, out var operation)) return new { cancelled = false };
                _ = operation.CancelAsync();
                return new { cancelled = true };
            }
        }

        var operationId = args.TryGetProperty("operationId", out var key) ? Identifier(key) : Guid.NewGuid().ToString("N");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!operations.TryAdd(operationId, cancel)) throw new InvalidOperationException("此传输任务正在执行。");
        }
        try
        {
            if (method == "sftp.list")
            {
                var id = Identifier(args.GetProperty("sessionId"));
                var requested = args.TryGetProperty("path", out var value) ? value.GetString() : null;
                return await WithFilesAsync(Find(id), async (files, ct) =>
                {
                    string path = requested is null or "" or "~" or "." ? files.Home : requested;
                    var entries = await files.ListAsync(path, ct);
                    return new { files.Home, path, entries };
                }, cancel.Token);
            }
            if (method is "sftp.create" or "sftp.rename" or "sftp.remove" or "sftp.chmod" or "sftp.openText" or "sftp.saveText")
                return await FileActionAsync(method, args, cancel.Token);
            if (method is "sftp.downloadMany" or "sftp.uploadFolder" ||
                method is "sftp.upload" or "sftp.download" && args.TryGetProperty("progress", out var progress) && progress.GetBoolean())
                return await PlannedTransferAsync(method, args, operationId, cancel.Token);
            if (method is not ("sftp.upload" or "sftp.download" or "sftp.batchUpload"))
                throw new ArgumentException("不支持该文件操作。");

            bool upload = method != "sftp.download";
            bool replace = args.TryGetProperty("replace", out var flag) && flag.GetBoolean();
            var local = args.GetProperty("localPath").GetString();
            var remote = args.GetProperty("remotePath").GetString();
            if (string.IsNullOrWhiteSpace(local) || !Path.IsPathFullyQualified(local) || string.IsNullOrEmpty(Path.GetFileName(local)))
                throw new ArgumentException("请选择本机文件的完整路径。");
            if (string.IsNullOrEmpty(remote) || !remote.StartsWith('/') || remote.Contains('\0') ||
                remote[(remote.LastIndexOf('/') + 1)..] is "" or "." or "..")
                throw new ArgumentException("请填写包含文件名的远端绝对路径。");
            if (upload && !File.Exists(local)) throw new IOException("找不到要上传的本机文件。");
            if (!upload && !replace && Path.Exists(local)) throw new IOException("本机已存在同名文件。");

            async Task<object> Transfer(RemoteFiles files, CancellationToken ct)
            {
                if (upload)
                    await files.UploadAsync(local, remote, replace, ct);
                else
                    await files.DownloadAsync(remote, local, replace, ct);
                return Ok;
            }

            if (method != "sftp.batchUpload")
                return await WithFilesAsync(Find(Identifier(args.GetProperty("sessionId"))), Transfer, cancel.Token);

            var ids = args.GetProperty("sessionIds").EnumerateArray().Select(Identifier).Distinct(StringComparer.Ordinal).ToArray();
            if (ids.Length == 0) throw new ArgumentException("请至少选择一个已连接的 SSH 标签。");
            // Bind queued transfers to the current connections. A reopened tab may point to a different server.
            var targets = ids.Select(id => Find(id) is { Terminal: not null } tab ? tab : null).ToArray();
            var results = new UploadResult[ids.Length];
            int completed = 0, uploaded = 0, skipped = 0;
            // Keep one result per target, including work not yet started when the user cancelled.
            await Parallel.ForEachAsync(Enumerable.Range(0, ids.Length),
                new ParallelOptions { MaxDegreeOfParallelism = FileConcurrency }, async (index, _) =>
                {
                    var id = ids[index];
                    try
                    {
                        cancel.Token.ThrowIfCancellationRequested();
                        await WithFilesAsync(targets[index], Transfer, cancel.Token);
                        results[index] = new(id, true, false, null);
                    }
                    catch (RemoteFileExistsException) { results[index] = new(id, false, false, "已跳过同名文件。", true); }
                    catch (OperationCanceledException) { results[index] = new(id, false, true, "已取消。"); }
                    catch (Exception error) { results[index] = new(id, false, false, error.Message); }
                    lock (results)
                    {
                        if (results[index].Ok) uploaded++;
                        if (results[index].Skipped) skipped++;
                        emit(new { @event = "sftp.progress", operationId, completed = ++completed, total = ids.Length, uploaded, skipped });
                    }
                });
            return new { results };
        }
        finally { lock (gate) operations.Remove(operationId); }
    }

    private async Task<object> WithFilesAsync(Tab? tab, Func<RemoteFiles, CancellationToken, Task<object>> action,
        CancellationToken token)
    {
        var terminal = Connected(tab);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, tab!.Token);
        var ct = cancel.Token;
        await tab.FileGate.WaitAsync(ct);
        try
        {
            await fileSlots.WaitAsync(ct);
            try
            {
                // This connection must match the live terminal, including a key trusted only once.
                tab.Files ??= await tab.Transport.OpenSftpAsync(tab.Server, tab.Secret, ct, route: tab.Route, terminal: terminal);
                return await action(tab.Files, ct);
            }
            catch (Exception error) when (error is RemoteFileExistsException or FileActionException) { throw; }
            catch (Exception error)
            {
                // Never automatically retry a transfer whose final rename may already have succeeded.
                tab.Files?.Dispose();
                tab.Files = null;
                ct.ThrowIfCancellationRequested();
                throw new IOException(error switch
                {
                    HostPinException => "SFTP 主机指纹与当前终端不一致，已停止连接。",
                    SshAuthenticationException => "SFTP 认证失败，请重新连接 SSH。",
                    SftpPermissionDeniedException or UnauthorizedAccessException => "没有权限访问此文件或目录。",
                    SftpPathNotFoundException or DirectoryNotFoundException or FileNotFoundException => "找不到文件或目录。",
                    SshOperationTimeoutException or TimeoutException => "SFTP 操作超时，请检查目标文件后重试。",
                    System.Text.EncoderFallbackException => "当前编码无法保存部分字符，未写入远端文件。",
                    System.Text.DecoderFallbackException => "无法安全解码该文件，请下载后编辑。",
                    IOException when SafeFileError(error.Message) => error.Message,
                    _ => "SFTP 操作失败，请检查连接、路径和文件权限。"
                });
            }
            finally { fileSlots.Release(); }
        }
        finally { tab.FileGate.Release(); }
    }
}
