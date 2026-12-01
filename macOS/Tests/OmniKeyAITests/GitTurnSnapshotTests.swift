import XCTest
@testable import OmniKeyAI

final class GitTurnSnapshotTests: XCTestCase {
    private func enroll(_ tracker: TurnChangeTracker, _ paths: [String]) -> [GitTurnBaseline] {
        tracker.baseline(GitDiffRequestPayload(requestID: "start", candidatePaths: paths,
            phase: .baseline, baselineSource: .turnStart, filesystem: true)).baselines ?? []
    }
    private func files(_ diff: LiveTurnDiff) -> Set<String> {
        Set(diff.repositories.flatMap { $0.patch.components(separatedBy: "\n").filter { $0.hasPrefix("diff --git ") }
            .compactMap { $0.components(separatedBy: " b/").last } })
    }

    func testCardinalTurnExcludesOtherCheckoutAndPullAndKeepsAllNineteenFiles() throws {
        let main = try GitTestRepo()
        for i in 0..<150 { try main.write(".circleci/job-\(i).yml", "old upstream\n") }
        for i in 0..<17 { try main.write("handler/deep/file-\(i).ts", "original\n") }
        let base = try main.commitAll()
        let worktree = main.root + "-worker"
        defer { try? FileManager.default.removeItem(atPath: worktree) }
        try main.git("worktree", "add", "-b", "worker", worktree)
        let tracker = TurnChangeTracker(scopeToTools: true)
        // Would make a full-content filesystem scan miss nearly all files.
        tracker.limits.files = 2
        tracker.limits.rootBytes = 32
        let baselines = enroll(tracker, [main.root, worktree])
        XCTAssertEqual(baselines.count, 2)
        XCTAssertTrue(tracker.capture(status: "running").repositories.isEmpty)
        for i in 0..<150 { try main.write(".circleci/job-\(i).yml", "new upstream\n") }
        let upstream = try main.commitAll("upstream CI changes")
        tracker.beginTool(script: "git merge --ff-only \(upstream)", workingDirectory: worktree)
        try main.git("merge", "--ff-only", upstream, in: worktree)
        tracker.endTool()
        XCTAssertTrue(files(tracker.capture(status: "running")).isEmpty)
        tracker.beginTool(script: "python3 edit.py", workingDirectory: worktree)
        for i in 0..<19 { try Data("turn edit \(i)\n".utf8).write(to: URL(fileURLWithPath: worktree + "/handler/deep/file-\(i).ts")) }
        let expected = Set((0..<19).map { "handler/deep/file-\($0).ts" })
        XCTAssertEqual(files(tracker.capture(status: "running")), expected)
        tracker.endTool()
        // A later cwd must reuse the complete original baseline, not swallow edits.
        _ = enroll(tracker, [worktree + "/handler"])
        tracker.beginTool(script: "git add -A\ngit commit -m first", workingDirectory: worktree)
        try main.git("add", "-A", in: worktree)
        try main.git("commit", "-m", "first", in: worktree)
        tracker.endTool()
        let final = tracker.final(GitDiffRequestPayload(requestID: "end", candidatePaths: [worktree], phase: .final,
            baselines: baselines, filesystem: true))
        XCTAssertEqual(files(tracker.capture(status: "final")), expected)
        XCTAssertEqual(final.repositories.count, 1)
        XCTAssertTrue(final.coverage?.allSatisfy { $0.status == "complete" } == true)
        XCTAssertFalse(final.repositories.map(\.patch).joined().contains(".circleci") == true)
        XCTAssertNotEqual(base, upstream)
    }

    func testDirtyBaselineMultipleCommitsAndIdleExternalChanges() throws {
        let repo = try GitTestRepo()
        try repo.write("file", "base\n"); _ = try repo.commitAll()
        try repo.write("file", "pre-existing\n")
        let tracker = TurnChangeTracker(scopeToTools: true); _ = enroll(tracker, [repo.root])
        for value in ["first", "second"] {
            tracker.beginTool(script: "git add -A\ngit commit -m edit", workingDirectory: repo.root)
            try repo.write("file", value + "\n"); _ = try repo.commitAll(value)
            tracker.endTool()
        }
        let patch = tracker.capture(status: "final").repositories.map(\.patch).joined()
        XCTAssertTrue(patch.contains("-pre-existing")); XCTAssertTrue(patch.contains("+second"))
        try repo.write("unrelated", "another process after the tool\n")
        XCTAssertEqual(tracker.capture(status: "final").repositories.map(\.patch).joined(), patch)
        let next = TurnChangeTracker(scopeToTools: true); _ = enroll(next, [repo.root])
        next.beginTool(script: "true", workingDirectory: repo.root); next.endTool()
        XCTAssertTrue(next.capture(status: "final").repositories.isEmpty)
    }

