using System;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace OmniKey.Windows.Diffs;

internal static class DiffViewerError
{
    internal static string Message(Exception error) => error switch
    {
        SessionDiffException => error.Message,
        WebView2RuntimeNotFoundException => "Install Microsoft Edge WebView2 Runtime, then retry.",
        OperationCanceledException => "Loading changes timed out. Retry or check the backend connection.",
        HttpRequestException => "Could not connect to the diff backend. Check your connection and sign-in, then retry.",
        JsonException => "The backend returned an invalid diff response. Retry or update the daemon.",
        _ => "Cannot display changes. Retry; diagnostic details are in ~/.omnikey/windows-app.log.",
    };
}