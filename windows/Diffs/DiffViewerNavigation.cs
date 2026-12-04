using System;
using System.IO;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace OmniKey.Windows.Diffs;

// Serve the document from memory so WebView2's 2 MiB NavigateToString limit
// doesn't apply and workspace contents never need a temporary HTML file.
internal sealed class DiffViewerNavigation
{
    private const string Document = "https://diff.omnikey.invalid/document";
    private string? _pendingUri;
    private byte[]? _pendingBody;

    public void Attach(CoreWebView2 browser, CoreWebView2Environment environment)
    {
        browser.NavigationStarting += (_, e) => e.Cancel = e.Uri != _pendingUri;
        browser.NewWindowRequested += (_, e) => e.Handled = true;
        browser.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        browser.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Uri == _pendingUri && e.ResourceContext == CoreWebView2WebResourceContext.Document && _pendingBody is { } body)
            {
                _pendingUri = null;
                _pendingBody = null;
                e.Response = environment.CreateWebResourceResponse(new MemoryStream(body, writable: false), 200, "OK",
                    "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            }
            else
                e.Response = environment.CreateWebResourceResponse(null, 403, "External resources disabled", "");
        };
    }

    public void Show(CoreWebView2 browser, string html)
    {
        _pendingBody = Encoding.UTF8.GetBytes(html);
        _pendingUri = $"{Document}/{Guid.NewGuid():N}";
        browser.Navigate(_pendingUri);
    }
}
