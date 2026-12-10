import SwiftUI

/// Chat-only surfaces. Other utility windows retain the shared Nord theme.
/// Neutral chrome keeps semantic Nord accents meaningful in the transcript.
enum ChatTheme {
    static let columnWidth: CGFloat = 820
    static let canvasRadius: CGFloat = 20
    static let composerRadius: CGFloat = 18
    static let canvasInset: CGFloat = 8

    static func sidebar(_ scheme: ColorScheme) -> Color {
        scheme == .dark ? Color(white: 0.19) : Color(white: 0.935)
    }

    static func canvas(_ scheme: ColorScheme) -> Color {
        scheme == .dark ? Color(white: 0.145) : Color(white: 0.99)
    }

    static func elevated(_ scheme: ColorScheme) -> Color {
        scheme == .dark ? Color(white: 0.185) : .white
    }

    static func subtle(_ scheme: ColorScheme) -> Color {
        scheme == .dark ? Color.white.opacity(0.055) : Color.black.opacity(0.04)
    }

    static func selection(_ scheme: ColorScheme) -> Color {
        scheme == .dark ? Color.white.opacity(0.10) : Color.black.opacity(0.065)
    }

    static func secondaryText(_ scheme: ColorScheme) -> Color {
        scheme == .dark ? Color(white: 0.68) : Color(white: 0.40)
    }
}
