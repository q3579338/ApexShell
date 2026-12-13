using System.IO;
using Microsoft.Web.WebView2.Core;

namespace SshWorkbench.Desktop;

internal static class TerminalResources
{
    private const string Host = "terminal.ssh-workbench.local";
    public const string Url = "https://" + Host + "/index.html";

    public static void Attach(CoreWebView2 browser)
    {
        browser.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        browser.WebResourceRequested += (_, args) =>
        {
            var environment = browser.Environment;
            if (args.Request.Method != "GET" || !Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || uri.Host != Host || !uri.IsDefaultPort)
            {
                args.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "Content-Type: text/plain");
                return;
            }

            var mime = Path.GetExtension(uri.AbsolutePath) switch
            {
                ".html" => "text/html",
                ".js" => "text/javascript",
                ".css" => "text/css",
                ".ttf" => "font/ttf",
                _ => null
            };
            var resource = mime is null ? null :
                typeof(TerminalResources).Assembly.GetManifestResourceStream("Terminal" + uri.AbsolutePath);
            args.Response = resource is null
                ? environment.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain")
                : environment.CreateWebResourceResponse(resource, 200, "OK",
                    $"Content-Type: {mime}; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
        };
    }
}
