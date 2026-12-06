using System;
using System.Collections.Generic;
using OmniKey.Windows.Diffs;
using OmniKey.Windows.Skills;

namespace OmniKey.Windows
{
    internal enum ChatMessageRole
    {
        User,
        Assistant,
        System
    }

    internal enum ChatBlockKind
    {
        AgentReasoning,
        ShellCommand,
        TerminalOutput,
        WebCall,
        McpCall,
        ImageRendering,
        SessionDiff,
        LiveDiff,
        FinalAnswer,
        GenericTool
    }

    internal sealed class ChatBlock
    {
        /// <summary>Per-block display cap for non-final-answer text. Long
        /// terminal dumps were stalling the WPF render loop and causing a
        /// visible type lag in the composer; we trim at the model boundary
        /// so every consumer (live stream, history hydration) is covered
        /// while the full text is still sent back to the agent in
        /// <see cref="ChatSessionRunner"/>.</summary>
        public const int MaxDisplayChars = 2000;

        public Guid Id { get; } = Guid.NewGuid();
        public ChatBlockKind Kind { get; }
        public string Text { get; set; }
        // Local transport errors are not persisted assistant answers.
        public bool IsLocalError { get; init; }
        public SavedSessionDiff? SessionDiff { get; }
        public LiveTurnDiff? LiveDiff { get; }

        public ChatBlock(ChatBlockKind kind, string text, SavedSessionDiff? sessionDiff = null, LiveTurnDiff? liveDiff = null)
        {
            Kind = kind;
            SessionDiff = sessionDiff;
            LiveDiff = liveDiff;
            Text = kind is ChatBlockKind.FinalAnswer or ChatBlockKind.SessionDiff ? text : TruncateForDisplay(text);
        }

        private static string TruncateForDisplay(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= MaxDisplayChars) return text;
            return text.Substring(0, MaxDisplayChars) + "\n…[truncated]";
        }
    }

    internal sealed class ChatMessage : ISteeringBubble
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string? PersistedId { get; private set; }
        public ChatMessageRole Role { get; }
        public string Text { get; set; }
        public List<ChatBlock> Blocks { get; set; }
        public bool IsSteering { get; }

        /// <summary>Set when a steering update was not applied (rejected, not
        /// delivered, or the task ended first). Live-only; the bubble is kept
        /// so its text is never lost.</summary>
        public string? SteeringFailureReason { get; set; }

        /// <summary>Live acknowledgement state of a steering bubble. Only
        /// <see cref="SteeringBubbleState.Applied"/> may look accepted.</summary>
        public SteeringBubbleState SteeringState { get; set; } = SteeringBubbleState.Pending;

        /// <summary>No acknowledgement within the deadline; it may still apply.</summary>
        public bool SteeringUnconfirmed { get; set; }

        private ChatMessage(
            ChatMessageRole role,
            string text,
            List<ChatBlock>? blocks = null,
            bool isSteering = false)
        {
            Role = role;
            Text = text;
            Blocks = blocks ?? new List<ChatBlock>();
            IsSteering = isSteering;
        }

        public static ChatMessage User(string text, bool isSteering = false) =>
            new(ChatMessageRole.User, text, isSteering: isSteering);
        public static ChatMessage Assistant() => new(ChatMessageRole.Assistant, "");
        public static ChatMessage System(string text) => new(ChatMessageRole.System, text);
        public ChatMessage WithPersistedId(string? id) { PersistedId = string.IsNullOrWhiteSpace(id) ? null : id; return this; }
    }
}
