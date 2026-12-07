import SwiftUI

/// Lives outside the transcript's scrolling viewport. New milestones replace
/// this compact preview without moving the user's reading position.
struct AgentLiveExecutionView: View {
    let blocks: [ChatBlock]
    @State private var cache = AgentTimelineCache()
    @State private var expanded = false
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        let snapshot = cache.presentation(
            from: blocks.filter {
                $0.kind != .finalAnswer && $0.kind != .sessionDiff
            }, isStreaming: true)
        let progress = snapshot.steps.last { !$0.isSkillNotice && $0.outcome?.isEmpty == false }?
            .outcome
        VStack(alignment: .leading, spacing: 6) {
            AgentCommandActivityPanel(
                activities: AgentTimelinePresentation.liveActivities(
                    from: blocks, groupedActivities: snapshot.steps.flatMap(\.activities)),
                isStreaming: true,
                usesPopover: true,
                expanded: $expanded
            )
            Text(progress.map(AgentExecutionPreview.safeText) ?? "Preparing the next step…")
                .font(.system(size: 12))
                .foregroundColor(NordTheme.secondaryText(colorScheme))
                .lineLimit(2)
                .truncationMode(.tail)
                .frame(maxWidth: .infinity, minHeight: 32, maxHeight: 32, alignment: .topLeading)
                .accessibilityLabel("Latest progress")
                .accessibilityValue(
                    progress.map(AgentExecutionPreview.safeText) ?? "Preparing the next step")
        }
        .accessibilityElement(children: .contain)
        .accessibilityIdentifier("agent-live-execution")
    }
}

/// The transcript alone scrolls; the live execution footer reserves its own space.
/// A nil block list restores the completed conversation layout.
struct AgentExecutionViewport<Transcript: View>: View {
    let blocks: [ChatBlock]?
    var executionID: String = ""
    @ViewBuilder let transcript: () -> Transcript
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        VStack(spacing: 0) {
            transcript().frame(maxWidth: .infinity, maxHeight: .infinity)
            if let blocks {
                AgentLiveExecutionView(blocks: blocks)
                    .id(executionID)
                    .frame(maxWidth: 756)
                    .padding(.horizontal, 32)
                    .padding(.top, 8)
                    .frame(maxWidth: .infinity)
                    .background(NordTheme.editorBackground(colorScheme))
            }
        }
    }
}

/// Do not infer the active turn from the last visible message: steering can
/// append a user message while an earlier assistant message still streams.
enum ChatLiveExecutionSelection {
    static func message(in messages: [ChatMessage], streamingID: String?, isRunning: Bool)
        -> ChatMessage?
    {
        guard isRunning, let streamingID else { return nil }
        return messages.first { $0.id == streamingID && $0.role == .assistant }
    }
}
