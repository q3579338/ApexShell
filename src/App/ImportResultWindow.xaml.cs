using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal partial class ImportResultWindow : Window
{
    private readonly Func<IReadOnlyDictionary<Guid, SshKeySelection>, bool> save;
    private readonly Func<Window, SshKeySelection?, Guid?, SshKeySelection?>? select;
    private readonly Func<Guid, SshKeyInfo?> find;
    private readonly KeyChoice[] choices;

    internal sealed class KeyChoice(ServerProfile[] profiles) : INotifyPropertyChanged
    {
        public ServerProfile[] Profiles { get; } = profiles;
        public string Note { get; init; } = "";
        public string Reason => HasSelection ? "" : Note;
        public string Names => string.Join(Ui.T("、"), Profiles.Select(s => s.Name));
        public SshKeySelection? Selection { get; private set; }
        public bool HasSelection => Selection != null;
        public string DisplayPath => Selection?.Label ?? Ui.T("尚未选择私钥");
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Select(SshKeySelection? key)
        {
            Selection = key;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    internal ImportResultWindow(Window owner, string report, IReadOnlyList<ServerProfile[]> groups, Func<IReadOnlyDictionary<Guid, SshKeySelection>, bool> save,
        Func<Window, SshKeySelection?, Guid?, SshKeySelection?>? select, Func<Guid, SshKeyInfo?> find,
        IReadOnlyDictionary<Guid, string> reasons, IReadOnlyList<KeyReview> reviews)
    {
        InitializeComponent();
        Owner = owner;
        this.save = save;
        this.select = select;
        this.find = find;
        Report.Text = report;
        KeyReviews.ItemsSource = reviews.OrderByDescending(r => r.CanSwitch).ToArray();
        ReviewedSection.Visibility = reviews.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        choices = groups.Select(g => new KeyChoice(g) { Note = reasons.GetValueOrDefault(g[0].Id, "") }).ToArray();
        KeyChoices.ItemsSource = choices;
        KeySection.Visibility = choices.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void BrowseKey(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: KeyChoice group }) return;
        if (select != null)
        {
            if (select(this, group.Selection, group.Profiles[0].Id) is { } key) { group.Select(key); KeyError.Text = ""; }
            return;
        }
        var picker = new OpenFileDialog { Title = Ui.T("选择 OpenSSH 或 PEM 私钥"), Filter = Ui.T("所有文件 (*.*)|*.*"), CheckFileExists = true };
        if (picker.ShowDialog(this) == true) SelectKey(group, picker.FileName);
    }

    internal bool SelectKey(KeyChoice group, string path)
    {
        try
        {
            SshKeyFile.RequiresPassphrase(path);
            group.Select(SshKeySelection.File(System.IO.Path.GetFullPath(path)));
            KeyError.Text = "";
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { KeyError.Text = error.Message; return false; }
    }

    private void ClearKey(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: KeyChoice group }) group.Select(null);
        KeyError.Text = "";
    }

    private void FinishClicked(object sender, RoutedEventArgs e)
    {
        var paths = new Dictionary<Guid, SshKeySelection>();
        foreach (var choice in choices)
        {
            if (choice.Selection is not { } key) continue;
            if (key.Id is Guid id && find(id) == null) { KeyError.Text = Ui.T("所选私钥已删除，请重新选择。"); return; }
            if (key.Path is string path && !SelectKey(choice, path)) return;
            foreach (var profile in choice.Profiles) paths.Add(profile.Id, key);
        }
        if (save(paths)) DialogResult = true;
    }
}
