import SwiftUI
import XCTest

@testable import OmniKeyAI

final class ExecutionPreviewTests: XCTestCase {
  private func activity(
    _ id: String, _ text: String, _ status: AgentActivityStatus = .running,
    kind: ChatBlockKind = .shellCommand
  ) -> AgentCommandActivity {
    AgentCommandActivity(id: id, blocks: [ChatBlock(kind: kind, text: text)], status: status)
  }

  func testMultilineScriptPreviewIsBoundedAndSkipsSetup() {
    let result = AgentExecutionPreview.make([
      activity(
        "a",
        "#!/bin/bash\nset -euo pipefail\ncd /Projects/Repo\n"
          + String(repeating: "long argument ", count: 30) + "\necho third")
    ])
    XCTAssertEqual(result.lines.count, 1)
    XCTAssertEqual(result.lines[0], "cd /Projects/Repo")
    let long = AgentExecutionPreview.safeText(String(repeating: "long argument ", count: 30))
    XCTAssertEqual(long.count, 140)
    XCTAssertTrue(long.hasSuffix("…"))
    XCTAssertFalse(result.lines.joined().contains("third"))
  }

  func testConcurrentSelectionAndRapidTerminalUpdatesNeverShowStaleActiveState() {
    for _ in 0..<100 {
      let first = activity("first", "swift test", .running)
      let second = activity("second", "pnpm test", .running)
      let queued = activity("queued", "git status", .pending)
      let result = AgentExecutionPreview.make([queued, first, second])
      XCTAssertEqual(result.lines, ["swift test"])
      XCTAssertEqual(result.additionalActive, 2)
      let next = AgentExecutionPreview.make([activity("first", "swift test", .completed), second])
      XCTAssertEqual(next.lines, ["pnpm test"])
      let stopped = AgentExecutionPreview.make([first, second], isStreaming: false)
      XCTAssertEqual(stopped.status, .cancelled)
      XCTAssertEqual(stopped.additionalActive, 0)
    }
    for status in [AgentActivityStatus.pending, .completed, .failed, .cancelled] {
      XCTAssertEqual(
        AgentExecutionPreview.make([activity("a", "swift test", status)]).status, status)
    }
    XCTAssertEqual(AgentExecutionPreview.make([]).lines, ["No executions yet"])
  }

  func testToolArgumentsAreAllowlistedAndNeverTakenFromResults() {
    let text =
      "Tool: mcp_github__list_pull_requests\n\nInput:\n{\"repository\":\"owner/repo\",\"state\":\"open\",\"headers\":{\"Authorization\":\"private-value\"},\"internal\":\"private-data\"}"
    let preview = AgentExecutionPreview.make([activity("a", text, kind: .mcpCall)])
    XCTAssertEqual(preview.title, "github › list pull requests")
    XCTAssertEqual(preview.lines, ["repository: owner/repo", "state: open"])
    XCTAssertEqual(
      AgentExecutionPreview.make([
        activity("a", "Calling MCP tool: mcp_github__list_repos", kind: .mcpCall)
      ]).lines, ["No input preview available"])
    XCTAssertEqual(
      AgentExecutionPreview.make([
        activity("a", "Tool: inspect\n\nprivate result", .completed, kind: .toolCall)
      ]).lines, ["No input preview available"])
  }

  func testSensitiveCommandsAndArgumentsAreNotExposed() {
    for text in [
      "export SESSION=private-value", "curl -H 'Authorization: Bearer private-value'",
      "tool --password private-value", "token=private-value", "<thinking>private-value</thinking>",
      "api_key=private-value", "curl --cookie session=private-value",
      "tool --credential private-value",
    ] {
      let preview = AgentExecutionPreview.safeText(text)
      XCTAssertFalse(preview.contains("private-value"))
      XCTAssertFalse(preview.contains("hidden"))
      XCTAssertFalse(preview.contains("redacted"))
    }
    XCTAssertEqual(
      AgentExecutionPreview.safeText("https://user:pass@example.com/path?q=private-value#private"),
      "https://example.com/path")
    XCTAssertFalse(AgentExecutionPreview.safeText("echo\u{202E}hello").contains("\u{202E}"))
  }

  @MainActor
  func testCompactPanelLayouts() throws {
    let fixtures: [[AgentCommandActivity]] = [
      [
        AgentCommandActivity(
          id: "script",
          blocks: [
            ChatBlock(
              kind: .shellCommand,
              text:
                "#!/usr/bin/env bash\nset -euo pipefail\ncd /Projects/OmniKey-AI\npnpm --filter omnikey-ai-api test -- --runInBand"
            )
          ], status: .running)
      ],
      [
        AgentCommandActivity(
          id: "tool",
          blocks: [
            ChatBlock(
              kind: .mcpCall,
              text:
                "Tool: mcp_github__list_pull_requests\n\nInput:\n{\"repository\":\"GurinderRawala/OmniKey-AI\",\"state\":\"open\"}"
            )
          ], status: .running)
      ],
      [
        AgentCommandActivity(
          id: "done",
          blocks: [
            ChatBlock(kind: .shellCommand, text: "swift test --filter ExecutionPreviewTests")
          ], status: .completed)
      ],
    ]
    for scheme in [ColorScheme.light, .dark] {
      for width in [280.0, 720.0] {
        let view = VStack(alignment: .leading, spacing: 16) {
          ForEach(fixtures.indices, id: \.self) { index in
            AgentCommandActivityPanel(activities: fixtures[index], expanded: .constant(false))
          }
        }.padding(16).frame(width: width).background(Color(nsColor: .windowBackgroundColor))
          .environment(\.colorScheme, scheme)
        let host = NSHostingView(rootView: view)
        let size = host.fittingSize
        host.frame = NSRect(origin: .zero, size: size)
        host.layoutSubtreeIfNeeded()
        XCTAssertEqual(size.width, width, accuracy: 1)
        XCTAssertGreaterThan(size.height, 0)
        XCTAssertLessThan(size.height, 180)
        if let directory = ProcessInfo.processInfo.environment["EXECUTION_PREVIEW_SNAPSHOTS"] {
          try FileManager.default.createDirectory(
            atPath: directory, withIntermediateDirectories: true)
          let bitmap = try XCTUnwrap(host.bitmapImageRepForCachingDisplay(in: host.bounds))
          host.cacheDisplay(in: host.bounds, to: bitmap)
          let png = try XCTUnwrap(bitmap.representation(using: .png, properties: [:]))
          try png.write(
            to: URL(fileURLWithPath: directory).appendingPathComponent(
              "execution-\(scheme == .dark ? "dark" : "light")-\(Int(width)).png"))
        }
      }
    }
  }
}
