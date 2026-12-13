using System.Security.Cryptography;
using System.Text;
using Renci.SshNet.Sftp;

namespace SshWorkbench.Core;

public sealed record RemoteDocument(string Path, string Text, string Sha256, Encoding Encoding, int Preamble, string NewLine)
{
    public string Format => Encoding.WebName + (Preamble > 0 ? " BOM" : "") + "  ·  " + (NewLine == "\r\n" ? "CRLF" : NewLine == "\r" ? "CR" : "LF");
}

public sealed partial class RemoteFiles
{
    private const int MaxText = 4 * 1024 * 1024;

    private async Task<(byte[] Bytes, SftpFileAttributes Attributes)> ReadDocumentAsync(string path, CancellationToken token)
    {
        var info = (await client.GetAsync(path, token).ConfigureAwait(false)).Attributes;
        if (!info.IsRegularFile || info.IsSymbolicLink || info.Size < 0 || info.Size > MaxText)
            throw new IOException(CoreMessages.T("编辑器支持 4 MiB 以内的普通文本文件，其他文件请右键下载。"));
        await using var input = await client.OpenAsync(path, FileMode.Open, FileAccess.Read, token).ConfigureAwait(false);
        byte[] bytes = new byte[checked((int)info.Size)];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (await input.ReadAsync(new byte[1], token).ConfigureAwait(false) != 0)
            throw new IOException(CoreMessages.T("读取时文件发生变化，请重新打开。"));
        return (bytes, info);
    }

    public Task<RemoteDocument> OpenTextAsync(string path, string fallback, CancellationToken token) => WithClientAsync(async () =>
    {
        var (bytes, _) = await ReadDocumentAsync(path, token).ConfigureAwait(false);
        Encoding encoding = new UTF8Encoding(false, true);
        int skip = 0;
        if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)) { encoding = new UTF8Encoding(true, true); skip = 3; }
        else if (bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble)) { encoding = new UnicodeEncoding(false, true, true); skip = 2; }
        else if (bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble)) { encoding = new UnicodeEncoding(true, true, true); skip = 2; }
        string text;
        try { text = encoding.GetString(bytes, skip, bytes.Length - skip); }
        catch (DecoderFallbackException) when (skip == 0)
        {
            int code = TerminalEncodings.Get(fallback).CodePage;
            encoding = Encoding.GetEncoding(code, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            try { text = encoding.GetString(bytes); }
            catch (DecoderFallbackException) { throw new IOException(CoreMessages.T("无法以 UTF-8 或当前连接编码安全读取，请下载后编辑。")); }
        }
        if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t' or '\f')))
            throw new IOException(CoreMessages.T("文件含二进制数据，请右键下载。"));
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : text.Contains('\r') ? "\r" : "\n";
        return new RemoteDocument(path, text, Convert.ToHexString(SHA256.HashData(bytes)), encoding, skip, newline);
    }, token);

    private async Task CopyModeAsync(string temp, SftpFileAttributes original, CancellationToken token)
    {
        var mode = await client.GetAttributesAsync(temp, token).ConfigureAwait(false);
        if (original.IsUIDBitSet || original.IsGroupIDBitSet || original.IsStickyBitSet)
            throw new IOException(CoreMessages.T("该文件具有特殊权限，已停止覆盖。"));
        if (original.UserId != mode.UserId) mode.UserId = original.UserId;
        if (original.GroupId != mode.GroupId) mode.GroupId = original.GroupId;
        mode.OwnerCanRead = original.OwnerCanRead;
        mode.OwnerCanWrite = original.OwnerCanWrite;
        mode.OwnerCanExecute = original.OwnerCanExecute;
        mode.GroupCanRead = original.GroupCanRead;
        mode.GroupCanWrite = original.GroupCanWrite;
        mode.GroupCanExecute = original.GroupCanExecute;
        mode.OthersCanRead = original.OthersCanRead;
        mode.OthersCanWrite = original.OthersCanWrite;
        mode.OthersCanExecute = original.OthersCanExecute;
        await Task.Run(() => client.SetAttributes(temp, mode), token).ConfigureAwait(false);
    }

    public Task<RemoteDocument> SaveTextAsync(RemoteDocument document, string text, CancellationToken token) => WithClientAsync(async () =>
    {
        string normalized = text.ReplaceLineEndings(document.NewLine);
        byte[] body = document.Encoding.GetBytes(normalized);
        if (body.Length + document.Preamble > MaxText) throw new IOException(CoreMessages.T("编辑后超过 4 MiB，未写入。"));
        byte[] bytes = document.Preamble > 0 ? [.. document.Encoding.GetPreamble(), .. body] : body;
        string temp = Combine(Parent(document.Path), $".ssh-workbench-{Guid.NewGuid():N}.partial");
        bool created = false;
        try
        {
            var attributes = (await client.GetAsync(document.Path, token).ConfigureAwait(false)).Attributes;
            if (!attributes.IsRegularFile || attributes.IsSymbolicLink) throw new IOException(CoreMessages.T("远端文件类型已改变。"));
            await using (var destination = await client.OpenAsync(temp, FileMode.CreateNew, FileAccess.Write, token).ConfigureAwait(false))
            {
                created = true;
                await CopyModeAsync(temp, attributes, token).ConfigureAwait(false);
                await destination.WriteAsync(bytes, token).ConfigureAwait(false);
                await destination.FlushAsync(token).ConfigureAwait(false);
            }
            var (current, _) = await ReadDocumentAsync(document.Path, token).ConfigureAwait(false);
            if (Convert.ToHexString(SHA256.HashData(current)) != document.Sha256)
                throw new IOException(CoreMessages.T("服务器文件已被其他人修改，未覆盖。请复制编辑内容，重新打开文件后合并。"));
            await Task.Run(() => client.RenameFile(temp, document.Path, isPosix: true), token).ConfigureAwait(false);
            created = false;
            return document with { Text = normalized, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)) };
        }
        finally
        {
            if (created)
            {
                try
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    await client.DeleteFileAsync(temp, cleanup.Token).ConfigureAwait(false);
                }
                catch (Exception) { /* Preserve the original failure if the connection was interrupted. */ }
            }
        }
    }, token);
}
