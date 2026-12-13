using System.IO;

namespace SshWorkbench.Desktop;

internal static class WorkspaceSelection
{
    private const string Marker = ".apexshell-workspace";

    internal static string NewPath(string root) => Path.Combine(root, "Data-" + Guid.NewGuid().ToString("N"));

    private static bool Valid(string name) => name == "Data" ||
        (name.Length == 37 && name.StartsWith("Data-", StringComparison.Ordinal) && Guid.TryParseExact(name[5..], "N", out _));

    internal static string Current(string root)
    {
        string marker = Path.Combine(root, Marker);
        if (File.Exists(marker) && new FileInfo(marker).Length <= 80)
        {
            string name = File.ReadAllText(marker);
            if (Valid(name) && Available(Path.Combine(root, name))) return Path.Combine(root, name);
        }
        return Path.Combine(root, "Data");
    }

    private static bool Available(string path) => Directory.Exists(path) &&
        !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) &&
        File.Exists(Path.Combine(path, "workspace.key")) && File.Exists(Path.Combine(path, "connections.apx")) &&
        File.Exists(Path.Combine(path, "ssh-credentials.apx"));

    internal static IEnumerable<string> Choices(string root) => Directory.EnumerateDirectories(root, "Data*")
        .Where(p => Valid(Path.GetFileName(p)) && Available(p))
        .OrderByDescending(p => Path.GetFileName(p) == "Data").ThenByDescending(Directory.GetCreationTimeUtc);

    internal static void Select(string path)
    {
        if (!Valid(Path.GetFileName(path)) || !Available(path)) throw new IOException(Ui.T("请选择完整的 ApexShell 工作区。"));
        string marker = Path.Combine(Path.GetDirectoryName(path)!, Marker);
        string temp = marker + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, Path.GetFileName(path));
            File.Move(temp, marker, true);
        }
        finally { File.Delete(temp); }
    }
}
