using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using OmniKey.Windows.Diffs;
using OmniKey.Windows.ViewModels;

namespace OmniKey.Windows
{
    internal sealed class SessionHistoryEntryDto
    {
        public string Id { get; set; } = "";
        public string Role { get; set; } = "";
        public string Text { get; set; } = "";
        public bool IsNormalized { get; set; }
        public List<SessionHistoryBlockDto>? Blocks { get; set; }
    }

    internal sealed class SessionHistoryBlockDto
    {
        public string Kind { get; set; } = "";
        public string Text { get; set; } = "";
        public bool HasActivity { get; set; }
        public SavedSessionDiff? SessionDiff { get; set; }
    }

    internal static class SessionHistory
    {
        // Keep in sync with api/src/agent/injectedUserPrompts.ts. Terminal feedback is not a recovery prompt.
        private static readonly string[] RecoveryPrefixes =
        {
            "A command timed out. Its execution outcome may be incomplete.",
            "Agent progress checkpoint:",
            "Progress update delivered.",
            "Progress-only response recovery:",
            "IMPORTANT: The web search tool failed",
            "Web research is complete",
            "Your previous response exceeded the output length limit",
            "Your response was plain text",
            "Content was truncated",
        };

        private static bool IsRecoveryPrompt(string text) =>
            RecoveryPrefixes.Any(prefix => text.TrimStart().StartsWith(prefix, StringComparison.Ordinal));

        private static string? Read(JsonElement el, string name) =>
            el.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        public static List<SessionHistoryEntryDto> Parse(JsonElement root)
        {
            var messages = new List<SessionHistoryEntryDto>();
            if (!root.TryGetProperty("messages", out var arr) || arr.ValueKind != JsonValueKind.Array) return messages;
            // Current routes classify raw control input before returning display text.
            // Reapplying legacy wording heuristics would erase genuine user input.
            bool normalized = root.TryGetProperty("pageInfo", out _) || arr.EnumerateArray().Any(el => el.TryGetProperty("blocks", out _)) ||
                (arr.GetArrayLength() > 0 && arr.EnumerateArray().All(el =>
                    Regex.IsMatch(Read(el, "id") ?? "", @"^(?:\d+-user|assistant-\d+)$")));
            foreach (var el in arr.EnumerateArray())
            {
                var role = Read(el, "role");
                var text = Read(el, "text") ?? Read(el, "content") ?? "";
                if (string.Equals(role, "user", StringComparison.OrdinalIgnoreCase) &&
                    ((el.TryGetProperty("internal_instruction", out var flag) && flag.ValueKind == JsonValueKind.True) || (!normalized && IsRecoveryPrompt(text))))
                    continue;
                messages.Add(new SessionHistoryEntryDto {
                    Id = el.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                    Role = role ?? "",
                    Text = text,
                    IsNormalized = normalized,
                    Blocks = ParseSessionHistoryBlocks(el),
                });
            }
            return messages;
        }

        public static IEnumerable<SessionHistoryBlockDto> AssistantBlocks(SessionHistoryEntryDto entry)
        {
            if (!entry.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase)) yield break;
            if (entry.Blocks is { } blocks)
            {
                foreach (var block in blocks)
                    yield return block.Kind == "agentReasoning" && (block.HasActivity || IsLegacyToolText(block.Text))
                        ? new SessionHistoryBlockDto { Kind = LegacyToolKind(block.Text), Text = block.Text }
                        : block;
                yield break;
            }

            // Older, flat transcripts used explicit progress tags or plain final answers.
            if (ProgressMilestoneText.IsProgressOnly(entry.Text) && ProgressMilestoneText.TrySanitize(entry.Text, out var progress))
                yield return new SessionHistoryBlockDto { Kind = "agentReasoning", Text = progress };
            else if (AgentRunner.ExtractFinalAnswer(entry.Text) is null && AgentRunner.ExtractShellScript(entry.Text) is { } script)
                yield return new SessionHistoryBlockDto { Kind = "shellCommand", Text = script };
            else if (entry.Text.StartsWith("[terminal ", StringComparison.OrdinalIgnoreCase))
                yield return new SessionHistoryBlockDto { Kind = "terminalOutput", Text = entry.Text };
            else if (entry.Text != "[shell command]" && !string.IsNullOrWhiteSpace(entry.Text))
                yield return new SessionHistoryBlockDto { Kind = "finalAnswer", Text = entry.Text };
        }

