using System.IO;
using System.Security.Principal;
using System.Windows;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class App : Application
{
    private WorkbenchInstance? instance;
    private PortableVault? vault;
    private WorkspaceStore? workspaceStore;
    private FileStream? folderLease;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        string root = Path.GetDirectoryName(Environment.ProcessPath!)!;
        string data = Path.Combine(root, "Data");
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? Environment.UserName;
        instance = new WorkbenchInstance(@"Local\ApexShell-" + sid + "-" + PortableWorkspace.DirectoryId(data));
        if (!instance.IsPrimary)
        {
            Shutdown();
            return;
        }
        try
        {
            folderLease = PortableWorkspace.AcquireFolder(root);
            string original = data;
            data = WorkspaceSelection.Current(root);
            Ui.ReadLanguage(data);
            var session = Dialogs.OpenPortable(data, WorkspaceStore.DefaultDirectory);
            if (session == null && data != original && PortableWorkspace.IsInitialized(original) &&
                MessageBox.Show(Ui.T("是否切回原工作区？已导入的工作区会保留。"), "ApexShell", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            {
                data = original;
                WorkspaceSelection.Select(data);
                Ui.ReadLanguage(data);
                session = Dialogs.OpenPortable(data, WorkspaceStore.DefaultDirectory);
            }
            if (session == null) { Shutdown(); return; }
            vault = session.Vault;
            workspaceStore = new WorkspaceStore(data, vault);
            var window = new MainWindow(workspaceStore);
            if (session.MigrationResult != null) window.AppStatus.Text = session.MigrationResult;
            MainWindow = window;
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            window.Show();
            instance.Listen(Dispatcher, HandleRelaunch);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            MessageBox.Show(Ui.F($"无法打开便携目录。请使用可写的文件夹，并检查它是否已被占用。\n{error.Message}"), "ApexShell", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    internal static void HandleRelaunch()
    {
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal)
        {
            Current.Windows.OfType<Window>().LastOrDefault(w => w.IsVisible && w is not SshWorkbench.Desktop.MainWindow)?.Activate();
            return;
        }
        var windows = Current.Windows.OfType<MainWindow>().ToArray();
        var current = windows.FirstOrDefault(w => w.IsActive) ?? windows.LastOrDefault();
        if (current == null)
        {
            // A standalone Remote Desktop window can outlive the last workspace window.
            if (Current is App { workspaceStore: { } store } app && Current.Windows.OfType<WorkspaceDesktop>().Any())
            {
                var reopened = new MainWindow(store);
                app.MainWindow = reopened;
                reopened.Show();
            }
            return;
        }
        if (!current.IsVisible || current.WindowState == WindowState.Minimized || !current.IsEnabled)
            current.RestoreWindow();
        else current.OpenWorkspaceWindow();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        RemoteDesktop.RemoveTunnelFilesOnExit();
        vault?.Dispose();
        folderLease?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
