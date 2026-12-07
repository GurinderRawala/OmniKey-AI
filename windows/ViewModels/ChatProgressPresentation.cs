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
    [GeneratedRegex("[\"']?\\b(api[_-]?key|access[_-]?token|auth[_-]?token|password|secret)[\"']?\\s*[:=]\\s*(?:\"(?:\\\\.|[^\"\\\\])*\"|'(?:\\\\.|[^'\\\\])*'|[^\\s,;]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();

    public static bool TrySanitize(string raw, out string text)
    {
        if (HasPrivateReasoning(raw ?? "")) { text = ""; return false; }
        Match match = Tagged().Match(raw ?? "");
        if (!match.Success) { text = ""; return false; }
        return TrySanitizeProse(match.Groups[1].Value, out text);
    }

    // The API removes progress_summary tags before streaming and replaying
    // agentReasoning. Only call this for prose, after control/tool routing.
    public static bool TrySanitizeReasoning(string raw, out string text) =>
        TrySanitize(raw, out text) || TrySanitizeProse(raw, out text);

    // Legacy daemons sometimes wrapped a milestone in a final-answer tag.
    public static bool IsProgressOnly(string raw) => Tagged().IsMatch(raw) &&
        Regex.Replace(Tagged().Replace(raw, ""), @"</?final_answer\b[^>]*>", "", RegexOptions.IgnoreCase).Trim().Length == 0;

    private static bool HasPrivateReasoning(string raw) =>
        Regex.IsMatch(raw, @"</?(?:thinking|reasoning|analysis)\b", RegexOptions.IgnoreCase);

    private static bool TrySanitizeProse(string candidate, out string text)
    {
        text = "";
        if (string.IsNullOrWhiteSpace(candidate)
            || HasPrivateReasoning(candidate)
            || candidate.Contains("<shell_script>", StringComparison.OrdinalIgnoreCase)
            || candidate.Contains("<final_answer>", StringComparison.OrdinalIgnoreCase)) return false;
        text = Regex.Replace(Secret().Replace(Markup().Replace(candidate, " "), "$1=[REDACTED]"), @"\s+", " ").Trim();
        text = Regex.Replace(text, @"\bsk-[A-Za-z0-9_-]{12,}\b", "[REDACTED]");
        if (text.Length == 0) return false;
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > WordLimit) text = string.Join(" ", words.Take(WordLimit)) + ".";
        // Progress frames are prose emitted immediately before a tool call.
        // Reject obvious command/result payloads that belong in Tool activity.
        return !text.StartsWith("[terminal ", StringComparison.OrdinalIgnoreCase)
            && !text.StartsWith("TERMINAL OUTPUT:", StringComparison.OrdinalIgnoreCase)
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
        or ChatBlockKind.TerminalOutput or ChatBlockKind.WebCall or ChatBlockKind.McpCall or ChatBlockKind.ImageRendering or ChatBlockKind.GenericTool;

    public static bool IsTimelineActivity(ChatBlockKind kind) => kind == ChatBlockKind.AgentReasoning || IsToolActivity(kind);

    public static int ActiveToolIndex(System.Collections.Generic.IReadOnlyList<ChatBlockKind> kinds, bool streaming)
    {
        if (!streaming || kinds.Contains(ChatBlockKind.FinalAnswer)) return -1;
        for (int i = kinds.Count - 1; i >= 0; i--)
            if (IsToolActivity(kinds[i])) return kinds[i] == ChatBlockKind.TerminalOutput ? -1 : i;
        return -1;
    }
}
