import SwiftUI
import XCTest

@testable import OmniKeyAI

final class BottomExecutionTests: XCTestCase {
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
            XCTAssertFalse(result.contains("[redacted"), result)
            XCTAssertFalse(result.contains("Sensitive content hidden"), result)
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
            XCTAssertFalse(preview.lines.joined().contains("dXNlcjpwYXNz"))
            XCTAssertFalse(preview.lines.joined().contains("private-value"))
        }
    }

    func testQuotedOptionsAndEscapedJSONBodiesAreOmitted() {
        for input in [
            "curl '-u' 'user:private-value' https://example.com",
            "curl \"--password\" 'private-value' https://example.com",
            #"curl --data "{\"password\":\"private-value\"}" https://example.com"#,
            #"curl --data '{"password":"private-value"}' https://example.com"#,
        ] {
            XCTAssertEqual(AgentExecutionPreview.safeText(input), "curl https://example.com")
            let activity = AgentCommandActivity(id: "a", blocks: [
                ChatBlock(kind: .shellCommand, text: input)
            ], status: .running)
            XCTAssertEqual(AgentExecutionPreview.make([activity]).lines, ["curl https://example.com"])
        }
    }

    func testShellContinuationIsRedactedAsOneArgument() {
        let input = "curl --token private-" + "\\" + "\nvalue"
        let result = AgentExecutionPreview.safeText(input)
        XCTAssertEqual(result, "curl")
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
                AgentTimelinePresentation.liveActivities(from: blocks)
            ).additionalActive, 1)
        blocks.append(
            ChatBlock(
                kind: .terminalOutput, text: "Tests passed", activityId: "tool-a",
                activityPhase: .completed))
        let completed = AgentTimelinePresentation.liveActivities(from: blocks)
        XCTAssertEqual(completed.count, 2)
        XCTAssertEqual(completed.first?.status, .completed)
        XCTAssertEqual(AgentExecutionPreview.make(completed).title, "inspect")
    }

    @MainActor
    func testTimelineWithManySummariesAtNarrowAndWideWidths() throws {
        let blocks = [ChatBlock(kind: .shellCommand,
            text: "curl --token 'private-value' https://example.com/status",
            activityId: "active", activityPhase: .started)] + (0..<30).map {
                ChatBlock(kind: .agentReasoning, text: "Progress update \($0): verified the next step.")
            }
        for scheme in [ColorScheme.light, .dark] {
            for width in [360.0, 820.0] {
                let view = AgentExecutionHistoryView(blocks: blocks, isStreaming: true)
                    .padding(20).frame(width: width)
                    .background(NordTheme.editorBackground(scheme))
                    .environment(\.colorScheme, scheme)
                let host = NSHostingView(rootView: view)
                host.frame = NSRect(origin: .zero, size: host.fittingSize)
                host.layoutSubtreeIfNeeded()
                XCTAssertEqual(host.frame.width, width, accuracy: 1)
                XCTAssertGreaterThan(host.frame.height, 500)
                if let directory = ProcessInfo.processInfo.environment["BOTTOM_EXECUTION_SNAPSHOTS"] {
                    try FileManager.default.createDirectory(atPath: directory, withIntermediateDirectories: true)
                    // Capture the tail, where the latest progress and existing dropdown now sit.
                    let rect = NSRect(x: 0, y: host.bounds.maxY - min(400, host.bounds.height),
                        width: width, height: min(400, host.bounds.height))
                    let bitmap = try XCTUnwrap(host.bitmapImageRepForCachingDisplay(in: rect))
                    host.cacheDisplay(in: rect, to: bitmap)
                    let png = try XCTUnwrap(bitmap.representation(using: .png, properties: [:]))
                    try png.write(to: URL(fileURLWithPath: directory).appendingPathComponent(
                        "bottom-\(scheme == .dark ? "dark" : "light")-\(Int(width)).png"))
                }
            }
        }
    }
}
