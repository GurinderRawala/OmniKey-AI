using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace OmniKey.Windows.ViewModels;

internal static partial class ProgressMilestoneText
{
    private const int WordLimit = 150;
    [GeneratedRegex(@"<progress_summary\b[^>]*>([\s\S]*?)(?:</progress_summary\s*>|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Tagged();
    [GeneratedRegex(@"```[\s\S]*?```|<[^>]+>")]
    private static partial Regex Markup();
    [GeneratedRegex(@"\b(api[_-]?key|access[_-]?token|auth[_-]?token|password|secret)\s*[:=]\s*([^\s,;]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();

    public static bool TrySanitize(string raw, out string text)
    {
        Match match = Tagged().Match(raw ?? "");
        if (!match.Success) { text = ""; return false; }
        string candidate = match.Groups[1].Value;
        text = Regex.Replace(Secret().Replace(Markup().Replace(candidate, " "), "$1=[REDACTED]"), @"\s+", " ").Trim();
        if (text.Length == 0) return false;
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > WordLimit) text = string.Join(" ", words.Take(WordLimit)) + ".";
        // Progress frames are prose emitted immediately before a tool call.
        // Reject obvious command/result payloads that belong in Tool activity.
        return !text.StartsWith("TERMINAL OUTPUT:", StringComparison.OrdinalIgnoreCase)
            && !text.StartsWith("COMMAND ERROR:", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("<shell_script>", StringComparison.OrdinalIgnoreCase);
    }
}

internal static class ToolActivityPresentation
{
    public static string Label(ChatBlockKind kind, string text, bool active)
    {
        string tool = kind switch
        {
            ChatBlockKind.ShellCommand => "Shell command",
            ChatBlockKind.TerminalOutput => "Shell command",
            ChatBlockKind.WebCall => ExtractName(text, "Web tool"),
            ChatBlockKind.McpCall => ExtractName(text, "MCP tool"),
            ChatBlockKind.ImageRendering => "Image generation",
            _ => "Tool activity",
        };
        string state = kind == ChatBlockKind.TerminalOutput
            ? (AgentTimelineSummarizer.TerminalOutputFailed(text) ? "failed" : "completed")
            : active ? "running" : "completed";
        return $"{tool} - {state}";
    }

    private static string ExtractName(string text, string fallback)
    {
        string first = (text ?? "").Split('\n').FirstOrDefault()?.Trim() ?? "";
        int colon = first.IndexOf(':');
        return colon >= 0 && colon + 1 < first.Length ? first[(colon + 1)..].Trim() : fallback;
    }
}

/// Matches macOS: prose and metadata do not end the initial thinking phase.
internal static class ChatThinkingPresentation
{
    public static bool IsAwaitingTool(System.Collections.Generic.IEnumerable<ChatBlockKind> kinds, bool streaming) =>
        streaming && !kinds.Any(kind => IsToolActivity(kind) || kind == ChatBlockKind.FinalAnswer);

    public static bool IsToolActivity(ChatBlockKind kind) => kind is ChatBlockKind.ShellCommand
        or ChatBlockKind.TerminalOutput or ChatBlockKind.WebCall or ChatBlockKind.McpCall or ChatBlockKind.ImageRendering;

    public static bool IsTimelineActivity(ChatBlockKind kind) => kind == ChatBlockKind.AgentReasoning || IsToolActivity(kind);

    public static int ActiveToolIndex(System.Collections.Generic.IReadOnlyList<ChatBlockKind> kinds, bool streaming)
    {
        if (!streaming || kinds.Contains(ChatBlockKind.FinalAnswer)) return -1;
        for (int i = kinds.Count - 1; i >= 0; i--)
            if (IsToolActivity(kinds[i])) return kinds[i] == ChatBlockKind.TerminalOutput ? -1 : i;
        return -1;
    }
}
