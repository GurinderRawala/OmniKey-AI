import XCTest
@testable import OmniKeyAI

final class LiveMergeRecoveryTests: XCTestCase {
    func testManualMergeExcludesSevenHundredUpstreamFilesInLiveAndFinal() throws {
        let repo = try GitTestRepo()
        try repo.write("local.txt", "before\n")
        for i in 0..<700 { try repo.write("upstream/file-\(i).txt", "before\n") }
        let base = try repo.commitAll()
        try repo.git("checkout", "-b", "upstream")
        for i in 0..<700 { try repo.write("upstream/file-\(i).txt", "upstream change\n") }
        _ = try repo.commitAll("upstream")
        try repo.git("checkout", "-b", "agent", base)
        let tracker = TurnChangeTracker(scopeToTools: true)
        let baselines = tracker.baseline(GitDiffRequestPayload(requestID: "start", candidatePaths: [repo.root], phase: .baseline, baselineSource: .turnStart, filesystem: true)).baselines ?? []
        tracker.beginTool(script: "edit", workingDirectory: repo.root)
        try repo.write("local.txt", "agent edit\n")
        _ = try repo.commitAll("agent")
        tracker.endTool()
        let before = tracker.capture(status: "running")
        XCTAssertEqual(DiffLineCounts(patches: before.repositories.map(\.patch)).files, 1)
        tracker.beginTool(script: "git merge upstream", workingDirectory: repo.root)
        try repo.git("merge", "--no-commit", "upstream")
        let pending = tracker.capture(status: "running")
        XCTAssertEqual(DiffLineCounts(patches: pending.repositories.map(\.patch)).files, 1)
        _ = try repo.commitAll("resolve merge")
        let live = tracker.capture(status: "running")
        XCTAssertEqual(DiffLineCounts(patches: live.repositories.map(\.patch)).files, 1, "Only the agent edit should be present")
        XCTAssertEqual(live.coverage.first?.status, "complete")
        tracker.endTool()
        let final = tracker.final(GitDiffRequestPayload(requestID: "end", candidatePaths: [repo.root], phase: .final, baselines: baselines, filesystem: true))
        XCTAssertEqual(DiffLineCounts(patches: (final.repositories ?? []).map(\.patch)).files, 1)
        XCTAssertEqual(final.coverage?.first?.status, "complete")
    }
}

extension LiveMergeRecoveryTests {
    func testTimeoutRetainsLastGoodLiveAndCheckpointThenRecoversToEmpty() throws {
        let repo = try GitTestRepo()
        try repo.write("file", "before\n"); _ = try repo.commitAll()
        let store = TurnSnapshotStore()
        defer { store.removeAll() }
        let snapshot = try GitTurnSnapshot(root: try XCTUnwrap(TurnFileReader.physicalPath(repo.root)), store: store, limits: .init(), deadline: Date().addingTimeInterval(10))
        snapshot.beginTool(permitsCommit: true)
        try repo.write("file", "after\n")
        let good = snapshot.capture(displayRoot: repo.root, late: false, budget: 100_000)
        XCTAssertTrue(good.0.contains("+after"))
        snapshot.limits.baselineSeconds = -1
        snapshot.limits.patchSeconds = 0
        let failed = snapshot.capture(displayRoot: repo.root, late: false, budget: 100_000, checkpoint: true)
        XCTAssertEqual(failed.0, good.0)
        XCTAssertEqual(failed.1.status, "partial")
        XCTAssertTrue(failed.1.reason.contains("Last complete snapshot"))
        let final = snapshot.capture(displayRoot: repo.root, late: false, budget: 100_000, observe: false)
        XCTAssertEqual(final.0, good.0)
        XCTAssertEqual(final.1.status, "partial")
        snapshot.limits = .init()
        try repo.write("file", "before\n")
        let recovered = snapshot.capture(displayRoot: repo.root, late: false, budget: 100_000, checkpoint: true)
        XCTAssertEqual(recovered.0, "")
        XCTAssertEqual(recovered.1.status, "complete")
    }

    func testMergeResolutionIsKeptAndIncomingHunksAreExcluded() throws {
        let repo = try GitTestRepo()
        try repo.write("file", "base\n")
        let base = try repo.commitAll()
        try repo.git("checkout", "-b", "upstream")
        try repo.write("file", "upstream\n")
        _ = try repo.commitAll()
        try repo.git("checkout", "-b", "agent", base)
        let tracker = TurnChangeTracker(scopeToTools: true)
        let baselines = tracker.baseline(GitDiffRequestPayload(requestID: "start", candidatePaths: [repo.root], phase: .baseline, baselineSource: .turnStart, filesystem: true)).baselines ?? []
        tracker.beginTool(script: "edit", workingDirectory: repo.root)
        try repo.write("file", "local\n"); _ = try repo.commitAll()
        XCTAssertThrowsError(try repo.git("merge", "--no-edit", "upstream"))
        try repo.write("file", "resolved\n"); _ = try repo.commitAll("resolve")
        tracker.endTool()
        let final = tracker.final(GitDiffRequestPayload(requestID: "end", candidatePaths: [repo.root], phase: .final, baselines: baselines, filesystem: true))
        let patch = (final.repositories ?? []).map(\.patch).joined()
        XCTAssertTrue(patch.contains("-upstream"), patch)
        XCTAssertTrue(patch.contains("+resolved"), patch)
        XCTAssertEqual(final.coverage?.first?.status, "complete")
    }

    func testAbortedMergeDoesNotRebaseTurnBaseline() throws {
        let repo = try GitTestRepo()
        try repo.write("local", "before\n"); try repo.write("remote", "before\n")
        let base = try repo.commitAll()
        try repo.git("checkout", "-b", "upstream")
        try repo.write("remote", "incoming\n"); _ = try repo.commitAll()
        try repo.git("checkout", "-b", "agent", base)
        let tracker = TurnChangeTracker(scopeToTools: true)
        _ = tracker.baseline(GitDiffRequestPayload(requestID: "start", candidatePaths: [repo.root], phase: .baseline, baselineSource: .turnStart, filesystem: true))
        tracker.beginTool(script: "edit and merge", workingDirectory: repo.root)
        try repo.write("local", "edit\n"); _ = try repo.commitAll()
        try repo.git("merge", "--no-commit", "upstream")
        XCTAssertEqual(DiffLineCounts(patches: tracker.capture(status: "running").repositories.map(\.patch)).files, 1)
        try repo.git("merge", "--abort")
        tracker.endTool()
        let diff = tracker.capture(status: "final")
        XCTAssertEqual(DiffLineCounts(patches: diff.repositories.map(\.patch)).files, 1)
        XCTAssertFalse(diff.repositories.map(\.patch).joined().contains("remote"))
    }
}
