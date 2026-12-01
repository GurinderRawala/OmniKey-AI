import XCTest
import Darwin
@testable import OmniKeyAI

final class ProcessResourceTests: XCTestCase {
    private func descriptors() -> Int {
        (0..<1024).filter { fcntl(Int32($0), F_GETFD) != -1 }.count
    }

    func testGitCapturesReleaseDescriptorsInsideOneAutoreleasePool() throws {
        let repo = try GitTestRepo()
        let runner = try XCTUnwrap(GitCommandRunner())
        try autoreleasepool {
            _ = try runner.run(["rev-parse", "--git-dir"], in: repo.root, maxStdout: 1024, deadline: Date().addingTimeInterval(5))
            let before = descriptors()
            for _ in 0..<24 {
                _ = try runner.run(["rev-parse", "--git-dir"], in: repo.root, maxStdout: 1024, deadline: Date().addingTimeInterval(5))
            }
            XCTAssertLessThanOrEqual(descriptors(), before + 4, "Repeated live captures must not retain pipes until the outer dispatch pool drains")
        }
    }
}

extension ProcessResourceTests {
    private final class Registration: @unchecked Sendable {
        private let lock = NSLock()
        private var values: [Bool] = []
        func record(_ present: Bool) { lock.withLock { values.append(present) } }
        var history: [Bool] { lock.withLock { values } }
    }

    func testPipeExhaustionBecomesCommandErrorAndClearsRegistration() {
        let registration = Registration()
        let result = runShellCommandWithStatus("echo must-not-run", processRegistrar: { registration.record($0 != nil) },
            makePipe: { throw NSError(domain: NSPOSIXErrorDomain, code: Int(EMFILE)) })
        XCTAssertEqual(result.status, -1)
        XCTAssertTrue(result.output.contains("COMMAND ERROR: Could not run shell command"))
        XCTAssertEqual(registration.history, [true, false])
    }

    func testMissingShellBecomesCommandErrorAndClearsRegistration() {
        let registration = Registration()
        let result = runShellCommandWithStatus("echo must-not-run", processRegistrar: { registration.record($0 != nil) },
            shellPathOverride: "/nonexistent-omnikey-test-shell")
        XCTAssertEqual(result.status, -1)
        XCTAssertTrue(result.output.contains("COMMAND ERROR"))
        XCTAssertEqual(registration.history, [true, false])
    }

    func testShellInvocationsReleaseDescriptorsAndDrainLargeOutput() {
        autoreleasepool {
            let before = descriptors()
            for _ in 0..<24 {
                let result = runShellCommandWithStatus("printf ok", processRegistrar: { _ in }, shellPathOverride: "/bin/sh")
                XCTAssertEqual(result.status, 0)
                XCTAssertEqual(result.output, "ok")
            }
            XCTAssertLessThanOrEqual(descriptors(), before + 4)
            let large = runShellCommandWithStatus("head -c 131072 /dev/zero | tr '\\000' x", processRegistrar: { _ in }, shellPathOverride: "/bin/sh")
            XCTAssertEqual(large.status, 0)
            XCTAssertEqual(large.output.utf8.count, 131072)
        }
    }
}
