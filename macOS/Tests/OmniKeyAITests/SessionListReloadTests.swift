import Foundation
import XCTest
@testable import OmniKeyAI

final class SessionListReloadTests: XCTestCase {
    @MainActor
    func testLateOldResponseCannotReplaceNewResponseAndEachCompletionRuns() {
        let suite = "SessionListReloadTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        defer { defaults.removePersistentDomain(forName: suite) }
        let chat = ChatModel(modelDefaults: defaults, authToken: { nil })
        let old = chat.beginSessionListRequest()
        let newest = chat.beginSessionListRequest()
        let oldDone = expectation(description: "old completion")
        let newDone = expectation(description: "new completion")
        chat.finishSessionListRequest(newest, list: [row("new")], completion: { newDone.fulfill() })
        chat.finishSessionListRequest(old, list: [row("stale")], completion: { oldDone.fulfill() })
        XCTAssertEqual(chat.sessions.map(\.id), ["new"])
        wait(for: [oldDone, newDone], timeout: 1)
    }

    @MainActor
    func testOlderResponseIsIgnoredEvenWhenNewerReloadFails() {
        let suite = "SessionListReloadTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        defer { defaults.removePersistentDomain(forName: suite) }
        let chat = ChatModel(modelDefaults: defaults, authToken: { nil })
        let initial = chat.beginSessionListRequest()
        chat.finishSessionListRequest(initial, list: [row("keep")], completion: nil)
        let old = chat.beginSessionListRequest()
        let newest = chat.beginSessionListRequest()
        chat.finishSessionListRequest(newest, list: nil, completion: nil)
        chat.finishSessionListRequest(old, list: [row("stale")], completion: nil)
        XCTAssertEqual(chat.sessions.map(\.id), ["keep"])
    }

    private func row(_ id: String) -> AgentSessionInfo {
        AgentSessionInfo(id: id, title: id, isPinned: false, platform: "macos", turns: 0,
            totalTokensUsed: 0, remainingContextTokens: 0, contextBudget: 0,
            groupName: nil, groupDescription: nil, taskInstructionId: nil,
            taskInstructionHeading: nil, lastActiveAt: "2027-01-02T00:00:00Z")
    }
}
