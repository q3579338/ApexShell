using System.Runtime.CompilerServices;
using System.Text.Json;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class SessionHost
{
    private sealed class FileActionException(string message) : IOException(message);
    private sealed record Draft(Guid Id, RemoteDocument Document);
    // Only a tab with the original live connection may save its latest document.
    // Keep the hash and encoding in the bridge, never the document body or a local copy.
    private readonly ConditionalWeakTable<Tab, Draft> drafts = new();

    private static bool SafeFileError(string message) => message is
        "编辑器支持 4 MiB 以内的普通文本文件，其他文件请右键下载。" or "读取时文件发生变化，请重新打开。" or
        "无法以 UTF-8 或当前连接编码安全读取，请下载后编辑。" or "文件含二进制数据，请右键下载。" or
        "该文件具有特殊权限，已停止覆盖。" or "编辑后超过 4 MiB，未写入。" or "远端文件类型已改变。" or
        "服务器文件已被其他人修改，未覆盖。请复制编辑内容，重新打开文件后合并。" or
        "不修改链接或带特殊权限的项目。" or "源文件已改变，请取消任务后重新添加。" or
        "目标文件已改变，已停止覆盖。请重新添加任务。" or "目录层级过深。" or "存在映射到同一文件名的项目，请先重命名。";

    private static string RemotePath(JsonElement value)
    {
        var path = value.GetString();
        if (path is not { Length: > 1 } || path[0] != '/' || path.Any(char.IsControl) ||
            path[1..].Split('/').Any(part => part is "" or "." or ".."))
            throw new ArgumentException("请提供具体项目的绝对路径，不可包含 . 或 .. 路径段。");
        return path;
    }

    private Task<object> FileActionAsync(string method, JsonElement args, CancellationToken token)
    {
        var tab = Find(Identifier(args.GetProperty("sessionId")));
        var path = RemotePath(args.GetProperty("path"));
        var target = method == "sftp.rename" ? RemotePath(args.GetProperty("target")) : null;
        if (target == path || target?.StartsWith(path + "/", StringComparison.Ordinal) == true)
            throw new ArgumentException("不能移到项目自身或其子目录。");
        bool directory = args.TryGetProperty("directory", out var folder) && folder.GetBoolean();
        if (method == "sftp.remove" && !(args.TryGetProperty("confirmed", out var confirm) && confirm.GetBoolean()))
            throw new ArgumentException("请先确认要删除的项目。");
        var mode = method == "sftp.chmod" ? args.GetProperty("mode").GetString() : null;
        if (method == "sftp.chmod" && (mode is not { Length: 3 } || mode.Any(c => c is < '0' or > '7')))
            throw new ArgumentException("请填写三位八进制权限。");
        var text = method == "sftp.saveText" ? args.GetProperty("text").GetString() : null;
        if (method == "sftp.saveText" && (text == null || text.Length > 4 * 1024 * 1024 ||
            text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t' or '\f'))))
            throw new ArgumentException("编辑内容超过 4 MiB 或含有不支持的控制字符。");

        return WithFilesAsync(tab, async (files, ct) =>
        {
            switch (method)
            {
                case "sftp.create":
                    if (await files.ExistsAsync(path, ct)) throw new RemoteFileExistsException();
                    if (directory) await files.CreateDirectoryAsync(path, ct);
                    else await files.CreateEmptyAsync(path, ct);
                    break;
                case "sftp.rename":
                    if (await files.ExistsAsync(target!, ct)) throw new RemoteFileExistsException();
                    await files.RenameAsync(path, target!, ct);
                    break;
                case "sftp.remove":
                    await files.RemoveAsync(path, directory, ct); // SFTP rmdir only accepts empty directories.
                    break;
                case "sftp.chmod":
                    await files.SetModeAsync(path, mode!, ct);
                    break;
                case "sftp.openText":
                case "sftp.saveText":
                    RemoteDocument doc;
                    if (method == "sftp.openText")
                        doc = await files.OpenTextAsync(path, tab!.Server.Encoding, ct);
                    else
                    {
                        if (!drafts.TryGetValue(tab!, out var draft) || draft.Document.Path != path ||
                            draft.Id != args.GetProperty("documentId").GetGuid())
                            throw new FileActionException("此编辑版本已失效。请复制修改内容后重新打开。");
                        doc = await files.SaveTextAsync(draft.Document, text!, ct);
                    }
                    var documentId = Guid.NewGuid();
                    drafts.AddOrUpdate(tab!, new(documentId, doc with { Text = string.Empty }));
                    return new { documentId, doc.Format, text = method == "sftp.openText" ? doc.Text : null };
            }
            return Ok;
        }, token);
    }
}