    func testUpstreamHunkOnPreviouslyCommittedFileIsExcluded() throws {
        let repo = try GitTestRepo()
        let original = (0..<30).map { "line \($0)" }.joined(separator: "\n") + "\n"
        try repo.write("file", original); _ = try repo.commitAll()
        let tracker = TurnChangeTracker(scopeToTools: true); _ = enroll(tracker, [repo.root])
        tracker.beginTool(script: "git add -A\ngit commit -m local", workingDirectory: repo.root)
        let local = original.replacingOccurrences(of: "line 2\n", with: "agent edit\n")
        try repo.write("file", local); _ = try repo.commitAll("local"); tracker.endTool()
        let upstream = repo.root + "-upstream"
        defer { try? FileManager.default.removeItem(atPath: upstream) }
        try repo.git("worktree", "add", "-b", "upstream", upstream)
        try Data(local.replacingOccurrences(of: "line 25\n", with: "upstream edit\n").utf8)
            .write(to: URL(fileURLWithPath: upstream + "/file"))
        try repo.git("add", "-A", in: upstream); try repo.git("commit", "-m", "upstream", in: upstream)
        tracker.beginTool(script: "git merge --ff-only upstream", workingDirectory: repo.root)
        try repo.git("merge", "--ff-only", "upstream"); tracker.endTool()
        let patch = tracker.capture(status: "final").repositories.map(\.patch).joined()
        XCTAssertTrue(patch.contains("+agent edit"), patch)
        XCTAssertFalse(patch.contains("+upstream edit"), patch)
    }

    func testRemovedWorktreeKeepsToolCheckpoint() throws {
        let repo = try GitTestRepo(); try repo.write("file", "before\n"); _ = try repo.commitAll()
        let tracker = TurnChangeTracker(scopeToTools: true); _ = enroll(tracker, [repo.root])
        tracker.beginTool(script: "edit", workingDirectory: repo.root)
        try repo.write("file", "after\n"); tracker.endTool()
        tracker.beginTool(script: "cleanup", workingDirectory: repo.root)
        try FileManager.default.removeItem(atPath: repo.root); tracker.endTool()
        XCTAssertTrue(tracker.capture(status: "final").repositories.map(\.patch).joined().contains("+after"))
        XCTAssertEqual(tracker.capture(status: "final").coverage.first?.status, "late")
    }
}

extension GitTurnSnapshotTests {
    func testPullEditAndAmendInOneToolRetainsOnlyTurnEdits() throws {
        let repo = try GitTestRepo()
        try repo.write("ci.yml", "old CI\n"); try repo.write("source", "old source\n")
        _ = try repo.commitAll()
        let upstream = repo.root + "-upstream"
        defer { try? FileManager.default.removeItem(atPath: upstream) }
        try repo.git("worktree", "add", "-b", "upstream", upstream)
        let tracker = TurnChangeTracker(scopeToTools: true); _ = enroll(tracker, [repo.root])
        try Data("new CI\n".utf8).write(to: URL(fileURLWithPath: upstream + "/ci.yml"))
        try repo.git("add", "-A", in: upstream); try repo.git("commit", "-m", "upstream", in: upstream)
        tracker.beginTool(script: "python3 workflow.py", workingDirectory: repo.root)
        try repo.git("merge", "--ff-only", "upstream")
        try repo.write("source", "first edit\n"); _ = try repo.commitAll()
        try repo.write("source", "amended edit\n"); try repo.git("add", "-A")
        try repo.git("commit", "--amend", "--no-edit")
        XCTAssertEqual(files(tracker.capture(status: "running")), ["source"])
        tracker.endTool()
        let final = tracker.capture(status: "final")
        XCTAssertEqual(files(final), ["source"])
        XCTAssertTrue(final.repositories.map(\.patch).joined().contains("+amended edit"))
    }

    func testUntrackedDeletionSensitiveAndSubfolderScope() throws {
        let repo = try GitTestRepo()
        try repo.write("selected/deleted", "remove me\n")
        try repo.write("outside", "unrelated\n"); _ = try repo.commitAll()
        try repo.write("selected/preexisting", "preexisting untracked\n")
        let tracker = TurnChangeTracker(scopeToTools: true)
        _ = enroll(tracker, [repo.root + "/selected"])
        tracker.beginTool(script: "edit", workingDirectory: repo.root + "/selected")
        try repo.write("outside", "outside edit\n")
        try repo.write("selected/new", "new source\n")
        try repo.write("selected/.env", "PRIVATE_TEST_VALUE\n")
        try FileManager.default.removeItem(atPath: repo.root + "/selected/deleted")
        tracker.endTool()
        let result = tracker.capture(status: "final")
        XCTAssertEqual(files(result), ["new", "deleted"])
        XCTAssertFalse(result.repositories.map(\.patch).joined().contains("PRIVATE_TEST_VALUE"))
    }
}
