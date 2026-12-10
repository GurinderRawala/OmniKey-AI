import SwiftUI

/// Unknown historical timestamps do not occupy space or invent a send time.
struct ChatMessageTimeLabel: View {
    let date: Date?
    var context: String = "Sent"
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        if let date {
            Text(ChatMessageTimestamp.label(for: date))
                .font(.system(size: 11))
                .monospacedDigit()
                .foregroundColor(ChatTheme.secondaryText(colorScheme))
                .help(ChatMessageTimestamp.fullLabel(for: date))
                .accessibilityLabel("\(context) \(ChatMessageTimestamp.fullLabel(for: date))")
        }
    }
}

/// Deadline-based visibility avoids stale delayed callbacks after repeated copies.
struct ChatCopyVisibility {
    static let holdDuration: TimeInterval = 3
    static let fadeDuration: TimeInterval = 0.2
    private(set) var visibleUntil: Date = .distantPast

    mutating func didCopy(at date: Date = Date()) {
        visibleUntil = date.addingTimeInterval(Self.holdDuration)
    }

    func isVisible(hovered: Bool, focused: Bool, at date: Date = Date()) -> Bool {
        hovered || focused || date < visibleUntil
    }
}
