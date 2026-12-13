using System.ComponentModel;
using System.IO;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Highlighting;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public partial class RemoteEditorWindow : Window
{
    private readonly Func<RemoteDocument, string, CancellationToken, Task<RemoteDocument>> saveText;
    private readonly CancellationToken token;
    private RemoteDocument document;
    private bool dirty, saving;
    private Func<string>? statusText, findText;

    public RemoteEditorWindow(string host, RemoteFiles remote, RemoteDocument document, CancellationToken token)
        : this(host, remote.SaveTextAsync, document, token) { }

    internal RemoteEditorWindow(string host, Func<RemoteDocument, string, CancellationToken, Task<RemoteDocument>> saveText,
        RemoteDocument document, CancellationToken token)
    {
        this.saveText = saveText;
        this.document = document;
        this.token = token;
        InitializeComponent();
        void RefreshLanguage()
        {
            Title = Ui.F($"远程编辑  ·  {host}");
            if (statusText != null) Status.Text = statusText();
            if (findText != null) FindFeedback.Text = findText();
            UpdatePosition();
        }
        Location.Text = document.Path;
        Location.ToolTip = document.Path;
        Editor.Text = document.Text;
        Editor.Document.UndoStack.ClearAll();
        var extension = Path.GetExtension(document.Path).ToLowerInvariant();
        Editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinitionByExtension(extension);
        if (Editor.SyntaxHighlighting == null && extension is ".sh" or ".bash" or ".yml" or ".yaml" or ".conf" or ".env" or ".ini")
        {
            const string definition = """
                <SyntaxDefinition name="ShellConfig" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
                  <RuleSet>
                    <Span foreground="#228045" begin="#" />
                    <Span foreground="#A34B16" begin="&quot;" end="&quot;"/>
                    <Span foreground="#A34B16" begin="'" end="'"/>
                    <Rule foreground="#155C9A">\b[\w.-]+(?=\s*[:=])</Rule>
                    <Rule foreground="#8340AB">\$\w+|\b(if|then|else|fi|case|esac|while|do|done|for|in|export|true|false|null|\d+)\b</Rule>
                  </RuleSet>
                </SyntaxDefinition>
                """;
            using var reader = System.Xml.XmlReader.Create(new StringReader(definition));
            Editor.SyntaxHighlighting = ICSharpCode.AvalonEdit.Highlighting.Xshd.HighlightingLoader.Load(reader,HighlightingManager.Instance);
        }
        Editor.TextArea.Caret.PositionChanged += (_, _) => UpdatePosition();
        folds = FoldingManager.Install(Editor.TextArea);
        refresh.Tick += (_, _) => UpdateFolds();
        Ui.Changed += RefreshLanguage;
        Closed += (_, _) => { Ui.Changed -= RefreshLanguage; refresh.Stop(); };
        RefreshLanguage();
        UpdateFolds();
        dirty = Save.IsEnabled = false;
        SetStatus(() => Ui.T("保存时自动上传到当前服务器"));
        Loaded += (_, _) => { Editor.Focus(); UpdatePosition(); };
    }

    private void SetStatus(Func<string> text)
    {
        statusText = text;
        Status.Text = text();
    }

    private void SetFindFeedback(Func<string>? text)
    {
        findText = text;
        FindFeedback.Text = text?.Invoke() ?? "";
    }

    public bool Uploaded { get; private set; }
    private void UpdatePosition()
    {
        if (Editor is null || Editor.LineCount < 1) return;
        var caret = Editor.TextArea.Caret;
        Position.Text = Ui.F($"{caret.Line} 行，{caret.Column} 列    ·    {document.Format}");
    }

    private readonly FoldingManager folds;
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private void UpdateFolds()
    {
        refresh.Stop();
        var regions = new List<NewFolding>();
        var stack = new Stack<(int Depth, int Start)>();
        int last = 0;
        foreach (var line in Editor.Document.Lines)
        {
            var text = Editor.Document.GetText(line);
            if (string.IsNullOrWhiteSpace(text)) continue;
            int indent = text.Length - text.TrimStart().Length;
            while (stack.TryPeek(out var item) && indent <= item.Depth)
            {
                stack.Pop();
                if (last > item.Start) regions.Add(new NewFolding(item.Start, last));
            }
            stack.Push((indent, line.EndOffset));
            last = line.EndOffset;
        }
        foreach (var item in stack)
            if (last > item.Start) regions.Add(new NewFolding(item.Start, last));
        folds.UpdateFoldings(regions.OrderBy(f => f.StartOffset), -1);
    }

    private void ToggleFolds(object sender, RoutedEventArgs e)
    {
        UpdateFolds();
        bool collapse = !folds.AllFoldings.Any(f => f.IsFolded);
        foreach (var section in folds.AllFoldings) section.IsFolded = collapse;
        if (!folds.AllFoldings.Any()) SetStatus(() => Ui.T("当前文件没有缩进代码块。"));
    }
    private void TextChanged(object sender, EventArgs e)
    {
        refresh.Stop();
        refresh.Start();
        dirty = Save.IsEnabled = true;
        SetStatus(() => Ui.T("尚未保存"));
    }

    private async void HandleKey(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if ((e.Key == Key.F || e.Key == Key.H) && modifiers == ModifierKeys.Control)
        { e.Handled = true; OpenSearch(e.Key == Key.H); }
        else if (e.Key == Key.S && modifiers == ModifierKeys.Control)
        { e.Handled = true; await SaveAsync(); }
        else if ((e.Key == Key.F3 || e.Key == Key.Enter && Needle.IsKeyboardFocusWithin) &&
                 modifiers is ModifierKeys.None or ModifierKeys.Shift)
        { e.Handled = true; Find(modifiers == ModifierKeys.Shift); }
        else if (e.Key == Key.Escape && FindPanel.IsVisible)
        { e.Handled = true; HideFindClicked(sender, e); }
    }

    private void OpenSearch(bool replace)
    {
        if (Editor.SelectedText is { Length: > 0 and <= 1024 } selected && !selected.Contains('\n')) Needle.Text = selected;
        FindPanel.Visibility = Visibility.Visible;
        ReplacePanel.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        SetFindFeedback(null);
        Needle.Focus();
        Needle.SelectAll();
    }

    private StringComparison Comparison => MatchCase.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    private void FindClicked(object sender, RoutedEventArgs e) => OpenSearch(false);
    private void ShowReplaceClicked(object sender, RoutedEventArgs e) => OpenSearch(true);
    private void HideFindClicked(object sender, RoutedEventArgs e) { FindPanel.Visibility = Visibility.Collapsed; Editor.Focus(); }
    private void NextMatch(object sender, RoutedEventArgs e) => Find(false);
    private void PreviousMatch(object sender, RoutedEventArgs e) => Find(true);

    private void Find(bool backwards)
    {
        if (Needle.Text.Length == 0) { OpenSearch(ReplacePanel.IsVisible); return; }
        string value = Editor.Text, needle = Needle.Text;
        int pos = Editor.SelectionStart;
        int index = backwards ? value.AsSpan(0, pos).LastIndexOf(needle, Comparison) :
            value.IndexOf(needle, pos + Editor.SelectionLength, Comparison);
        if (index < 0) index = backwards ? value.LastIndexOf(needle, Comparison) : value.IndexOf(needle, Comparison);
        if (index < 0) { SetFindFeedback(() => Ui.T("没有找到匹配的文本。")); return; }
        Editor.Select(index, needle.Length);
        foreach (var region in folds.GetFoldingsContaining(index)) region.IsFolded = false;
        Editor.ScrollToLine(Editor.Document.GetLineByOffset(index).LineNumber);
        int line = Editor.Document.GetLineByOffset(index).LineNumber;
        SetFindFeedback(() => Ui.F($"第 {line} 行"));
    }

    private void ReplaceClicked(object sender, RoutedEventArgs e)
    {
        if (saving || Needle.Text.Length == 0) return;
        if (Editor.SelectedText.Equals(Needle.Text, Comparison)) Editor.SelectedText = Replacement.Text;
        Find(false);
    }

    private void ReplaceAllClicked(object sender, RoutedEventArgs e)
    {
        string value = Editor.Text, needle = Needle.Text, replacement = Replacement.Text;
        if (saving || needle.Length == 0) return;
        int count = 0, pos = 0;
        while ((pos = value.IndexOf(needle, pos, Comparison)) >= 0) { count++; pos += needle.Length; }
        if (count == 0) { SetFindFeedback(() => Ui.T("没有找到匹配的文本。")); return; }
        if (value.Length + (long)count * (replacement.Length - needle.Length) > 4 * 1024 * 1024)
        { SetFindFeedback(() => Ui.T("替换后将超出编辑器的文件大小限制。")); return; }
        Editor.BeginChange();
        try { Editor.SelectAll(); Editor.SelectedText = value.Replace(needle, replacement, Comparison); Editor.Select(0, 0); }
        finally { Editor.EndChange(); }
        SetFindFeedback(() => Ui.F($"已替换 {count} 处。"));
    }

    private async void SaveClicked(object sender, RoutedEventArgs e) => await SaveAsync();

    private async Task SaveAsync()
    {
        if (!dirty || saving) return;
        Editor.IsReadOnly = saving = true;
        Save.IsEnabled = false;
        SetStatus(() => Ui.T("正在检查远端版本并上传…"));
        try
        {
            document = await saveText(document, Editor.Text, token);
            Uploaded = true;
            dirty = false;
            DateTime savedAt = DateTime.Now;
            SetStatus(() => Ui.F($"已保存到服务器  ·  {savedAt:HH:mm:ss}"));
        }
        catch (OperationCanceledException) { SetStatus(() => Ui.T("连接已断开，请先复制保留编辑内容。")); }
        catch (Exception ex)
        {
            string message = ex.Message;
            SetStatus(() => Ui.F($"保存失败。{message}"));
        }
        finally { Editor.IsReadOnly = saving = false; Save.IsEnabled = dirty; }
    }

    private void EditorClosing(object? sender, CancelEventArgs e)
    {
        e.Cancel = saving || (dirty && Dialogs.ConfirmChoice(this, Ui.T("放弃尚未上传的改动？"), Ui.T("远程编辑"), MessageBoxImage.Question) != MessageBoxResult.Yes);
    }
}