        private static string LegacyToolKind(string text) =>
            text.StartsWith("[terminal ", StringComparison.OrdinalIgnoreCase) ? "terminalOutput" :
            Regex.IsMatch(text, @"^Tool: (?:connect_mcp|mcp_[^\s]+)(?:\s|$)") ? "mcpCall" : "genericTool";

        private static bool IsLegacyToolText(string text) =>
            text.StartsWith("Tool: ", StringComparison.Ordinal) || text.StartsWith("Tool result\n\n", StringComparison.Ordinal) ||
            text.StartsWith("[terminal ", StringComparison.OrdinalIgnoreCase);

        private static List<SessionHistoryBlockDto>? ParseSessionHistoryBlocks(JsonElement el)
        {
            if (!el.TryGetProperty("blocks", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return null;

            var blocks = new List<SessionHistoryBlockDto>();
            foreach (var block in arr.EnumerateArray())
            {
                blocks.Add(new SessionHistoryBlockDto
                {
                    Kind = block.TryGetProperty("kind", out var kind) ? kind.GetString() ?? "" : "",
                    Text = block.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "",
                    HasActivity = Read(block, "activityId") is not null || Read(block, "activityPhase") is not null,
                    SessionDiff = block.TryGetProperty("sessionDiff", out var diff)
                        ? JsonSerializer.Deserialize<SavedSessionDiff>(diff.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) : null,
                });
            }

            return blocks;
        }

        public static List<ChatMessage> HydrateTranscript(List<SessionHistoryEntryDto> entries)
        {
            var result = new List<ChatMessage>();
            bool previousWasFlat = false;
            foreach (var entry in entries)
            {
                if (entry.Role.Equals("user", StringComparison.OrdinalIgnoreCase))
                {
                    string feedback = entry.Text.Trim();
                    if (!entry.IsNormalized && Regex.IsMatch(feedback, @"^(?:TERMINAL OUTPUT:|COMMAND ERROR:)", RegexOptions.IgnoreCase))
                    {
                        var assistant = result.LastOrDefault();
                        if (assistant?.Role != ChatMessageRole.Assistant)
                        {
                            assistant = ChatMessage.Assistant();
                            result.Add(assistant);
                            previousWasFlat = true;
                        }
                        assistant.Blocks.Add(new ChatBlock(ChatBlockKind.TerminalOutput, feedback));
                        continue;
                    }
                    previousWasFlat = false;
                    result.Add(ChatMessage.User(entry.Text).WithPersistedId(entry.Id));
                    continue;
                }

                if (!entry.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase)) continue;

                // Flat legacy responses arrive as separate entries within a single turn.
                bool mergeFlat = entry.Blocks is null && previousWasFlat && result.LastOrDefault() is { Role: ChatMessageRole.Assistant };
                var message = mergeFlat ? result[^1] : ChatMessage.Assistant();
                foreach (var block in SessionHistory.AssistantBlocks(entry))
                {
                    if (BlockKindFromString(block.Kind) is not { } kind) continue;

                    // Strip stray <final_answer>…</final_answer> wrappers that
                    // the API sometimes embeds inside hydrated block text.
                    // For FinalAnswer blocks, extract the inner text; for
                    // everything else, scrub any control tags so the chat
                    // doesn't render literal XML.
                    string text = block.Text ?? string.Empty;
                    text = kind == ChatBlockKind.FinalAnswer
                        ? (AgentRunner.ExtractFinalAnswer(text) ?? AgentRunner.CleanDisplayText(text))
                        : AgentRunner.CleanDisplayText(text);

                    if (block.SessionDiff is { IsViewable: true } diff)
                        message.Blocks.Add(new ChatBlock(ChatBlockKind.SessionDiff, "", diff));
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    if (entry.Blocks is null && kind == ChatBlockKind.FinalAnswer)
                        message.Blocks.RemoveAll(item => item.Kind == ChatBlockKind.FinalAnswer);
                    if (kind == ChatBlockKind.AgentReasoning)
                    {
                        if (!ProgressMilestoneText.TrySanitizeReasoning(text, out text)) continue;
                        if (message.Blocks.Any(item => item.Kind == kind && item.Text == text)) continue;
                    }
                    message.Blocks.Add(new ChatBlock(kind, text));
                }

                if (!mergeFlat && message.Blocks.Count > 0) result.Add(message.WithPersistedId(entry.Id));
                previousWasFlat = entry.Blocks is null;
            }
            return result;
        }

        public static List<ChatMessage> PrependOlder(List<ChatMessage> older, List<ChatMessage> current)
        {
            var known = new HashSet<string>(current.Select(m => m.PersistedId).OfType<string>(), StringComparer.Ordinal);
            return older.Where(m => m.PersistedId is null || known.Add(m.PersistedId)).Concat(current).ToList();
        }

        public static bool CanApplySnapshot(int requestedGeneration, int currentGeneration, bool running) =>
            requestedGeneration == currentGeneration && !running;

        // A reopened disconnected turn can race its final persistence. Do not
        // append a second copy of live progress or replace a richer local tail
        // with an older snapshot. Once saved history covers it, use server IDs.
        public static List<ChatMessage> ReconcileLatest(List<ChatMessage> saved, List<ChatMessage> current, bool preserveLocal = true)
        {
            if (!preserveLocal) return saved;
            int localUser = current.FindLastIndex(m => m.Role == ChatMessageRole.User && m.PersistedId is null && !m.IsSteering);
            if (localUser < 0) return saved;
            int savedUser = saved.FindLastIndex(m => m.Role == ChatMessageRole.User && CleanUserText(m.Text) == CleanUserText(current[localUser].Text));
            if (savedUser < 0) return current;
            var persisted = saved.Skip(savedUser + 1).Where(m => m.Role == ChatMessageRole.Assistant)
                .SelectMany(m => m.Blocks).ToList();
            var localBlocks = current.Skip(localUser + 1).SelectMany(m => m.Blocks).ToList();
            if (localBlocks.Any(b => ChatThinkingPresentation.IsToolActivity(b.Kind)) &&
                !persisted.Any(b => b.Kind == ChatBlockKind.FinalAnswer)) return current;
            int cursor = 0;
            foreach (var block in localBlocks)
            {
                if (block.IsLocalError)
                {
                    if (!persisted.Any(b => b.Kind == ChatBlockKind.FinalAnswer)) return current;
                    continue;
                }
                // Live shell output and saved tool results intentionally have different wrappers.
                // A complete saved turn is authoritative for tool formatting.
                if (block.Kind is not (ChatBlockKind.AgentReasoning or ChatBlockKind.FinalAnswer)) continue;
                // Skills notices are live-only, not persisted milestones.
                if (block.Kind == ChatBlockKind.AgentReasoning && !ProgressMilestoneText.TrySanitize(block.Text, out _)) continue;
                string text = block.Kind == ChatBlockKind.AgentReasoning && ProgressMilestoneText.TrySanitize(block.Text, out var progress)
                    ? progress : block.Text;
                int index = persisted.FindIndex(cursor, b => b.Kind == block.Kind && b.Text == text);
                if (index < 0) return current;
                cursor = index + 1;
            }
            return saved;
        }

        private static string CleanUserText(string text) =>
            Regex.Replace(text, "@omniagent", "", RegexOptions.IgnoreCase).Trim();

        private static ChatBlockKind? BlockKindFromString(string value) =>
            value switch
            {
                "agentReasoning" => ChatBlockKind.AgentReasoning,
                "shellCommand" => ChatBlockKind.ShellCommand,
                "terminalOutput" => ChatBlockKind.TerminalOutput,
                "webCall" => ChatBlockKind.WebCall,
                "mcpCall" => ChatBlockKind.McpCall,
                "genericTool" => ChatBlockKind.GenericTool,
                "imageRendering" => ChatBlockKind.ImageRendering,
                "finalAnswer" => ChatBlockKind.FinalAnswer,
                "liveDiff" => ChatBlockKind.LiveDiff,
                _ => null
            };
    }
}
