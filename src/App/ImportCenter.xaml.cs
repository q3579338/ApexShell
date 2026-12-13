using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SshWorkbench.Core;
using SshWorkbench.Core.Importing;

namespace SshWorkbench.Desktop;

internal partial class ImportCenter : Window
{
    private sealed record Format(ConnectionSource Kind, string Title, string Help, string Filter = "", bool Folder = false);
    private static Format[] Formats =>
    [
        new(ConnectionSource.FinalShell,"FinalShell",Ui.T("选择 FinalShell 安装目录或 conn 文件夹。导入时会保留分组、连接和快捷命令，并匹配私钥。登录密码无法导入。"),Folder:true),
        new(ConnectionSource.OpenSsh,"OpenSSH",Ui.T("选择 .ssh 下的 config 文件。支持指定的 Host 别名和 Host * 默认设置，不执行脚本，也不读取引用的文件。"),Ui.T("SSH 配置|config;*.conf;*.cfg")),
        new(ConnectionSource.PuTTY,"PuTTY",Ui.T("选择从 PuTTY 的 Sessions 注册表项导出的 .reg 文件。只导入 SSH 会话，不修改注册表。"),Ui.T("PuTTY 会话|*.reg")),
        new(ConnectionSource.WinScp,"WinSCP",Ui.T("选择导出的 WinSCP.ini。SFTP 和 SCP 站点会转为 SSH 连接，原文件夹会保留为分组。"),Ui.T("WinSCP 配置|*.ini")),
        new(ConnectionSource.Xshell,"Xshell",Ui.T("选择 .xsh 会话或 Sessions 文件夹。子文件夹会保留为分组。"),Ui.T("Xshell 会话|*.xsh"),true),
        new(ConnectionSource.RemoteDesktop,Ui.T("远程桌面"),Ui.T("选择 Windows 远程桌面 .rdp 文件或整个文件夹。仅导入地址、端口、用户名及分组。"),Ui.T("远程桌面连接|*.rdp"),true),
        new(ConnectionSource.Csv,Ui.T("CSV 表格"),Ui.T("列名可用中文或英文。主机必填，名称、端口、用户名、分组和协议可选。多级分组用 / 分隔。"),Ui.T("CSV 表格|*.csv"))
    ];
    internal sealed class Row(ConnectionCandidate entry)
    {
        public ConnectionCandidate Entry { get; } = entry;
        public string Note => Ui.ImportNote(Entry.Note);
        public string ProtocolName => Entry.Protocol == ProtocolKind.Ssh ? "SSH" : "RDP";
        public bool Include { get; set; } = true;
    }
    private readonly Workspace current;
    private readonly string lastFolder;
    private Format Selected => (Format)Sources.SelectedItem;
    private Row[] rows = [];
    private ConnectionPreview? preview;
    internal bool RestoreRequested { get; private set; }

    private void RestoreClicked(object sender, RoutedEventArgs e)
    {
        RestoreRequested = true;
        DialogResult = true;
    }

    internal string? FinalShellFolder { get; private set; }

    internal ImportCenter(Window owner, Workspace workspace, string initial)
    {
        Owner = owner;
        current = workspace.Copy();
        lastFolder = initial;
        InitializeComponent();
        Width = Math.Min(Width,SystemParameters.WorkArea.Width-24);
        Height = Math.Min(Height,SystemParameters.WorkArea.Height-28);
        Sources.DisplayMemberPath = nameof(Format.Title);
        Sources.ItemsSource = Formats;
        Sources.SelectedIndex = 0;
    }

