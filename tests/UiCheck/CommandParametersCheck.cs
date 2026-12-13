using System.IO;
using System.Windows;
using System.Windows.Controls;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static void CheckCommandParameters(Window owner, string destination)
    {
        const string plain = "echo ${HOME} {{.Name}} {{item}} {{参数:}}";
        if (CommandParameters.Resolve(owner, plain, true, false) != plain)
            throw new Exception("A literal command was changed.");

        string? Resolve(string text, bool append, bool review, Action<CommandParameters, TextBox[]> action)
        {
            var next = NextDialog<CommandParameters>(owner, Ui.T("快捷命令参数"), dialog =>
            {
                dialog.UpdateLayout();
                if (dialog.Confirm.IsDefault || !dialog.Cancel.IsCancel || !dialog.Preview.IsReadOnly ||
                    !Equals(dialog.Confirm.Content, Ui.T(review ? "核对发送目标" : "确认发送")))
                    throw new Exception("Parameter dialog defaults, review or preview changed.");
                action(dialog, Visuals<TextBox>(dialog.Fields).ToArray());
            });
            string? result = CommandParameters.Resolve(owner, text, append, review);
            if (!next.IsCompleted) throw new Exception("Expected one parameter dialog.");
            next.GetAwaiter().GetResult();
            return result;
        }

        const string template = "echo '{{参数:环境}}' '{{参数:目录=/srv/demo}}' '{{参数:环境}}'";
        const string expected = "echo '预览' '/srv/demo' '预览'";
        string? command = Resolve(template, true, true, (dialog, inputs) =>
        {
            if (inputs.Length != 2 || inputs[0].Text != "" || inputs[1].Text != "/srv/demo" ||
                dialog.Confirm.IsEnabled || dialog.Ending.Text != Ui.T("末尾带回车。"))
                throw new Exception("Wrong parameter order, defaults or empty value handling.");
            inputs[0].Text = "a\nb";
            if (dialog.Confirm.IsEnabled || dialog.Error.Text.Length == 0)
                throw new Exception("Multiline parameter was accepted.");
            inputs[0].Text = "预览";
            if (dialog.Preview.Text != expected || !dialog.Confirm.IsEnabled)
                throw new Exception("Repeated names did not update in the preview.");
            dialog.UpdateLayout();
            Capture(dialog, Path.Combine(destination, "command-parameters.png"));
            Press(dialog.Confirm);
        });
        if (command != expected) throw new Exception("Confirmed text differs from preview.");

        if (Resolve(template, false, false, (dialog, inputs) =>
        {
            if (inputs[0].Text != "" || dialog.Ending.Text != Ui.T("末尾不追加回车。"))
                throw new Exception("Previously entered values or Enter setting leaked.");
            inputs[0].Text = "取消";
            Press(dialog.Cancel);
        }) != null) throw new Exception("Cancel returned a command.");

        const string raw = "$1 {{参数:其他}}";
        if (Resolve("{{参数:x}}/{{参数:x=a=b}}", false, false, (dialog, inputs) =>
        {
            if (inputs.Single().Text != "a=b") throw new Exception("Default was split or ignored.");
            inputs[0].Text = raw;
            Press(dialog.Confirm);
        }) != raw + "/" + raw) throw new Exception("Inserted parameter text was interpreted twice.");

        if (Resolve("{{参数:x=one}} {{参数:x=two}}", true, false, (dialog, inputs) =>
        {
            if (inputs.Single().Text.Length != 0 || dialog.Confirm.IsEnabled)
                throw new Exception("Conflicting defaults were silently applied.");
            dialog.Close();
        }) != null) throw new Exception("Closing a parameter dialog returned a command.");
        Console.WriteLine("PASS quick command parameters: legacy and literal syntax, defaults, one prompt, repeated names, validation, preview, review handoff, cancel, close and no value reuse.");
    }
}
