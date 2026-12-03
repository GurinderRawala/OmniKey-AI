import Foundation

/// Capture queues are serial per turn, but several sessions can run together.
/// Bound transient capture memory process-wide, without dropping queued tool
/// boundaries or moving a baseline past the tool it must precede. The recursive
/// lock permits tracker operations to call other capture operations synchronously.
/// Callers run on background capture queues, never the main/UI queue.
enum TurnCaptureWork {
    private static let lock = NSRecursiveLock()

    /// A live refresh is expendable; a baseline/final/tool boundary is not.
    /// Busy sessions retry from their next timer tick instead of piling up scans
    /// ahead of a different session's mandatory capture.
    static func tryPerform<T>(_ work: () throws -> T) rethrows -> T? {
        guard lock.try() else { return nil }
        defer { lock.unlock() }
        return try autoreleasepool(invoking: work)
    }

    static func perform<T>(_ work: () throws -> T) rethrows -> T {
        lock.lock()
        defer { lock.unlock() }
        return try autoreleasepool(invoking: work)
    }
}
