import AppKit
import SwiftUI
import XCTest
@testable import OmniKeyAI

@MainActor
final class ChatAnswerPresentationTests: XCTestCase {
    func testStoppedResponseHasAnswerAndCollapsedExpandableProgress() throws {
        var message = ChatMessage.assistant()
        message.blocks = [ChatBlock(kind: .shellCommand, text: "echo hello"),
                          ChatCancellationLifecycle.block(for: [])]
        let answer = try XCTUnwrap(ChatAssistantAnswerPresentation.answer(for: message, isStreaming: false))
        XCTAssertEqual(answer.kind, .finalAnswer)
        XCTAssertTrue(answer.text.contains("Stopped by user"))
        assertCollapsedAndExpandable(hasFinalAnswer: false)
    }

    func testPreSteerSegmentWithoutFinalAnswerGetsStableHonestFallback() throws {
        var message = ChatMessage.assistant()
        message.blocks = [ChatBlock(kind: .agentReasoning, text: "Inspected the source")]
        XCTAssertNil(ChatAssistantAnswerPresentation.answer(for: message, isStreaming: true))
        let first = try XCTUnwrap(ChatAssistantAnswerPresentation.answer(for: message, isStreaming: false))
        let second = try XCTUnwrap(ChatAssistantAnswerPresentation.answer(for: message, isStreaming: false))
        XCTAssertEqual(first.id, second.id)
        XCTAssertEqual(first.createdAt, message.blocks.last?.createdAt)
        XCTAssertTrue(first.text.contains("before a final answer"))
        XCTAssertEqual(message.blocks.count, 1, "Fallback must not mutate history")
        assertCollapsedAndExpandable(hasFinalAnswer: false)
    }

    func testActualFinalAnswerSurvivesStopAndSteer() throws {
        let final = ChatBlock(kind: .finalAnswer, text: "Actual answer")
        var message = ChatMessage.assistant()
        message.blocks = [final, ChatCancellationLifecycle.block(for: [])]
        for streaming in [false, true] {
            XCTAssertEqual(ChatAssistantAnswerPresentation.answer(for: message, isStreaming: streaming), final)
        }
        assertCollapsedAndExpandable(hasFinalAnswer: true)
        XCTAssertNil(ChatAssistantAnswerPresentation.answer(for: .assistant(), isStreaming: false))
    }

    func testTimestampDoesNotInventHistoricalSendTime() {
        let date = Date(timeIntervalSince1970: 100)
        XCTAssertEqual(ChatAssistantAnswerPresentation.timestamp(for:
            ChatBlock(kind: .finalAnswer, text: "Answer", createdAt: date)), date)
        XCTAssertNil(ChatAssistantAnswerPresentation.timestamp(for:
            ChatBlock(id: "server:historical", kind: .finalAnswer, text: "Answer")))
    }

    func testTimestampUsesHumanReadableDayAndFullTooltip() throws {
        let calendar = Calendar.current
        let now = Date()
        let yesterday = try XCTUnwrap(calendar.date(byAdding: .day, value: -1, to: now))
        XCTAssertFalse(ChatMessageTimestamp.label(for: now, now: now).isEmpty)
        XCTAssertTrue(ChatMessageTimestamp.label(for: yesterday, now: now).hasPrefix("Yesterday "))
        XCTAssertFalse(ChatMessageTimestamp.fullLabel(for: now).isEmpty)
    }

    func testPendingSteeringUserRowDoesNotFinishRunningAssistant() throws {
        let suite = "ChatStreamingReview.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let model = ChatModel(modelDefaults: defaults, authToken: { nil },
                              startTurn: { _, _ in ChatSessionRunHandle() })
        model.inputText = "Start"
        model.sendCurrentInput()
        let assistant = try XCTUnwrap(model.messages.last(where: { $0.role == .assistant }))
        model.messages.append(.user("Please adjust", steeringState: .pending))
        XCTAssertTrue(model.isStreamingMessage(assistant))
        var working = assistant
        working.blocks = [ChatBlock(kind: .shellCommand, text: "running")]
        XCTAssertNil(ChatAssistantAnswerPresentation.answer(for: working,
                      isStreaming: model.isStreamingMessage(working)))
        XCTAssertFalse(model.isStreamingMessage(model.messages.last!))
        model.cancelCurrentTurn()
        XCTAssertFalse(model.isStreamingMessage(assistant))
    }

    func testCancelledToolDoesNotClaimUserStoppedTheTurn() throws {
        var message = ChatMessage.assistant()
        message.blocks = [ChatBlock(kind: .toolCall, text: "Server cancelled tool",
                                   activityPhase: .cancelled)]
        let answer = try XCTUnwrap(ChatAssistantAnswerPresentation.answer(for: message, isStreaming: false))
        XCTAssertFalse(answer.text.contains("Stopped by user"))
    }

    private func assertCollapsedAndExpandable(hasFinalAnswer: Bool) {
        XCTAssertTrue(AgentCompletedTimelinePolicy.shouldShowDisclosure(isStreaming: false, hasFinalAnswer: hasFinalAnswer))
        XCTAssertFalse(AgentCompletedTimelinePolicy.isExpanded(isStreaming: false, hasFinalAnswer: hasFinalAnswer, completedExpanded: false))
        XCTAssertTrue(AgentCompletedTimelinePolicy.isExpanded(isStreaming: false, hasFinalAnswer: hasFinalAnswer, completedExpanded: true))
        XCTAssertFalse(AgentCompletedTimelinePolicy.expansionAfterStreamingChange(isStreaming: false, hasFinalAnswer: hasFinalAnswer, current: true))
        XCTAssertFalse(AgentCommandDisclosurePolicy.initiallyExpanded)
    }
}
