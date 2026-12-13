using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

internal partial class CommandParameters : Window
{
    // Keep the explicit legacy marker in all languages. Shell, Go and other template syntax is opaque.
    private static readonly Regex Token = new(@"\{\{参数:([^={}\r\n]{1,64})(?:=([^{}\r\n]*))?\}\}");
    private readonly List<(int Start, int Length, TextBox Input)> slots = [];
    private readonly string template;
    private readonly bool append;
    private string? expanded;

    internal static string Help
    {
        get
        {
            string name = Ui.T("名称");
            string required = "{{参数:" + name + "}}";
            string preset = "{{参数:" + name + "=demo}}";
            return Ui.F($"命令内容    用 {required} 或 {preset} 设置参数，发送前可修改并预览。");
        }
    }

    internal static string? Resolve(Window? owner, string text, bool append, bool reviewNext)
    {
        var first = Token.Match(text);
        if (!first.Success) return text;
        var dialog = new CommandParameters(text, first, append, reviewNext) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.expanded : null;
    }

    private CommandParameters(string text, Match first, bool append, bool reviewNext)
    {
        template = text;
        this.append = append;
        InitializeComponent();
        Confirm.Content = reviewNext ? Ui.T("核对发送目标") : Ui.T("确认发送");
        var inputs = new Dictionary<string, TextBox>(StringComparer.Ordinal);
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var match = first; match.Success; match = match.NextMatch())
        {
            string name = match.Groups[1].Value;
            if (!inputs.TryGetValue(name, out var box))
            {
                box = new TextBox { AcceptsReturn = true, MaxLines = 2, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                AutomationProperties.SetName(box, name);
                var row = new Grid { Margin = new Thickness(0, 0, 4, 7) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                var label = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0) };
                row.Children.Add(label);
                Grid.SetColumn(box, 1);
                row.Children.Add(box);
                Fields.Children.Add(row);
                inputs.Add(name, box);
            }
            if (match.Groups[2] is { Success: true } preset)
            {
                // Conflicting presets require an explicit choice instead of silently picking one.
                if (!defaults.TryAdd(name, preset.Value) && defaults[name] != preset.Value)
                    defaults[name] = "";
            }
            slots.Add((match.Index, match.Length, box));
        }
        foreach (var (name, box) in inputs)
        {
            box.Text = defaults.GetValueOrDefault(name, "");
            box.TextChanged += (_, _) => RefreshPreview();
        }
        Height = Math.Min(SystemParameters.WorkArea.Height - 24, 325 + 34 * Math.Min(inputs.Count, 8));
        RefreshPreview();
        Loaded += (_, _) =>
        {
            var focus = inputs.Values.FirstOrDefault(box => string.IsNullOrWhiteSpace(box.Text)) ?? inputs.Values.First();
            focus.Focus();
            focus.SelectAll();
        };
    }

    private void RefreshPreview()
    {
        string? error = null;
        var result = new StringBuilder();
        int offset = 0;
        // Only replace ranges from the stored template. Parameter text is never parsed a second time.
        foreach (var (start, length, input) in slots)
        {
            string value = input.Text;
            if (string.IsNullOrWhiteSpace(value))
            {
                error ??= Ui.T("请填写全部参数。");
                value = template.Substring(start, length);
            }
            else if (value.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'))
                error = Ui.T("参数须为单行，不能包含控制字符。");
            if ((long)result.Length + start - offset + value.Length > TerminalInputQueue.MaxCharacters)
            {
                RejectOversize();
                return;
            }
            result.Append(template, offset, start - offset).Append(value);
            offset = start + length;
        }
        string text = result.Append(template, offset, template.Length - offset).ToString();
        string outgoing = text.ReplaceLineEndings("\r");
        bool addEnter = append && !outgoing.EndsWith('\r');
        if (outgoing.Length + (addEnter ? 1 : 0) > TerminalInputQueue.MaxCharacters)
        {
            RejectOversize();
            return;
        }
        Ending.Text = append || outgoing.EndsWith('\r') ? Ui.T("末尾带回车。") : Ui.T("末尾不追加回车。");
        Preview.Text = text;
        Error.Text = error ?? "";
        expanded = error == null ? text : null;
        Confirm.IsEnabled = expanded != null;
    }

    private void RejectOversize()
    {
        expanded = null;
        Confirm.IsEnabled = false;
        Preview.Clear();
        Error.Text = Ui.T("替换后的命令过长，请缩短参数。");
    }

    private void ConfirmClicked(object sender, RoutedEventArgs e)
    {
        if (expanded != null) DialogResult = true;
    }

    private void CancelClicked(object sender, RoutedEventArgs e) => DialogResult = false;
}
