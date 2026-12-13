using System.Windows;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class MonitorWindow : Window
{
    public MonitorWindow(string name, TerminalSession session, CancellationToken token)
    {
        InitializeComponent();
        void RefreshTitle() => Title = Ui.F($"系统信息-{name}");
        RefreshTitle();
        Ui.Changed += RefreshTitle;
        var panel = new MonitorPanel(name, session, token);
        Content = panel;
        Closed += (_, _) => { Ui.Changed -= RefreshTitle; panel.Dispose(); };
    }
}
