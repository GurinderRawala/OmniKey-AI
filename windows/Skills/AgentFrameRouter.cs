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

            string content = msg.content ?? "";

            // Steering acknowledgement: routed to its pending send by id. Its
            // content is never parsed for shell/final tags.
            if (msg.is_steering == true)
                return new(AgentFrameKind.SteeringAck, msg, Steering: SteeringAckParser.From(msg));
            if (msg.is_web_call == true) return new(AgentFrameKind.WebCall, msg, content);
            if (msg.is_image_rendering == true) return new(AgentFrameKind.ImageRendering, msg, content);
            if (msg.is_mcp_call == true) return new(AgentFrameKind.McpCall, msg, content);

            string? final = AgentRunner.ExtractFinalAnswer(content);
            if (msg.is_error && (final is not null || (!msg.is_terminal_output && msg.activity_id is null)))
                return new(AgentFrameKind.Failure, msg, AgentFailureText.Sanitize(final ?? content));
            if (final is not null) return new(AgentFrameKind.FinalAnswer, msg, final);

            string? script = AgentRunner.ExtractShellScript(content);
            if (script is not null) return new(AgentFrameKind.ShellScript, msg, script);

            string displayText = !content.TrimStart().StartsWith("[terminal ", StringComparison.OrdinalIgnoreCase) && ProgressMilestoneText.TrySanitizeReasoning(content, out string progress)
                ? $"<progress_summary>{progress}</progress_summary>"
                : AgentRunner.CleanDisplayText(content);
            string? display = !string.IsNullOrWhiteSpace(displayText) &&
                              !displayText.StartsWith("[terminal ", StringComparison.OrdinalIgnoreCase)
                ? displayText
                : null;
            return new(AgentFrameKind.AgentText, msg, content, display);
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
