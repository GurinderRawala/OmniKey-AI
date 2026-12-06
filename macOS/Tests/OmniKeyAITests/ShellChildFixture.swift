import Foundation
import Darwin

/// An owned shell and child with inherited stdout. Killing just the shell must
/// not satisfy the cleanup tests. The trap reaps the child to avoid zombie PIDs.
final class ShellChildFixture {
    let process = Process()
    private let pipe = Pipe()
    private let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    private(set) var childPID: pid_t = 0
    private var cleanedUp = false

    init() throws {
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        let pidFile = root.appendingPathComponent("child.pid")
        process.executableURL = URL(fileURLWithPath: "/bin/bash")
        process.arguments = ["-c", "trap 'wait; exit 143' TERM; /bin/sleep 30 & child=$!; printf '%s' \"$child\" > \"$OMNIKEY_TEST_CHILD_PID_FILE\"; wait \"$child\""]
        var environment = ProcessInfo.processInfo.environment
        environment["OMNIKEY_TEST_CHILD_PID_FILE"] = pidFile.path
        process.environment = environment
        process.standardOutput = pipe
        process.standardError = pipe
        do {
            try process.run()
            try pipe.fileHandleForWriting.close()
            let deadline = Date().addingTimeInterval(2)
            while Date() < deadline {
                if let text = try? String(contentsOf: pidFile, encoding: .utf8), let pid = pid_t(text), pid > 0 {
                    childPID = pid
                    return
                }
                Thread.sleep(forTimeInterval: 0.01)
            }
            throw NSError(domain: "ShellChildFixture", code: 1)
        } catch {
            cleanup()
            throw error
        }
    }

    func waitForExit(timeout: TimeInterval = 2) -> Bool {
        let deadline = Date().addingTimeInterval(timeout)
        while Date() < deadline {
            if !process.isRunning && kill(childPID, 0) == -1 && errno == ESRCH { return true }
            Thread.sleep(forTimeInterval: 0.01)
        }
        return false
    }

    func cleanup() {
        guard !cleanedUp else { return }
        cleanedUp = true
        if childPID > 0, kill(childPID, 0) == 0 { kill(childPID, SIGKILL) }
        if process.isRunning {
            let pid = process.processIdentifier
            if getpgid(pid) == pid { kill(-pid, SIGKILL) }
            else { kill(pid, SIGKILL) }
        }
        try? pipe.fileHandleForReading.close()
        try? pipe.fileHandleForWriting.close()
        try? FileManager.default.removeItem(at: root)
    }

    deinit { cleanup() }
}
