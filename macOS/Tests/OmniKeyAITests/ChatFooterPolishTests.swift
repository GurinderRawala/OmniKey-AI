import AppKit
import SwiftUI
import XCTest
@testable import OmniKeyAI

@MainActor
final class ChatFooterPolishTests: XCTestCase {
    func testCopyHoldSurvivesHoverExitAndRepeatedCopyExtendsDeadline() {
        let now = Date(timeIntervalSince1970: 100)
        var state = ChatCopyVisibility()
        XCTAssertFalse(state.isVisible(hovered: false, focused: false, at: now))
        state.didCopy(at: now)
        XCTAssertTrue(state.isVisible(hovered: false, focused: false, at: now.addingTimeInterval(2.9)))
        state.didCopy(at: now.addingTimeInterval(2))
        XCTAssertTrue(state.isVisible(hovered: false, focused: false, at: now.addingTimeInterval(4.9)))
        XCTAssertFalse(state.isVisible(hovered: false, focused: false, at: now.addingTimeInterval(5)))
        XCTAssertTrue(state.isVisible(hovered: true, focused: false, at: now.addingTimeInterval(6)))
        XCTAssertTrue(state.isVisible(hovered: false, focused: true, at: now.addingTimeInterval(6)))
    }

    func testHistoryRetainsRealTimeButNeverUsesHydrationTime() throws {
        let data = Data("""
        [{"id":"u","role":"user","text":"Hello","sentAt":"2026-12-10T05:00:00Z"},
         {"id":"a","role":"assistant","text":"Answer","blocks":[
         {"id":"f","kind":"finalAnswer","text":"Answer","createdAt":"2026-12-10T05:01:00.123Z"}]}]
        """.utf8)
        let entries = try JSONDecoder().decode([SessionHistoryEntry].self, from: data)
        let messages = ChatModel.hydrateTranscript(from: entries)
        XCTAssertNotNil(messages[0].sentAt)
        let final = try XCTUnwrap(messages[1].blocks.first)
        XCTAssertNotNil(ChatAssistantAnswerPresentation.timestamp(for: final))
        let legacy = try JSONDecoder().decode(SessionHistoryEntry.self,
            from: Data(#"{"id":"u","role":"user","text":"old","createdAt":"invalid"}"#.utf8))
        XCTAssertNil(legacy.sentAt)
        XCTAssertNil(ChatAssistantAnswerPresentation.timestamp(for:
            ChatBlock(id: "server:old", kind: .finalAnswer, text: "old")))
    }

    func testTimestampMetadataInvalidatesEquatableRows() {
        var first = ChatBlock(kind: .finalAnswer, text: "Answer")
        let second = first
        first.sentAt = Date()
        XCTAssertNotEqual(first, second)
    }

    func testUnknownTimeFooterDoesNotOccupySpaceInBothAppearances() {
        for scheme in [ColorScheme.light, .dark] {
            let host = NSHostingView(rootView: ChatMessageTimeLabel(date: nil)
                .environment(\.colorScheme, scheme))
            XCTAssertEqual(host.fittingSize.width, 0, accuracy: 0.1)
            XCTAssertEqual(host.fittingSize.height, 0, accuracy: 0.1)
        }
    }
}
