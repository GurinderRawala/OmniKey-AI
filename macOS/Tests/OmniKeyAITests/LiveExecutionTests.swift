import SwiftUI
import XCTest

@testable import OmniKeyAI

final class LiveExecutionTests: XCTestCase {
    func testRedactionPreservesActionAndNeverWraps() {
        let cases = [
            "curl --token 'private-value with spaces' https://example.com",
            "curl --access-token private-value",
            "curl -H'Authorization: Basic private-value' https://example.com",
            "curl -uuser:private-value https://example.com",
            "curl -b'session=private-value' https://example.com",
            "curl --client-secret private-value",
            "curl to\u{202E}ken=private-value",
            "curl -H \"Authorization: Bearer private-value\" https://example.com",
            "curl --data '{\"password\":\"private-value\"}' https://example.com",
            "CUSTOM_KEY='private-value' curl https://example.com",
            "curl https://user:private-value@example.com/path?key=private-value#private-value",
            "curl --password 'private-value\nmore-private-value'",
            "curl --password \"private-value",
        ]
        for input in cases {
            let result = AgentExecutionPreview.safeText(input)
            XCTAssertTrue(result.contains("curl"), result)
            XCTAssertFalse(result.contains("private-value"), result)
            XCTAssertFalse(result.contains("\n"))
            XCTAssertLessThanOrEqual(result.count, 140)
        }
        XCTAssertEqual(AgentExecutionPreview.safeText("git\nstatus\t--short"), "git status --short")
        XCTAssertTrue(
            AgentExecutionPreview.safeText(String(repeating: "argument ", count: 100)).hasSuffix(
                "…"))
    }

    func testReviewRegressionsForBasicAuthAndEscapedPasswordArguments() {
        let basic = "git -c http.extraHeader='Authorization: Basic dXNlcjpwYXNz' fetch"
        let password = "tool --password prefix" + "\\" + " private-value"
        for input in [basic, password, "tool --password 'first'private-value"] {
            let result = AgentExecutionPreview.safeText(input)
            XCTAssertFalse(result.contains("dXNlcjpwYXNz"), result)
            XCTAssertFalse(result.contains("private-value"), result)
            XCTAssertTrue(result.hasPrefix(input.hasPrefix("git") ? "git" : "tool"), result)
            let activity = AgentCommandActivity(
                id: "a", blocks: [ChatBlock(kind: .shellCommand, text: input)], status: .running)
            let preview = AgentExecutionPreview.make([activity])
            XCTAssertFalse(preview.singleLineSummary.contains("dXNlcjpwYXNz"))
            XCTAssertFalse(preview.singleLineSummary.contains("private-value"))
        }
    }

    func testShellContinuationIsRedactedAsOneArgument() {
        let input = "curl --token private-" + "\\" + "\nvalue"
        let result = AgentExecutionPreview.safeText(input)
        XCTAssertEqual(result, "curl --token [redacted]")
    }

    func testMultilineSecretCannotLeakOntoPreviewSecondLine() {
        let activity = AgentCommandActivity(
            id: "a",
            blocks: [
                ChatBlock(
                    kind: .shellCommand,
                    text:
                        "curl --password 'first-private\nsecond-private' https://example.com\necho done"
                )
            ], status: .running)
        let preview = AgentExecutionPreview.make([activity])
        XCTAssertTrue(preview.lines.first?.contains("curl") == true)
        XCTAssertFalse(preview.lines.joined().contains("private"))
    }

    func testLivePreviewDoesNotPresentFinishedWorkAsCurrent() {
        for status in [AgentActivityStatus.completed, .failed, .cancelled] {
            let activity = AgentCommandActivity(
                id: "a", blocks: [ChatBlock(kind: .shellCommand, text: "old command")],
                status: status)
            let live = AgentExecutionPreview.make([activity], activeOnly: true)
            XCTAssertEqual(live.title, "Agent")
            XCTAssertFalse(live.lines.joined().contains("old command"))
            XCTAssertEqual(
                AgentExecutionPreview.make([activity], isStreaming: false).status, status)
        }
        XCTAssertEqual(AgentExecutionPreview.make([], activeOnly: true).title, "Agent")
        for index in 0..<100 {
            let activities = (0...index).map { number in
                AgentCommandActivity(
                    id: "\(number)",
                    blocks: [ChatBlock(kind: .shellCommand, text: "echo step-\(number)")],
                    status: number == index ? .running : .completed)
            }
            XCTAssertEqual(
                AgentExecutionPreview.make(activities, activeOnly: true).lines.first,
                "echo step-\(index)")
        }
    }

