using System;
using System.Text.Json;
using OmniKey.Windows.ViewModels;

namespace OmniKey.Windows.Skills
{
    internal enum AgentFrameKind
    {
        /// <summary>Skills notice: consumed. <see cref="AgentFrameAction.Display"/>
        /// is literal text to show (null = nothing to show). Never executes,
        /// never completes the turn.</summary>
        SkillNotice,
        /// <summary>Unparseable or null frame: skip it and keep listening.</summary>
        Ignored,
        WebCall,
        ImageRendering,
        McpCall,
        /// <summary>Run <see cref="AgentFrameAction.Text"/> as a shell script.</summary>
        ShellScript,
        /// <summary>Complete the turn with <see cref="AgentFrameAction.Text"/>.</summary>
        FinalAnswer,
        /// <summary>End the turn with the sanitized error in <see cref="AgentFrameAction.Text"/>.</summary>
        Failure,
        /// <summary>Intermediate agent text.</summary>
        AgentText,
        ToolOutput,
        /// <summary>Steering acknowledgement in
        /// <see cref="AgentFrameAction.Steering"/>. Never executes or ends
        /// the turn.</summary>
        SteeringAck,
    }

    /// <param name="Display">Text to append to the live timeline first (null = nothing).</param>
    internal readonly record struct AgentFrameAction(
        AgentFrameKind Kind,
        AgentRunner.AgentMessage? Message = null,
        string Text = "",
        string? Display = null,
        SteeringAck? Steering = null);

    /// <summary>
    /// Routes Agent Chat frames. Skills notices are consumed before decoding
    /// command and completion frames so their content is displayed as a notice.
    /// </summary>
    internal static class AgentFrameRouter
    {
        public static AgentFrameAction ForChat(string raw, SkillStatusTracker tracker)
        {
            if (SkillNoticeInterceptor.TryIntercept(raw, tracker, out var notice))
                return new(AgentFrameKind.SkillNotice, Display: notice);

            var msg = Decode(raw);
            if (msg is null) return new(AgentFrameKind.Ignored);

            if (msg.internal_instruction == true) return new(AgentFrameKind.Ignored, msg);
            string content = msg.content ?? "";

            // Steering acknowledgement: routed to its pending send by id. Its
            // content is never parsed for shell/final tags.
            if (msg.is_steering == true)
                return new(AgentFrameKind.SteeringAck, msg, Steering: SteeringAckParser.From(msg));
            if (msg.is_web_call == true) return new(AgentFrameKind.WebCall, msg, content);
            if (msg.is_image_rendering == true) return new(AgentFrameKind.ImageRendering, msg, content);
            if (msg.is_mcp_call == true) return new(AgentFrameKind.McpCall, msg, content);

            if (msg.sender is not (null or "agent")) return new(AgentFrameKind.Ignored, msg);

            bool toolOutput = msg.is_terminal_output || msg.activity_phase is "completed" or "failed";
            if (toolOutput) return new(AgentFrameKind.ToolOutput, msg, content.Trim());

            string? final = AgentRunner.ExtractFinalAnswer(content);
            if (msg.is_error && msg.activity_id is null && msg.activity_phase is null)
                return new(AgentFrameKind.Failure, msg, AgentFailureText.Sanitize(final ?? content));

            if (msg.activity_id is null && msg.activity_phase is null && ProgressMilestoneText.IsProgressOnly(content))
                return ProgressMilestoneText.TrySanitize(content, out var tagged)
                    ? new(AgentFrameKind.AgentText, msg, content, $"<progress_summary>{tagged}</progress_summary>")
                    : new(AgentFrameKind.Ignored, msg);

            if (final is not null && msg.activity_id is null && msg.activity_phase is null)
                return new(AgentFrameKind.FinalAnswer, msg, final);

            string? script = msg.is_error ? null : AgentRunner.ExtractShellScript(content);
            if (script is not null) return new(AgentFrameKind.ShellScript, msg, script,
                ProgressMilestoneText.TrySanitize(content, out var shellProgress) ? $"<progress_summary>{shellProgress}</progress_summary>" : null);

            if (msg.is_error || msg.activity_id is not null || msg.activity_phase is not null)
                return new(AgentFrameKind.ToolOutput, msg, content.Trim());

            // Old daemons also send plain public summaries without a sender.
            // Only the unflagged agent frame is the public-progress channel.
            if (!ProgressMilestoneText.TrySanitizeReasoning(content, out string progress))
                return new(AgentFrameKind.Ignored, msg);
            return new(AgentFrameKind.AgentText, msg, content, $"<progress_summary>{progress}</progress_summary>");
        }

        private static AgentRunner.AgentMessage? Decode(string raw)
        {
            try
            {
                return JsonSerializer.Deserialize<AgentRunner.AgentMessage>(raw, AgentRunner.JsonOptions);
            }
            catch
            {
                // Not parseable – skip this frame and keep listening,
                // matching macOS behaviour (receiveNext() on decode failure).
                return null;
            }
        }
    }
}
