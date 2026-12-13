using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly:AssemblyTitle("ApexShell 安装程序")]
[assembly:AssemblyProduct("ApexShell")]
[assembly:AssemblyVersion("0.7.1.36")]

internal static class Installer
{
    const string Client = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
    internal static bool Installed()
    {
        foreach (var hive in new[] {RegistryHive.LocalMachine, RegistryHive.CurrentUser})
        using (var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry32))
        using (var key = root.OpenSubKey(Client))
        {
            Version version;
            if (key != null && Version.TryParse(key.GetValue("pv") as string, out version) && version.Major > 0) return true;
        }
        return false;
    }

    static Stream Payload(string name, string expected)
    {
        var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (input == null) throw new InvalidDataException("安装文件不完整，请重新下载。");
        using (var hash = SHA256.Create())
        {
            if (BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "") != expected)
            {
                input.Dispose();
                throw new InvalidDataException("文件校验失败，请重新下载安装包。");
            }
        }
        input.Position = 0;
        return input;
    }

    internal static int RunMicrosoftSetup()
    {
        string temp = Path.Combine(Path.GetTempPath(), "ApexShell-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string exe = Path.Combine(temp, "MicrosoftEdgeWebview2Setup.exe");
        try
        {
            using (var input = Payload("WebView", Package.WebView))
            using (var output = new FileStream(exe, FileMode.CreateNew, FileAccess.Write)) input.CopyTo(output);
            using (var process = Process.Start(new ProcessStartInfo(exe, "/silent /install")
                { UseShellExecute = false, WorkingDirectory = temp, CreateNoWindow = true }))
            {
                if (!process.WaitForExit(600000))
                    throw new TimeoutException("WebView2 安装仍未完成。请检查网络，稍后重新运行安装程序。");
                return process.ExitCode;
            }
        }
        finally
        {
            try { File.Delete(exe); Directory.Delete(temp); } catch (IOException) {} catch (UnauthorizedAccessException) {}
        }
    }

    internal static void EnsureRuntime(Func<bool> detect, Func<int> install)
    {
        if (detect()) return;
        int result = install();
        if (!detect()) throw new IOException("未检测到 WebView2，安装返回码 " + result +
            "。请检查网络，或从微软官网下载 WebView2 Runtime 后重试。");
    }

    internal static string Extract(string dest)
    {
        dest = Path.GetFullPath(dest.Trim()).TrimEnd('\\');
        if (dest.Length < 4 || dest.StartsWith(@"\\") || dest.Contains(":\\") == false ||
            Directory.Exists(dest) || File.Exists(dest))
            throw new IOException("请选择尚不存在的本地目录，原文件将保留。");
        string parent = Path.GetDirectoryName(dest);
        string temp = Path.Combine(parent, ".ApexShell-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            using (var input = Payload("Portable", Package.Portable))
            using (var archive = new ZipArchive(input, ZipArchiveMode.Read))
                archive.ExtractToDirectory(temp);
            string folder = Path.Combine(temp, Package.Folder);
            if (!File.Exists(Path.Combine(folder, "ApexShell.exe")) ||
                !File.Exists(Path.Combine(folder, "app", "ApexShell.dll")) || Directory.Exists(Path.Combine(folder, "Data")))
                throw new InvalidDataException("便携包目录结构不正确。");
            Directory.Move(folder, dest);
            return Path.Combine(dest, "ApexShell.exe");
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) {} catch (UnauthorizedAccessException) {}
        }
    }
}

internal sealed class Setup : Form
{
    readonly TextBox path = new TextBox();
    readonly Label status = new Label();
    readonly Button browse = new Button(), action = new Button(), cancel = new Button();
    readonly ProgressBar progress = new ProgressBar();
    bool busy;
    string installed;

    Setup()
    {
        Text = "安装 ApexShell 0.7.1 r36";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font = new Font("Microsoft YaHei UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        ClientSize = new Size(536, 258);
        Controls.Add(new Label { Text = "安装位置", AutoSize = true, Location = new Point(22, 20) });
        path.SetBounds(24, 50, 399, 30);
        path.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ApexShell");
        browse.SetBounds(431, 48, 81, 30);
        browse.Text = "更改…";
        browse.Click += delegate {
            using (var dialog = new FolderBrowserDialog { Description = "选择上级目录，程序将在其中创建 ApexShell 文件夹。" })
                if (dialog.ShowDialog(this) == DialogResult.OK) path.Text = Path.Combine(dialog.SelectedPath, "ApexShell");
        };
        status.SetBounds(22, 96, 492, 68);
        status.Text = Installer.Installed() ? "已检测到 WebView2，安装时无需联网。"
            : "终端需要 Microsoft Edge WebView2 Runtime。点击安装后，微软安装程序将联网下载并安装此组件。";
        progress.SetBounds(24, 172, 488, 6);
        cancel.SetBounds(422, 201, 90, 35);
        cancel.Text = "取消";
        cancel.Click += delegate { Close(); };
        action.SetBounds(286, 201, 126, 35);
        action.Text = "安装";
        action.Click += Install;
        Controls.AddRange(new Control[]{ path, browse, status, progress, action, cancel });
        AcceptButton = action;
        CancelButton = cancel;
        FormClosing += (sender,e) => { if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
    }

    async void Install(object sender, EventArgs args)
    {
        if (busy) return;
        if (installed != null)
        {
            try { Process.Start(installed); Close(); } catch (Exception e) { status.Text = e.Message; }
            return;
        }
        string target = path.Text.Trim();
        if (target.Length < 4 || target[1] != ':' || target[2] != '\\' || Directory.Exists(target) || File.Exists(target))
        {
            status.Text = "请填写新的本地安装目录。若已有旧版，请先备份，再选择其他目录安装。";
            return;
        }
        busy = true;
        action.Enabled = browse.Enabled = cancel.Enabled = path.Enabled = false;
        progress.Style = ProgressBarStyle.Marquee;
        try
        {
            status.Text = "正在检查 WebView2，缺少时将联网安装…";
            await Task.Run(() => Installer.EnsureRuntime(Installer.Installed, Installer.RunMicrosoftSetup));
            status.Text = "正在校验并解压 ApexShell…";
            installed = await Task.Run(() => Installer.Extract(target));
            status.Text = "安装完成。程序已保存到上面的目录。";
            path.ReadOnly = true;
            action.Text = "打开 ApexShell";
            cancel.Text = "完成";
        }
        catch (Exception e) { status.Text = e.Message; action.Text = "重试"; }
        finally
        {
            busy = false;
            progress.Style = ProgressBarStyle.Continuous;
            progress.Value = installed == null ? 0 : 100;
            browse.Enabled = installed == null;
            path.Enabled = action.Enabled = cancel.Enabled = true;
        }
    }

    [STAThread] static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Setup());
    }
}