    private void SourceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (Sources.SelectedItem == null) return;
        Heading.Text = Selected.Title;
        Help.Text = Selected.Help;
        Folder.Visibility = Selected.Folder ? Visibility.Visible : Visibility.Collapsed;
        File.Visibility = Selected.Filter == "" ? Visibility.Collapsed : Visibility.Visible;
        TemplateFile.Visibility = Selected.Kind == ConnectionSource.Csv ? Visibility.Visible : Visibility.Collapsed;
        Reset();
    }

    private void Reset()
    {
        FinalShellFolder = null;
        Confirm.IsEnabled = false;
        Confirm.Content = Selected.Kind == ConnectionSource.FinalShell ? Ui.T("继续导入") : Ui.T("导入");
        PathBox.Text = "";
        preview = null;
        rows = [];
        Candidates.ItemsSource = null;
        Candidates.Visibility = Visibility.Collapsed;
        Empty.Visibility = Visibility.Visible;
        Empty.Text = Selected.Kind == ConnectionSource.FinalShell ? Ui.T("选好文件夹后，点「继续导入」。") : Ui.T("选好配置文件后，勾选要导入的连接。");
        Counts.Text = Selected.Kind == ConnectionSource.FinalShell ? "" : Ui.T("只导入连接信息，不导入密码、私钥内容或启动命令。");
    }

    private async void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = Ui.F($"选择 {Selected.Title} 文件夹") };
        if (Selected.Kind == ConnectionSource.FinalShell && Directory.Exists(lastFolder)) picker.InitialDirectory = lastFolder;
        if (picker.ShowDialog(this) == true) await LoadSource(picker.FolderName);
    }

    private async void ChooseFile(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = Selected.Filter + Ui.T("|所有文件|*.*"), Title = Ui.F($"选择 {Selected.Title} 配置文件") };
        if (picker.ShowDialog(this) == true) await LoadSource(picker.FileName);
    }

    internal async Task LoadSource(string path)
    {
        Reset();
        PathBox.Text = path;
        var kind = Selected.Kind;
        if (kind == ConnectionSource.FinalShell)
        {
            Empty.Text = Ui.T("继续导入会扫描此文件夹，跳过重复连接。导入后可查看结果。");
            Confirm.IsEnabled = Directory.Exists(path);
            return;
        }
        Empty.Text = Ui.T("正在读取配置…");
        Sources.IsEnabled = File.IsEnabled = Folder.IsEnabled = false;
        try
        {
            preview = await Task.Run(() => ConnectionImport.Read(kind, path, current));
            rows = preview.Rows.Select(entry => new Row(entry)).ToArray();
            Candidates.ItemsSource = rows;
            if (rows.Length > 0)
            {
                Empty.Visibility = Visibility.Collapsed;
                Candidates.Visibility = Visibility.Visible;
            }
            else Empty.Text = Ui.T("没有找到新连接。请检查文件格式，或确认这些连接是否已导入。");
            RefreshCounts();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or Microsoft.VisualBasic.FileIO.MalformedLineException)
        {
            Empty.Text = ex is InvalidDataException ? ex.Message : Ui.T("无法读取配置。请检查文件编码和读取权限。");
        }
        finally { Sources.IsEnabled = File.IsEnabled = Folder.IsEnabled = true; }
    }

    private void SaveTemplate(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { FileName=Ui.T("ApexShell-导入模板.csv"), Filter=Ui.T("CSV 表格|*.csv") };
        if (picker.ShowDialog(this) != true) return;
        try { System.IO.File.WriteAllText(picker.FileName, ConnectionImport.Template, new UTF8Encoding(true)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(this,Ui.T("无法保存模板。请选择有写入权限的文件夹。")); }
    }

    private void ToggleAll(object sender, RoutedEventArgs e)
    {
        foreach (var row in rows) row.Include = AllRows.IsChecked == true;
        Candidates.Items.Refresh();
        RefreshCounts();
    }

    private void CheckedRow(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: Row row } box) row.Include = box.IsChecked == true;
        RefreshCounts();
    }

    private void RefreshCounts()
    {
        if (preview == null) return;
        int n = rows.Count(r => r.Include);
        AllRows.IsChecked = n == 0 ? false : n == rows.Length ? true : null;
        Confirm.IsEnabled = n > 0;
        Counts.Text = Ui.F($"已选 {n}/{rows.Length}   重复 {preview.Duplicates}   无效 {preview.Invalid}   不支持 {preview.Unsupported}   {Ui.T(preview.Warning)}\n不会迁移密码、私钥内容或启动命令。");
    }
    private void Accept(object sender, RoutedEventArgs e)
    {
        if (!Confirm.IsEnabled) return;
        if (Selected.Kind == ConnectionSource.FinalShell) FinalShellFolder = PathBox.Text;
        DialogResult = true;
    }

    internal Workspace ApplyTo(Workspace latest) => ConnectionImport.Merge(latest, Selected.Kind, rows.Where(r => r.Include).Select(r => r.Entry));
}
