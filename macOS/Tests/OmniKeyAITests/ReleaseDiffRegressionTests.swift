import XCTest
@testable import OmniKeyAI

final class ReleaseDiffRegressionTests: XCTestCase {
    private func enroll(_ tracker: TurnChangeTracker, _ paths: [String]) {
        _ = tracker.baseline(GitDiffRequestPayload(requestID: UUID().uuidString, candidatePaths: paths,
            phase: .baseline, baselineSource: .turnStart, filesystem: true))
    }
    private func snapshot(_ repo: GitTestRepo) throws -> GitTurnSnapshot {
        try GitTurnSnapshot(root: XCTUnwrap(TurnFileReader.physicalPath(repo.root)),
                            store: TurnSnapshotStore(), limits: .init(), deadline: Date().addingTimeInterval(10))
    }

    func testFallbackRootUsesCheckpointWhileAnotherRootRuns() throws {
        let a = try GitTestRepo(initialize: false), b = try GitTestRepo(initialize: false)
        try a.write("file", "before\n"); try b.write("file", "before\n")
        let tracker = TurnChangeTracker(scopeToTools: true)
        enroll(tracker, [a.root, b.root])
        tracker.beginTool(script: "edit", workingDirectory: a.root)
        try a.write("file", "owned A\n"); tracker.endTool()
        try a.write("file", "external A\n")
        tracker.beginTool(script: "edit", workingDirectory: b.root)
        try b.write("file", "owned B\n")
        for status in ["running", "final"] {
            if status == "final" { tracker.endTool() }
            let patch = tracker.capture(status: status).repositories.map(\.patch).joined()
            XCTAssertTrue(patch.contains("+owned A")); XCTAssertTrue(patch.contains("+owned B"))
            XCTAssertFalse(patch.contains("external A"))
        }
    }

    func testNestedGitUnderManifestHasOneOwnerPerFile() throws {
        let parent = try GitTestRepo(initialize: false)
        let child = parent.root + "/inner"
        try parent.write("inner/file", "before\n")
        try parent.git("init", "-q", "-b", "main", in: child)
        try parent.git("add", "-A", in: child)
        try parent.git("commit", "-qm", "base", in: child)
        let tracker = TurnChangeTracker(scopeToTools: true)
        enroll(tracker, [parent.root]); enroll(tracker, [child])
        tracker.beginTool(script: "edit", workingDirectory: child)
        try parent.write("inner/file", "after\n")
        try parent.write("inner/new", "new\n")
        tracker.endTool()
        let diff = tracker.capture(status: "final")
        XCTAssertEqual(DiffLineCounts(patches: diff.repositories.map(\.patch)).files, 2)
        XCTAssertEqual(diff.repositories.filter { $0.patch.contains("+after") }.count, 1)
        XCTAssertEqual(diff.repositories.filter { $0.patch.contains("+new") }.count, 1)
    }

    func testNestedRepositoryDirectoryDoesNotPoisonCoverage() throws {
        let repo = try GitTestRepo()
        try repo.write("file", "before\n"); _ = try repo.commitAll()
        try repo.write("inner/file", "inner\n")
        try repo.git("init", "-q", "-b", "main", in: repo.root + "/inner")
        try repo.git("add", "-A", in: repo.root + "/inner")
        try repo.git("commit", "-qm", "nested", in: repo.root + "/inner")
        let tracker = TurnChangeTracker(scopeToTools: true); enroll(tracker, [repo.root])
        tracker.beginTool(script: "edit", workingDirectory: repo.root)
        try repo.write("file", "after\n"); tracker.endTool()
        let diff = tracker.capture(status: "final")
        XCTAssertEqual(diff.coverage.first?.status, "complete")
        XCTAssertEqual(DiffLineCounts(patches: diff.repositories.map(\.patch)).files, 1)
    }

    func testRemovedPartialCheckpointStaysPartialAndRespectsBudget() throws {
        let repo = try GitTestRepo()
        try repo.write("file", "before\n"); _ = try repo.commitAll()
        let capture = try snapshot(repo)
        capture.beginTool(permitsCommit: true)
        try repo.write("file", "after\n")
        let good = capture.capture(displayRoot: repo.root, late: false, budget: 10000, checkpoint: true)
        XCTAssertFalse(good.0.isEmpty)
        let small = capture.capture(displayRoot: repo.root, late: false, budget: 1, observe: false)
        XCTAssertTrue(small.0.isEmpty); XCTAssertEqual(small.1.status, "partial")
        capture.limits.baselineSeconds = -1; capture.limits.patchSeconds = 0
        let partial = capture.capture(displayRoot: repo.root, late: false, budget: 10000, checkpoint: true)
        XCTAssertEqual(partial.1.status, "partial")
        try FileManager.default.removeItem(atPath: repo.root)
        let removed = capture.capture(displayRoot: repo.root, late: false, budget: 10000)
        XCTAssertEqual(removed.0, good.0); XCTAssertEqual(removed.1.status, "partial")
        let removedSmall = capture.capture(displayRoot: repo.root, late: false, budget: 1)
        XCTAssertTrue(removedSmall.0.isEmpty); XCTAssertEqual(removedSmall.1.status, "partial")
    }

    func testCheckoutOfExistingMergeDoesNotAttributeItsResolution() throws {
        let repo = try GitTestRepo()
        try repo.write("file", "base\n"); let base = try repo.commitAll()
        try repo.git("checkout", "-b", "upstream")
        try repo.write("file", "upstream\n"); _ = try repo.commitAll()
        try repo.git("checkout", "-b", "agent", base)
        try repo.write("file", "local\n"); let parent = try repo.commitAll()
        XCTAssertThrowsError(try repo.git("merge", "--no-edit", "upstream"))
        try repo.write("file", "resolution\n"); let merged = try repo.commitAll()
        try repo.git("checkout", "--detach", parent)
        let tracker = TurnChangeTracker(scopeToTools: true); enroll(tracker, [repo.root])
        tracker.beginTool(script: "git checkout " + merged, workingDirectory: repo.root)
        try repo.git("checkout", "--detach", merged); tracker.endTool()
        let diff = tracker.capture(status: "final")
        XCTAssertTrue(diff.repositories.isEmpty)
        XCTAssertEqual(diff.coverage.first?.status, "complete")
    }
}
