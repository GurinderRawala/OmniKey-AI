import Darwin
import XCTest
@testable import OmniKeyAI

final class TurnCaptureMemoryTests: XCTestCase {
    private func folder(files: Int) throws -> URL {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("turn-memory-\(UUID())").resolvingSymlinksInPath()
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        addTeardownBlock { try? FileManager.default.removeItem(at: root) }
        for index in 0..<files {
            try autoreleasepool {
                try Data("original \(index)\n".utf8).write(to: root.appendingPathComponent(name(index)))
            }
        }
        return root.resolvingSymlinksInPath()
    }

    private func name(_ index: Int) -> String { String(format: "file-%05d.txt", index) }
    private func tracker(_ root: URL) -> TurnChangeTracker {
        let tracker = TurnChangeTracker(gitBacked: false)
        // CI speed must not decide whether this memory/coverage test passes.
        tracker.limits.seconds = 30
        tracker.limits.baselineSeconds = 30
        tracker.limits.patchSeconds = 30
        _ = tracker.baseline(GitDiffRequestPayload(requestID: "start", candidatePaths: [root.path], phase: .baseline, baselineSource: .turnStart, filesystem: true))
        return tracker
    }

    func testWideFolderKeepsChangesAcrossEveryBatchInLiveAndFinalDiffs() throws {
        let root = try folder(files: 4096)
        let capture = tracker(root)
        capture.beginTool()
        // More changes than the enumeration batch size: do not truncate the diff
        // to the first batch, or miss files at the end of a large directory.
        for index in 3796..<4096 {
            try Data("changed \(index)\n".utf8).write(to: root.appendingPathComponent(name(index)))
        }
        try FileManager.default.removeItem(at: root.appendingPathComponent(name(0)))
        try FileManager.default.createDirectory(at: root.appendingPathComponent("new-subfolder"), withIntermediateDirectories: false)
        try Data("added\n".utf8).write(to: root.appendingPathComponent("new-subfolder/last.txt"))
        let live = capture.capture(status: "running")
        capture.endTool()
        let final = capture.capture(status: "final")
        for result in [live, final] {
            XCTAssertEqual(result.coverage.first?.status, "complete")
            let patch = result.repositories.map(\.patch).joined()
            XCTAssertEqual(patch.components(separatedBy: "diff --git ").count - 1, 302)
            for index in 3796..<4096 { XCTAssertTrue(patch.contains("+changed \(index)\n"), "Missing file \(index)") }
            XCTAssertTrue(patch.contains("-original 0\n"))
            XCTAssertTrue(patch.contains("+added\n"))
        }
        XCTAssertEqual(live.repositories, final.repositories)
        XCTAssertEqual(capture.peakDirectoryBatchEntries, TurnChangeTracker.directoryBatchSize)
    }

    func testEntryCapAtBatchBoundaryNeverClaimsCompleteCoverage() throws {
        let root = try folder(files: TurnChangeTracker.directoryBatchSize + 1)
        let capture = TurnChangeTracker(gitBacked: false)
        capture.limits.files = TurnChangeTracker.directoryBatchSize
        _ = capture.baseline(GitDiffRequestPayload(requestID: "start", candidatePaths: [root.path], phase: .baseline, baselineSource: .turnStart, filesystem: true))
        let result = capture.capture(status: "final")
        XCTAssertEqual(result.coverage.first?.status, "partial")
        XCTAssertTrue(result.coverage.first?.reason.contains("entry limit") == true)
        XCTAssertTrue(result.repositories.isEmpty)
    }

    func testEntryCapWithQueuedSubdirectoryReportsPartial() throws {
        let root = try folder(files: 0)
        try FileManager.default.createDirectory(at: root.appendingPathComponent("child"), withIntermediateDirectories: false)
        try Data("source\n".utf8).write(to: root.appendingPathComponent("child/file.txt"))
        let capture = TurnChangeTracker(gitBacked: false)
        capture.limits.files = 1
        _ = capture.baseline(GitDiffRequestPayload(requestID: "start", candidatePaths: [root.path], phase: .baseline, baselineSource: .turnStart, filesystem: true))
        XCTAssertEqual(capture.capture(status: "final").coverage.first?.status, "partial")
    }

    private func footprint() throws -> UInt64 {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout.size(ofValue: info) / MemoryLayout<integer_t>.size)
        let status = withUnsafeMutablePointer(to: &info) { pointer in
            pointer.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        XCTAssertEqual(status, KERN_SUCCESS)
        return info.phys_footprint
    }

