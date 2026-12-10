import AppKit
import SwiftUI
import XCTest
@testable import OmniKeyAI

@MainActor
final class ChatRemodelLayoutTests: XCTestCase {
    func testInspectorCompactsSidebarBeforeConversationIsCrowded() {
        XCTAssertTrue(ChatLayoutMetrics.usesCompactSidebar(windowWidth: 960, inspectorOpen: true))
        XCTAssertFalse(ChatLayoutMetrics.usesCompactSidebar(windowWidth: 1320, inspectorOpen: true))
        XCTAssertFalse(ChatLayoutMetrics.usesCompactSidebar(windowWidth: 960, inspectorOpen: false))
    }

    func testComposerBudgetFitsInsetConversationAtSupportedWidths() {
        for window: CGFloat in [960, 1100, 1320, 1800] {
            let column = min(ChatTheme.columnWidth,
                window - ChatLayoutMetrics.sidebarExpandedWidth - ChatTheme.canvasInset - 48)
            XCTAssertLessThanOrEqual(ComposerToolbarLayout.requiredRowWidth(width: column), column)
        }
        // Narrowest conversation alongside the changes inspector.
        let narrow = ChatLayoutMetrics.conversationMinWidth - 48
        XCTAssertLessThanOrEqual(ComposerToolbarLayout.requiredRowWidth(width: narrow), narrow)
    }

    func testLandingComposerRemainsBoundedAcrossSizesAndAppearances() throws {
        _ = NSApplication.shared
        let suite = "ChatRemodel.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let model = ChatModel(modelDefaults: defaults, authToken: { nil })
        model.inputText = String(repeating: "A long draft with readable text.\n", count: 60)
        for scheme in [ColorScheme.light, .dark] {
            for width: CGFloat in [420, 688, 1048] {
                let host = NSHostingView(rootView:
                    ChatNewChatLandingView(model: model).environment(\.colorScheme, scheme))
                host.frame = NSRect(x: 0, y: 0, width: width, height: 620)
                host.layoutSubtreeIfNeeded()
                RunLoop.main.run(until: Date().addingTimeInterval(0.08))
                host.layoutSubtreeIfNeeded()
                let editor = try XCTUnwrap(findEditor(in: host))
                let scroll = try XCTUnwrap(editor.enclosingScrollView)
                let rect = scroll.convert(scroll.bounds, to: host)
                XCTAssertGreaterThan(rect.width, 150)
                XCTAssertGreaterThanOrEqual(rect.minX, 0)
                XCTAssertLessThanOrEqual(rect.maxX, width + 1)
                XCTAssertLessThan(rect.height, 400, "Long drafts must scroll, not expand the window")
            }
        }
    }

    private func findEditor(in view: NSView) -> NSTextView? {
        if let editor = view as? NSTextView { return editor }
        return view.subviews.lazy.compactMap { self.findEditor(in: $0) }.first
    }
}
