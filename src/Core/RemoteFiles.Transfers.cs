using Renci.SshNet.Sftp;

namespace SshWorkbench.Core;

public sealed record TransferPlan(Guid Id, bool Upload, string Local, string Remote, bool Directory, long Size,
    long Modified, long? PreviousSize, long? PreviousModified)
{
    public bool Replace => PreviousSize is not null;
    public string Partial => Upload
        ? RemoteFiles.Combine(RemoteFiles.Parent(Remote), $".ssh-workbench-{Id:N}.partial")
        : Path.Combine(Path.GetDirectoryName(Local)!, $".ssh-workbench-{Id:N}.partial");
}

public sealed partial class RemoteFiles
{
    private static void CheckLocalPath(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            if (Path.Exists(current) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(CoreMessages.F($"请先移除路径中的链接或联接点。{current}"));
    }

    public static string LocalChild(string directory, string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (name.Length == 0 || name.TrimEnd(' ', '.') != name || name.Any(char.IsControl) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\') ||
            name.Contains(':') || stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
            && "0123456789¹²³".Contains(stem[3]))
            throw new IOException(CoreMessages.T("文件名无法安全保存到 Windows。请先在远端重命名。"));
        return Path.Combine(directory, name);
    }

    private async Task<SftpFileAttributes?> RemoteInfoAsync(string path, CancellationToken token)
    {
        if (!await client.ExistsAsync(path, token).ConfigureAwait(false)) return null;
        var info = (await client.GetAsync(path, token).ConfigureAwait(false)).Attributes;
        if (info.IsSymbolicLink || !(info.IsDirectory || info.IsRegularFile)) throw new IOException(CoreMessages.T("不支持链接或特殊文件。") + path);
        return info;
    }

    // An interrupted job may be resumed much later. A directory in the saved
    // path can have been replaced by a link while the connection was down.
    private async Task CheckRemoteParentsAsync(string path, CancellationToken token)
    {
        for (int end = path.IndexOf('/', 1); end > 0; end = path.IndexOf('/', end + 1))
        {
            var info = (await client.GetAsync(path[..end], token).ConfigureAwait(false)).Attributes;
            if (info.IsSymbolicLink || !info.IsDirectory)
                throw new IOException(CoreMessages.T("远端文件类型已改变。"));
        }
    }

    public Task<IReadOnlyList<TransferPlan>> PlanAsync(bool upload, string local, string remote, CancellationToken token)
        => WithClientAsync<IReadOnlyList<TransferPlan>>(async () =>
    {
        var plans = new List<TransferPlan>();
        await CheckRemoteParentsAsync(remote, token).ConfigureAwait(false);
        var pending = new Stack<(string Local, string Remote, int Depth)>();
        pending.Push((Path.GetFullPath(local), remote, 0));
        var destinations = new HashSet<string>(upload ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        while (pending.TryPop(out var pair))
        {
            token.ThrowIfCancellationRequested();
            if (pair.Depth > 128) throw new IOException(CoreMessages.T("目录层级过深。"));
            if (!destinations.Add(upload ? pair.Remote : pair.Local))
                throw new IOException(CoreMessages.T("存在映射到同一文件名的项目，请先重命名。"));
            CheckLocalPath(pair.Local);
            var info = await RemoteInfoAsync(pair.Remote, token).ConfigureAwait(false);
            bool localDir = Directory.Exists(pair.Local);
            var localInfo = new FileInfo(pair.Local);
            if (upload && !localDir && !localInfo.Exists || !upload && info is null) throw new IOException(CoreMessages.T("找不到传输源。"));
            bool folder = upload ? localDir : info!.IsDirectory;
            if (info is not null && info.IsDirectory != folder || (localDir || localInfo.Exists) && localDir != folder)
                throw new IOException(CoreMessages.T("同名文件和文件夹冲突。") + pair.Remote);
            if (folder)
            {
                if (upload ? info is null : !localDir)
                    plans.Add(new(Guid.NewGuid(), upload, pair.Local, pair.Remote, true, 0, 0, null, null));
                if (upload)
                {
                    foreach (var child in Directory.EnumerateFileSystemEntries(pair.Local))
                    {
                        token.ThrowIfCancellationRequested();
                        pending.Push((child, Combine(pair.Remote, Path.GetFileName(child)), pair.Depth + 1));
                    }
                }
                else
                {
                    await foreach (var child in client.ListDirectoryAsync(pair.Remote, token).ConfigureAwait(false))
                    {
                        if (child.Name is "." or "..") continue;
                        if (child.IsSymbolicLink) throw new IOException(CoreMessages.T("文件夹含符号链接，已停止，未跟随链接。") + child.Name);
                        pending.Push((LocalChild(pair.Local, child.Name), Combine(pair.Remote, child.Name), pair.Depth + 1));
                    }
                }
                continue;
            }
            long size = upload ? localInfo.Length : info!.Size;
            long modified = upload ? localInfo.LastWriteTimeUtc.Ticks : info!.LastWriteTimeUtc.Ticks;
            long? previousSize = upload ? info?.Size : localInfo.Exists ? localInfo.Length : null;
            long? previousModified = upload ? info?.LastWriteTimeUtc.Ticks : localInfo.Exists ? localInfo.LastWriteTimeUtc.Ticks : null;
            plans.Add(new(Guid.NewGuid(), upload, pair.Local, pair.Remote, false, size, modified, previousSize, previousModified));
        }
        return plans;
    }, token);

    private async Task CheckTransferAsync(TransferPlan plan, CancellationToken token)
    {
        CheckLocalPath(plan.Local);
        var file = new FileInfo(plan.Local);
        var remote = await RemoteInfoAsync(plan.Remote, token).ConfigureAwait(false);
        if (remote?.IsDirectory == true || Directory.Exists(plan.Local)) throw new IOException(CoreMessages.T("同名目录冲突。"));
        long? length = file.Exists ? file.Length : null;
        long? modified = file.Exists ? file.LastWriteTimeUtc.Ticks : null;
        if ((plan.Upload ? length : remote?.Size) != plan.Size ||
            (plan.Upload ? modified : remote?.LastWriteTimeUtc.Ticks) != plan.Modified)
            throw new IOException(CoreMessages.T("源文件已改变，请取消任务后重新添加。"));
        if ((plan.Upload ? remote?.Size : length) != plan.PreviousSize ||
            (plan.Upload ? remote?.LastWriteTimeUtc.Ticks : modified) != plan.PreviousModified)
            throw new IOException(CoreMessages.T("目标文件已改变，已停止覆盖。请重新添加任务。"));
    }

    private static async Task ContinueAsync(Stream source, Stream destination, long length, IProgress<long>? progress, CancellationToken token)
    {
        long offset = destination.Length;
        if (offset > length) throw new IOException(CoreMessages.T("临时文件过长，请取消并重新添加任务。"));
        if (offset > 0)
        {
            // Validate bounded samples without downloading the whole partial a second time.
            int count = (int)Math.Min(offset, 16384);
            var left = new byte[count];
            var right = new byte[count];
            foreach (long start in new long[] { 0, (offset - count) / 2, offset - count }.Distinct())
            {
                source.Seek(start, SeekOrigin.Begin);
                destination.Seek(start, SeekOrigin.Begin);
                await source.ReadExactlyAsync(left, token).ConfigureAwait(false);
                await destination.ReadExactlyAsync(right, token).ConfigureAwait(false);
                if (!left.AsSpan().SequenceEqual(right)) throw new IOException(CoreMessages.T("续传数据校验失败，请取消并重新添加任务。"));
            }
        }
        source.Seek(offset, SeekOrigin.Begin);
        destination.Seek(offset, SeekOrigin.Begin);
        progress?.Report(offset);
        byte[] buffer = new byte[65536];
        long last = Environment.TickCount64;
        while (offset < length)
        {
            token.ThrowIfCancellationRequested();
            int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - offset)), token).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException(CoreMessages.T("未收到完整文件。"));
            await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            offset += read;
            if (Environment.TickCount64 - last >= 100 || offset == length || offset == read)
            {
                progress?.Report(offset);
                last = Environment.TickCount64;
            }
        }
        await destination.FlushAsync(token).ConfigureAwait(false);
    }

    public Task TransferAsync(TransferPlan plan, IProgress<long>? progress, CancellationToken token) => WithClientAsync(async () =>
    {
        if (plan.Id == Guid.Empty) throw new ArgumentException(CoreMessages.T("无效的任务编号。"));
        CheckLocalPath(plan.Local);
        await CheckRemoteParentsAsync(plan.Remote, token).ConfigureAwait(false);
        if (plan.Directory)
        {
            if (plan.Upload)
            {
                if (!Directory.Exists(plan.Local)) throw new IOException(CoreMessages.T("找不到要上传的文件夹。"));
                var existing = await RemoteInfoAsync(plan.Remote, token).ConfigureAwait(false);
                if (existing is null) await client.CreateDirectoryAsync(plan.Remote, token).ConfigureAwait(false);
                else if (!existing.IsDirectory) throw new IOException(CoreMessages.T("目标不是文件夹。"));
            }
            else
            {
                if (await RemoteInfoAsync(plan.Remote, token).ConfigureAwait(false) is not { IsDirectory: true })
                    throw new IOException(CoreMessages.T("远端文件类型已改变。"));
                Directory.CreateDirectory(plan.Local);
            }
            return;
        }
        await CheckTransferAsync(plan, token).ConfigureAwait(false);
        if (plan.Upload)
        {
            var part = await RemoteInfoAsync(plan.Partial, token).ConfigureAwait(false);
            if (part is { IsRegularFile: false }) throw new IOException(CoreMessages.T("远端临时文件类型异常。"));
            await using var input = new FileStream(plan.Local, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            await using (var output = await client.OpenAsync(plan.Partial, part is null ? FileMode.CreateNew : FileMode.Open,
                FileAccess.ReadWrite, token).ConfigureAwait(false))
            {
                if (plan.Replace)
                {
                    var old = await client.GetAttributesAsync(plan.Remote, token).ConfigureAwait(false);
                    await CopyModeAsync(plan.Partial, old, token).ConfigureAwait(false);
                }
                await ContinueAsync(input, output, plan.Size, progress, token).ConfigureAwait(false);
            }
            await CheckRemoteParentsAsync(plan.Remote, token).ConfigureAwait(false);
            await CheckTransferAsync(plan, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (plan.Replace) await Task.Run(() => client.RenameFile(plan.Partial, plan.Remote, isPosix: true), token).ConfigureAwait(false);
            else await client.RenameFileAsync(plan.Partial, plan.Remote, token).ConfigureAwait(false);
        }
        else
        {
            CheckLocalPath(plan.Partial);
            await using var input = await client.OpenAsync(plan.Remote, FileMode.Open, FileAccess.Read, token).ConfigureAwait(false);
            await using (var output = new FileStream(plan.Partial, File.Exists(plan.Partial) ? FileMode.Open : FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 65536, true))
                await ContinueAsync(input, output, plan.Size, progress, token).ConfigureAwait(false);
            await CheckRemoteParentsAsync(plan.Remote, token).ConfigureAwait(false);
            await CheckTransferAsync(plan, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(plan.Partial, plan.Local, plan.Replace);
        }
    }, token);

    public Task DiscardPartialAsync(TransferPlan plan, CancellationToken token) => WithClientAsync(async () =>
    {
        if (plan.Directory || plan.Id == Guid.Empty) return;
        if (plan.Upload)
        {
            if (await RemoteInfoAsync(plan.Partial, token).ConfigureAwait(false) is { IsRegularFile: true })
            {
                await CheckRemoteParentsAsync(plan.Partial, token).ConfigureAwait(false);
                await client.DeleteFileAsync(plan.Partial, token).ConfigureAwait(false);
            }
        }
        else
        {
            CheckLocalPath(plan.Partial);
            if (File.Exists(plan.Partial)) File.Delete(plan.Partial);
        }
    }, token);
}
