namespace SshWorkbench.Core;

// Desktop supplies its UI catalog. CLI and library consumers retain the default text.
internal static class CoreMessages
{
    internal static Func<string, string> Translate { get; set; } = static text => text;
    internal static string T(string text) => Translate(text);
    internal static string F(FormattableString text) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, Translate(text.Format), text.GetArguments());
}
