using Renci.SshNet;
using Renci.SshNet.Common;

namespace SshWorkbench.Core;

public sealed class RemoteFileExistsException() : IOException(CoreMessages.T("远端已存在同名文件。"));

public sealed record RemoteEntry(string Name, string Path, bool Directory, bool SymbolicLink, long Size, DateTime ModifiedUtc, string Mode = "", string Owner = "");

public sealed partial class RemoteFiles : IDisposable
{
    private readonly SftpClient client;
    private readonly SemaphoreSlim gate = new(1, 1);
    private int disposed;

    internal RemoteFiles(SftpClient client)
    {
        this.client = client;
        Home = client.WorkingDirectory;
    }

    public string Home { get; }

    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = new List<RemoteEntry>();
            await foreach (var entry in client.ListDirectoryAsync(path, cancellationToken).ConfigureAwait(false))
            {
                if (entry.Name is "." or "..") continue;
                result.Add(new RemoteEntry(entry.Name, entry.FullName, entry.IsDirectory, entry.IsSymbolicLink,
                    entry.Length, entry.LastWriteTimeUtc, DisplayMode(entry.Attributes), $"{entry.UserId} / {entry.GroupId}"));
            }
            return result.OrderByDescending(x => x.Directory).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        finally { gate.Release(); }
    }

    private static string DisplayMode(Renci.SshNet.Sftp.SftpFileAttributes a) => new string(
    [
        a.IsDirectory ? 'd' : a.IsSymbolicLink ? 'l' : '-',
        a.OwnerCanRead ? 'r' : '-', a.OwnerCanWrite ? 'w' : '-', a.OwnerCanExecute ? 'x' : '-',
        a.GroupCanRead ? 'r' : '-', a.GroupCanWrite ? 'w' : '-', a.GroupCanExecute ? 'x' : '-',
        a.OthersCanRead ? 'r' : '-', a.OthersCanWrite ? 'w' : '-', a.OthersCanExecute ? 'x' : '-'
    ]);

    public async Task UploadAsync(string localPath, string remotePath, bool replace, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string temporary = Combine(Parent(remotePath), $".ssh-workbench-{Guid.NewGuid():N}.partial");
        bool cleanupRequired = false;
        try
        {
            if (!replace && await client.ExistsAsync(remotePath, cancellationToken).ConfigureAwait(false))
                throw new RemoteFileExistsException();
            const int transferBuffer = 16 * 1024;
            await using var local = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, transferBuffer, useAsync: true);
            await using (var destination = await client.OpenAsync(temporary, FileMode.CreateNew, FileAccess.Write, cancellationToken).ConfigureAwait(false))
            {
                cleanupRequired = true;
                await local.CopyToAsync(destination, transferBuffer, cancellationToken).ConfigureAwait(false);
                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (replace) await Task.Run(() => client.RenameFile(temporary, remotePath, isPosix: true), cancellationToken).ConfigureAwait(false);
            else await client.RenameFileAsync(temporary, remotePath, cancellationToken).ConfigureAwait(false);
            cleanupRequired = false;
        }
        finally
        {
            try
            {
                if (cleanupRequired)
                {
                    using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    await client.DeleteFileAsync(temporary, cleanupTimeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is SshException or ObjectDisposedException or OperationCanceledException) { }
            finally { gate.Release(); }
        }
    }

    public async Task DownloadAsync(string remotePath, string localPath, bool replace, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string temporary = $"{localPath}.{Guid.NewGuid():N}.partial";
        try
        {
            await using (var destination = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await client.DownloadFileAsync(remotePath, destination, cancellationToken).ConfigureAwait(false);
                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, localPath, overwrite: replace);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            finally { gate.Release(); }
        }
    }

    public Task<bool> ExistsAsync(string path, CancellationToken token) => WithClientAsync(
        async () => await client.ExistsAsync(path, token).ConfigureAwait(false), token);

    public Task CreateEmptyAsync(string path, CancellationToken token) => WithClientAsync(async () =>
    {
        await using var stream = await client.OpenAsync(path,FileMode.CreateNew,FileAccess.Write,token).ConfigureAwait(false);
    },token);

    public Task SetModeAsync(string path, string digits, CancellationToken token) => WithClientAsync(async () =>
    {
        if (digits.Length != 3 || digits.Any(c=>c < '0' || c > '7')) throw new IOException(CoreMessages.T("请填写三位八进制权限。"));
        var attrs = (await client.GetAsync(path, token).ConfigureAwait(false)).Attributes;
        if (attrs.IsSymbolicLink || attrs.IsUIDBitSet || attrs.IsGroupIDBitSet || attrs.IsStickyBitSet)
            throw new IOException(CoreMessages.T("不修改链接或带特殊权限的项目。"));
        var bits = Convert.ToInt32(digits,8);
        attrs.OwnerCanRead = (bits & 256) != 0;
        attrs.OwnerCanWrite = (bits & 128) != 0;
        attrs.OwnerCanExecute = (bits & 64) != 0;
        attrs.GroupCanRead = (bits & 32) != 0;
        attrs.GroupCanWrite = (bits & 16) != 0;
        attrs.GroupCanExecute = (bits & 8) != 0;
        attrs.OthersCanRead = (bits & 4) != 0;
        attrs.OthersCanWrite = (bits & 2) != 0;
        attrs.OthersCanExecute = (bits & 1) != 0;
        await Task.Run(() => client.SetAttributes(path,attrs),token).ConfigureAwait(false);
    },token);

    public Task CreateDirectoryAsync(string path, CancellationToken token) =>
        WithClientAsync(() => client.CreateDirectoryAsync(path, token), token);

    public Task RenameAsync(string current, string updated, CancellationToken token) =>
        WithClientAsync(() => client.RenameFileAsync(current, updated, token), token);

    public Task RemoveAsync(string path, bool directory, CancellationToken token) =>
        WithClientAsync(() => directory ? client.DeleteDirectoryAsync(path, token) : client.DeleteFileAsync(path, token), token);

    private async Task<T> WithClientAsync<T>(Func<Task<T>> action, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { return await action().ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private async Task WithClientAsync(Func<Task> action, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { await action().ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    public static string Combine(string directory, string name) => directory.TrimEnd('/') + "/" + name;

    public static string Parent(string path)
    {
        var clean = path.TrimEnd('/');
        int slash = clean.LastIndexOf('/');
        return slash <= 0 ? "/" : clean[..slash];
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) client.Dispose();
    }
}