    func testMilestonesDoNotFinishActiveToolsAndResultsMatchAcrossMilestones() {
        let start = ChatBlock(
            kind: .shellCommand, text: "swift test", activityId: "tool-a", activityPhase: .started)
        let progress = (0..<100).map {
            ChatBlock(kind: .agentReasoning, text: "Progress update \($0)")
        }
        var blocks = [start] + progress
        let active = AgentTimelinePresentation.liveActivities(from: blocks)
        XCTAssertEqual(active.count, 1)
        XCTAssertEqual(active.first?.status, .running)
        let legacy = AgentTimelinePresentation.liveActivities(
            from: [ChatBlock(kind: .shellCommand, text: "old command")] + progress)
        XCTAssertFalse(legacy.contains { $0.status == .running })
        blocks.append(
            ChatBlock(
                kind: .mcpCall, text: "Calling MCP tool: inspect", activityId: "tool-b",
                activityPhase: .started))
        XCTAssertEqual(
            AgentExecutionPreview.make(
                AgentTimelinePresentation.liveActivities(from: blocks), activeOnly: true
            ).additionalActive, 1)
        blocks.append(
            ChatBlock(
                kind: .terminalOutput, text: "Tests passed", activityId: "tool-a",
                activityPhase: .completed))
        let completed = AgentTimelinePresentation.liveActivities(from: blocks)
        XCTAssertEqual(completed.count, 2)
        XCTAssertEqual(completed.first?.status, .completed)
        XCTAssertEqual(AgentExecutionPreview.make(completed, activeOnly: true).title, "inspect")
    }

    func testSelectionSurvivesSteeringAndDoesNotReuseAnotherTurn() {
        let assistant = ChatMessage(id: "active", role: .assistant, text: "", blocks: [])
        let messages = [
            assistant, ChatMessage(id: "steer", role: .user, text: "Check this too", blocks: []),
        ]
        XCTAssertEqual(
            ChatLiveExecutionSelection.message(
                in: messages, streamingID: "active", isRunning: true)?.id, "active")
        XCTAssertNil(
            ChatLiveExecutionSelection.message(
                in: messages, streamingID: "active", isRunning: false))
        XCTAssertNil(
            ChatLiveExecutionSelection.message(
                in: messages, streamingID: "other-session", isRunning: true))
        XCTAssertNil(
            ChatLiveExecutionSelection.message(in: messages, streamingID: nil, isRunning: true))
        XCTAssertNil(
            ChatLiveExecutionSelection.message(in: messages, streamingID: "steer", isRunning: true))
    }

    @MainActor
    func testPinnedViewportAtNarrowWideAndResizedWidths() throws {
        let blocks =
            (0..<60).map { index in
                ChatBlock(
                    kind: .agentReasoning,
                    text:
                        "Milestone \(index): checked the implementation and verified the next step."
                )
            } + [
                ChatBlock(
                    kind: .shellCommand,
                    text: "curl --token 'private-value' https://example.com/status",
                    activityId: "running", activityPhase: .started)
            ]
        let before = ProcessInfo.processInfo.environment["EXECUTION_PREVIEW_BASELINE"] == "1"
        for scheme in [ColorScheme.light, .dark] {
            for width in [360.0, 820.0] {
                let view = AgentExecutionViewport(blocks: before ? nil : blocks) {
                    ScrollView {
                        AgentExecutionHistoryView(
                            blocks: blocks, isStreaming: true, pinsExecution: !before
                        )
                        .padding(32)
                    }
                }.background(NordTheme.editorBackground(scheme))
                    .environment(\.colorScheme, scheme)
                let host = NSHostingView(rootView: view)
                host.frame = NSRect(x: 0, y: 0, width: width, height: 440)
                host.layoutSubtreeIfNeeded()
                let scroll = try XCTUnwrap(
                    descendants(host).compactMap { $0 as? NSScrollView }.first)
                if !before { XCTAssertLessThan(scroll.frame.height, host.frame.height - 50) }
                let viewportHeight = scroll.frame.height
                scroll.contentView.scroll(to: NSPoint(x: 0, y: 700))
                scroll.reflectScrolledClipView(scroll.contentView)
                host.layoutSubtreeIfNeeded()
                XCTAssertEqual(scroll.frame.height, viewportHeight, accuracy: 1)
                host.frame.size.width = width == 360 ? 820 : 360
                host.layoutSubtreeIfNeeded()
                XCTAssertEqual(scroll.frame.height, viewportHeight, accuracy: 1)
                host.frame.size.width = width
                host.layoutSubtreeIfNeeded()
                RunLoop.main.run(until: Date().addingTimeInterval(0.05))
                scroll.contentView.scroll(to: NSPoint(x: 0, y: 700))
                scroll.reflectScrolledClipView(scroll.contentView)
                XCTAssertGreaterThan(scroll.contentView.bounds.origin.y, 0)
                if let directory = ProcessInfo.processInfo.environment[
                    "EXECUTION_PREVIEW_SNAPSHOTS"]
                {
                    try FileManager.default.createDirectory(
                        atPath: directory, withIntermediateDirectories: true)
                    let bitmap = try XCTUnwrap(
                        host.bitmapImageRepForCachingDisplay(in: host.bounds))
                    host.cacheDisplay(in: host.bounds, to: bitmap)
                    let png = try XCTUnwrap(bitmap.representation(using: .png, properties: [:]))
                    try png.write(
                        to: URL(fileURLWithPath: directory).appendingPathComponent(
                            "pinned-\(scheme)-\(Int(width)).png"))
                }
            }
        }
    }

