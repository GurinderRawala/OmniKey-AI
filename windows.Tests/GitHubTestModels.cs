using System.Collections.Generic;
namespace OmniKey.Windows
{
    public enum ChatBlockKind { AgentReasoning, ShellCommand, TerminalOutput, WebCall, McpCall, ImageRendering, SessionDiff, LiveDiff, FinalAnswer }
    internal sealed class ChatMessage { public string Text { get; set; } = ""; public List<ChatBlock> Blocks { get; } = new(); }
    internal sealed class ChatBlock { public ChatBlock(ChatBlockKind kind, string text, OmniKey.Windows.Diffs.SavedSessionDiff? sessionDiff = null, OmniKey.Windows.Diffs.LiveTurnDiff? liveDiff = null) { Kind = kind; Text = text; SessionDiff = sessionDiff; LiveDiff = liveDiff; } public ChatBlockKind Kind { get; set; } public string Text { get; set; } = ""; public OmniKey.Windows.Diffs.LiveTurnDiff? LiveDiff { get; set; } public OmniKey.Windows.Diffs.SavedSessionDiff? SessionDiff { get; set; } }
}