    func testRepeatedLargeScansBoundFootprintInsideLongLivedAutoreleasePool() throws {
        let root = try folder(files: 2048)
        let capture = tracker(root)
        // Deliberately prevent an ambient pool from hiding temporary retention.
        // Warm up framework caches before measuring repeated steady-state scans.
        try autoreleasepool {
            for _ in 0..<3 { _ = capture.capture(status: "running") }
            let initial = try footprint()
            var peak = initial
            for iteration in 0..<24 {
                let result = capture.capture(status: "running")
                XCTAssertEqual(result.coverage.first?.status, "complete")
                XCTAssertTrue(result.repositories.isEmpty)
                peak = max(peak, try footprint())
                // Fail early instead of exhausting the developer's/CI machine.
                guard peak - initial < 64 * 1_048_576 else {
                    XCTFail("Capture footprint grew \((peak - initial) / 1_048_576) MiB after \(iteration + 1) scans")
                    return
                }
            }
            print("Turn capture memory regression: peak growth \((peak - initial) / 1_048_576) MiB across 24 scans of 2048 files")
        }
        XCTAssertLessThanOrEqual(capture.peakDirectoryBatchEntries, 256)
        XCTAssertLessThanOrEqual(capture.store.inlineUsed, capture.limits.store.inlineBytes)
    }

    func testDirectoryEnumerationDoesNotFollowReplacedAncestorSymlink() throws {
        let root = try folder(files: 0), outside = try folder(files: 1)
        try FileManager.default.createDirectory(at: root.appendingPathComponent("child"), withIntermediateDirectories: false)
        let reader = try TurnFileReader(root: XCTUnwrap(TurnFileReader.physicalPath(root.path)))
        try FileManager.default.removeItem(at: root.appendingPathComponent("child"))
        try FileManager.default.createSymbolicLink(at: root.appendingPathComponent("child"), withDestinationURL: outside)
        XCTAssertThrowsError(try reader.directory("child"))
    }

    func testLiveCaptureBacksOffButMandatoryCaptureWaitsForPermit() {
        let entered = DispatchSemaphore(value: 0), release = DispatchSemaphore(value: 0)
        let completed = expectation(description: "capture completed")
        DispatchQueue.global().async {
            TurnCaptureWork.perform {
                entered.signal()
                _ = release.wait(timeout: .now() + 5)
            }
            completed.fulfill()
        }
        XCTAssertEqual(entered.wait(timeout: .now() + 5), .success)
        XCTAssertNil(TurnCaptureWork.tryPerform { "live must defer" })
        release.signal()
        // Mandatory capture returns its result, never silently drops the work.
        XCTAssertEqual(TurnCaptureWork.perform { "final captured" }, "final captured")
        // Nested operations (e.g. checkpoint from a tool) must not deadlock.
        XCTAssertEqual(TurnCaptureWork.perform { TurnCaptureWork.perform { 42 } }, 42)
        wait(for: [completed], timeout: 5)
    }

    func testConcurrentStoresSpillInsteadOfMultiplyingInlineMemory() throws {
        var limits = TurnSnapshotStore.Limits()
        limits.inlineFileBytes = 1_048_576
        let stores = (0..<6).map { _ in TurnSnapshotStore(limits: limits) }
        defer { stores.forEach { $0.removeAll() } }
        var blobs: [[TurnSnapshotStore.Blob]] = []
        for store in stores {
            var saved: [TurnSnapshotStore.Blob] = []
            for index in 0..<16 {
                let data = Data(repeating: UInt8(index), count: 1_048_576)
                saved.append(try store.put(data, pin: true))
            }
            blobs.append(saved)
        }
        XCTAssertLessThanOrEqual(stores.reduce(0) { $0 + $1.inlineUsed }, 64 * 1_048_576)
        XCTAssertGreaterThanOrEqual(stores.reduce(0) { $0 + $1.diskUsed }, 32 * 1_048_576)
        // Spilling is a storage decision, never a reason to lose captured bytes.
        for (store, saved) in zip(stores, blobs) {
            for (index, blob) in saved.enumerated() {
                XCTAssertEqual(try store.data(blob), Data(repeating: UInt8(index), count: 1_048_576))
            }
        }
    }
}