    @MainActor
    func testCompactHeightAcrossLongNamesAndLifecycleStates() {
        for status in [AgentActivityStatus.pending, .running, .completed, .failed, .cancelled] {
            let name = String(repeating: "long_tool_name_", count: 30)
            let text =
                "Tool: \(name)\n\nInput:\n{\"query\":\"\(String(repeating: "readable argument ", count: 60))\"}"
            let activity = AgentCommandActivity(
                id: "a", blocks: [ChatBlock(kind: .mcpCall, text: text)], status: status)
            for width in [280.0, 820.0] {
                let host = NSHostingView(
                    rootView: AgentCommandActivityPanel(
                        activities: [activity], expanded: .constant(false)
                    ).frame(width: width))
                XCTAssertEqual(host.fittingSize.width, width, accuracy: 1)
                XCTAssertLessThanOrEqual(host.fittingSize.height, 36)
            }
        }
    }

    @MainActor
    func testNativeDisclosureAccessibilityAndPopoverToggle() throws {
        _ = NSApplication.shared
        let state = DisclosureState()
        let activity = AgentCommandActivity(
            id: "a", blocks: [ChatBlock(kind: .shellCommand, text: "git status --short")],
            status: .running)
        let host = NSHostingView(rootView: DisclosureHarness(state: state, activity: activity))
        let window = NSWindow(
            contentRect: NSRect(x: -10000, y: -10000, width: 600, height: 100),
            styleMask: [.borderless], backing: .buffered, defer: false)
        window.contentView = host
        window.orderBack(nil)
        defer { window.orderOut(nil) }
        host.layoutSubtreeIfNeeded()
        RunLoop.main.run(until: Date().addingTimeInterval(0.1))
        func elements(_ object: Any, depth: Int = 0) -> [any NSAccessibilityProtocol] {
            guard depth < 20, let element = object as? any NSAccessibilityProtocol else {
                return []
            }
            return [element]
                + (element.accessibilityChildren() ?? []).flatMap { elements($0, depth: depth + 1) }
        }
        guard let button = elements(host).first(where: { $0.accessibilityRole() == .button }) else {
            throw XCTSkip(
                "SwiftUI does not expose its accessibility tree in this offscreen XCTest host; VoiceOver/keyboard interaction requires an interactive app check."
            )
        }
        XCTAssertTrue(button.accessibilityLabel()?.contains("Shell script") == true)
        XCTAssertTrue(button.accessibilityLabel()?.contains("git status") == true)
        XCTAssertTrue(button.accessibilityPerformPress())
        RunLoop.main.run(until: Date().addingTimeInterval(0.1))
        XCTAssertTrue(state.expanded)
        XCTAssertTrue(button.accessibilityPerformPress())
        RunLoop.main.run(until: Date().addingTimeInterval(0.1))
        XCTAssertFalse(state.expanded)
    }

    @MainActor private final class DisclosureState: ObservableObject {
        @Published var expanded = false
    }

    private struct DisclosureHarness: View {
        @ObservedObject var state: DisclosureState
        let activity: AgentCommandActivity
        var body: some View {
            AgentCommandActivityPanel(
                activities: [activity], usesPopover: true, expanded: $state.expanded
            )
            .padding(12)
        }
    }

    @MainActor private func descendants(_ view: NSView) -> [NSView] {
        view.subviews.flatMap { [$0] + descendants($0) }
    }
}
