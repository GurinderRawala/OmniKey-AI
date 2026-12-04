using System;

namespace OmniKey.Windows;

internal static class AgentCompletionPolicy
{
    // macOS uses >= 120 seconds for notification-only completion.
    internal static bool CanAutoPaste(TimeSpan elapsed, bool targetAvailable, bool focusSafe) =>
        elapsed >= TimeSpan.Zero && elapsed < TimeSpan.FromMinutes(2) && targetAvailable && focusSafe;

    internal static bool CanStart(bool running, bool loading, string? request, string? model, bool sessionBusy) =>
        !running && !loading && !sessionBusy && !string.IsNullOrWhiteSpace(request) && !string.IsNullOrWhiteSpace(model);
}
