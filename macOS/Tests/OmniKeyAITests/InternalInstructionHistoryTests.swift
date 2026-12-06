import XCTest
@testable import OmniKeyAI

final class InternalInstructionHistoryTests: XCTestCase {
    func testRecoveryInstructionsHiddenInLegacyAndBlockHistory() throws {
        for structured in [false, true] {
            let entries: [[String: Any]] = [
                ["id": "u", "role": "user", "text": "Continue"],
                ["id": "timeout", "role": "user", "text": "A command timed out. Its execution outcome may be incomplete. Inspect current state."],
                ["id": "checkpoint", "role": "user", "text": "Agent progress checkpoint: Review evidence."],
                ["id": "a", "role": "assistant", "text": "Finished", "blocks": structured ? [["id": "f", "kind": "finalAnswer", "text": "Finished"]] : []]
            ]
            let data = try JSONSerialization.data(withJSONObject: entries)
            let history = try JSONDecoder().decode([SessionHistoryEntry].self, from: data)
            let messages = ChatModel.hydrateTranscript(from: history)
            XCTAssertEqual(messages.filter { $0.role == .user }.map(\.text), ["Continue"])
            XCTAssertEqual(messages.filter { $0.role == .assistant }.count, 1)
        }
    }
}
