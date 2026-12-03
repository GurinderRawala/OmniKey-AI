import Foundation
import OSLog

/// A read-only Git tree plus the dirty/untracked overlay at turn start. Clean
/// files retain object IDs, not copies of the entire checkout. Consequently a
/// large repository cannot lose deep files to a filesystem baseline scan cutoff.
final class GitTurnSnapshot {
    enum Value: Equatable {
        case object(String, String)
        case captured(TurnChangeTracker.Entry)
        var mode: String {
            switch self { case .object(_, let mode): return mode; case .captured(let entry): return entry.mode }
        }
    }
    enum Failure: Error { case unavailable, changedDuringRead }
    let root: String
    let git: GitCommandRunner
    let store: TurnSnapshotStore
    var limits: TurnChangeTracker.Limits
    private var head: String
    private var tree: [String: Value]
    private var baseline: [String: Value]
    private var unknown = Set<String>()
    private var retained: (String, TurnRootCoverage)?
    private let identity: TurnFileReader.DirectoryIdentity
    private let excludedPaths: Set<String>
    private var permitsCommit = false
    private var lastComplete: String?
    private var lastFailure: String?
    private struct CachedPatch {
        let old: Value?
        let new: Value?
        let patch: String
    }
    private var patchCache: [String: CachedPatch] = [:]
    private static let logger = Logger(subsystem: "com.omnikey.ai", category: "TurnCapture")


    init(root: String, store: TurnSnapshotStore, limits: TurnChangeTracker.Limits, deadline: Date, excludedPaths: Set<String> = []) throws {
        guard let git = GitCommandRunner() else { throw Failure.unavailable }
        self.root = root; self.git = git; self.store = store; self.limits = limits
        self.excludedPaths = excludedPaths
        identity = try TurnFileReader(root: root).directoryIdentity
        let result = try git.run(["rev-parse", "--verify", "HEAD"], in: root, maxStdout: 256, deadline: deadline)
        guard result.status == 0, let value = String(data: result.stdout, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines),
              value.count == 40 || value.count == 64 else { throw Failure.unavailable }
        head = value; tree = [:]; baseline = [:]
        tree = try readTree(head, deadline: deadline)
        baseline = tree
        let reader = try TurnFileReader(root: root)
        for path in try dirtyPaths(deadline: deadline) where eligible(path) {
            guard Date() < deadline else { throw GitCommandRunner.Failure.timedOut }
            do { baseline[path] = try readWorking(path, reader: reader, pin: true) }
            catch { unknown.insert(path) }
        }
        guard try currentHead(deadline: deadline) == head, reader.isStillAtRoot() else { throw Failure.changedDuringRead }
    }

    private func run(_ args: [String], limit: Int = 32 * 1_048_576, deadline: Date) throws -> Data {
        let result = try git.run(args, in: root, maxStdout: limit, deadline: deadline)
        guard result.status == 0 else { throw Failure.unavailable }
        return result.stdout
    }
    private func currentHead(deadline: Date) throws -> String {
        String(decoding: try run(["rev-parse", "--verify", "HEAD"], limit: 256, deadline: deadline), as: UTF8.self)
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }
    private func eligible(_ path: String) -> Bool {
        !excludedPaths.contains(path) && !TurnChangeTracker.sensitive(path) && !path.split(separator: "/").contains(where: {
            [".git", "node_modules", ".build", "DerivedData", ".venv", "__pycache__"].contains(String($0))
        })
    }
    private func readTree(_ revision: String, deadline: Date) throws -> [String: Value] {
        let data = try run(["ls-tree", "-rz", revision, "--", "."], deadline: deadline)
        var values: [String: Value] = [:]
        for record in data.split(separator: 0) {
            guard let text = String(bytes: record, encoding: .utf8), let tab = text.firstIndex(of: "\t") else { throw Failure.unavailable }
            let meta = text[..<tab].split(separator: " "), path = String(text[text.index(after: tab)...])
            guard meta.count == 3 else { throw Failure.unavailable }
            guard meta[1] == "blob", eligible(path) else { continue }
            values[path] = .object(String(meta[2]), String(meta[0]))
        }
        return values
    }
    private func dirtyPaths(revision: String = "HEAD", deadline: Date) throws -> Set<String> {
        var result = Set<String>()
        for args in [["diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--relative", "--name-only", "-z", revision, "--", "."],
                     ["ls-files", "--others", "--exclude-standard", "-z", "--", "."]] {
            for bytes in try run(args, deadline: deadline).split(separator: 0) {
                guard let path = String(bytes: bytes, encoding: .utf8) else { throw Failure.unavailable }
                result.insert(path)
            }
        }
        return result
    }
    private func readWorking(_ path: String, reader: TurnFileReader, pin: Bool = false) throws -> Value? {
        try autoreleasepool { try readWorkingImpl(path, reader: reader, pin: pin) }
    }

    private func readWorkingImpl(_ path: String, reader: TurnFileReader, pin: Bool) throws -> Value? {
        do {
            switch try reader.read(path, limit: limits.fileBytes) {
            case .file(let file): return .captured(TurnChangeTracker.Entry(blob: try store.put(file.bytes, pin: pin), mode: file.mode))
            case .directory: return nil
            case .excluded: throw Failure.unavailable
            }
        } catch TurnFileReader.Failure.absent { return nil }
    }
    private func file(_ value: Value?, deadline: Date) throws -> TurnChangeTracker.File? {
        guard let value else { return nil }
        let bytes: Data
        switch value {
        case .object(let oid, _): bytes = try run(["cat-file", "blob", oid], limit: limits.fileBytes, deadline: deadline)
        case .captured(let entry): bytes = try store.data(entry.blob)
        }
        return TurnChangeTracker.File(bytes: bytes, mode: value.mode)
    }

    /// Reconcile checkout/pull transitions into the comparison baseline. A commit or amend
    /// made during this tool preserves the original baseline, including multi-commit
    /// turns. For upstream edits to previously edited files, three-way merge the
    /// baseline so upstream hunks are removed without removing the turn's hunks.
    private func reconcile(deadline: Date) throws {
        let finalHead = try currentHead(deadline: deadline)
        guard finalHead != head else { return }
        // Reflog transitions distinguish commit/amend from pull, checkout and
        // reset even when several operations occur in the same opaque script.
        let log = try run(["reflog", "show", "-n", "128", "--format=%H%x00%gs", "HEAD"], deadline: deadline)
        var movements: [(oid: String, isCommit: Bool, isMerge: Bool)] = []
        var found = false
        for line in String(decoding: log, as: UTF8.self).split(separator: "\n") {
            let fields = line.split(separator: "\0", maxSplits: 1, omittingEmptySubsequences: false)
            guard fields.count == 2 else { throw Failure.unavailable }
            let oid = String(fields[0]), action = fields[1]
            if oid == head { found = true; break }
            movements.append((oid, action.hasPrefix("commit:") || action.hasPrefix("commit ("),
                              action.hasPrefix("commit (merge):") || ((action.hasPrefix("merge ") || action.hasPrefix("pull")) && !action.contains("Fast-forward"))))
        }
        guard found, movements.first?.oid == finalHead else { throw Failure.unavailable }
        let savedBaseline = baseline, savedUnknown = unknown, savedTree = tree, savedHead = head
        var reconciled = false
        defer {
            if !reconciled { baseline = savedBaseline; unknown = savedUnknown; tree = savedTree; head = savedHead }
        }
        for movement in movements.reversed() {
            let nextHead = movement.oid
            let next = try readTree(nextHead, deadline: deadline)
            // A conflict resolved with git commit has "commit (merge)" in the
            // reflog. Inspect parents, not that label: incoming parent changes
            // are environmental, while the merge's resolution belongs to the tool.
            let parents = String(decoding: try run(["show", "-s", "--format=%P", nextHead], limit: 4096, deadline: deadline), as: UTF8.self)
                .split(whereSeparator: { $0.isWhitespace }).map(String.init)
            if permitsCommit, movement.isMerge, parents.count > 1, parents.first == head {
                guard parents.count == 2 else { throw Failure.unavailable }
                let ancestor = String(decoding: try run(["merge-base", parents[0], parents[1]], limit: 256, deadline: deadline), as: UTF8.self)
                    .trimmingCharacters(in: .whitespacesAndNewlines)
                try incorporateUpstream(originalTree: readTree(ancestor, deadline: deadline),
                                        incomingTree: readTree(parents[1], deadline: deadline), deadline: deadline)
            } else if !(permitsCommit && movement.isCommit) {
                try incorporateUpstream(originalTree: tree, incomingTree: next, deadline: deadline)
            }
            head = nextHead; tree = next
        }
        guard try currentHead(deadline: deadline) == finalHead else { throw Failure.changedDuringRead }
        reconciled = true
    }

    private func incorporateUpstream(originalTree: [String: Value], incomingTree: [String: Value], deadline: Date) throws {
        for path in Set(originalTree.keys).union(incomingTree.keys) where originalTree[path] != incomingTree[path] {
            if baseline[path] == incomingTree[path] { continue }
            if baseline[path] == originalTree[path] { baseline[path] = incomingTree[path]; continue }
            do {
                let original = try file(originalTree[path], deadline: deadline)
                let before = try file(baseline[path], deadline: deadline)
                let incoming = try file(incomingTree[path], deadline: deadline)
                if before == original { baseline[path] = incomingTree[path]; continue }
                if incoming == original { continue }
                guard let original, let before, let incoming,
                      original.mode == before.mode, original.mode == incoming.mode,
                      !original.bytes.contains(0), !before.bytes.contains(0), !incoming.bytes.contains(0) else {
                    unknown.insert(path); continue
                }
                let dir = FileManager.default.temporaryDirectory.appendingPathComponent("omnikey-merge-\(UUID().uuidString)")
                try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
                defer { try? FileManager.default.removeItem(at: dir) }
                let ours = dir.appendingPathComponent("ours"), base = dir.appendingPathComponent("base"), theirs = dir.appendingPathComponent("theirs")
                try before.bytes.write(to: ours); try original.bytes.write(to: base); try incoming.bytes.write(to: theirs)
                let merged = try git.run(["merge-file", "-p", ours.path, base.path, theirs.path], in: root,
                                         maxStdout: limits.fileBytes, deadline: deadline)
                guard merged.status == 0 else { unknown.insert(path); continue }
                baseline[path] = .captured(TurnChangeTracker.Entry(blob: try store.put(merged.stdout, pin: true), mode: before.mode))
            } catch let error as GitCommandRunner.Failure { throw error }
            catch { unknown.insert(path) }
        }
    }

    func owns(directory: String) -> Bool {
        let deadline = Date().addingTimeInterval(2)
        guard let own = try? run(["rev-parse", "--show-toplevel"], limit: 4096, deadline: deadline),
              let other = try? git.run(["rev-parse", "--show-toplevel"], in: directory, maxStdout: 4096, deadline: deadline),
              other.status == 0 else { return false }
        return own == other.stdout
    }

    func beginTool(permitsCommit: Bool) {
        // A change between tools belongs to the environment, even if this next
        // tool will commit. Reconcile it before granting commit attribution.
        try? reconcile(deadline: Date().addingTimeInterval(limits.baselineSeconds))
        _ = capture(displayRoot: root, late: false, budget: limits.patchBytes, checkpoint: true)
        self.permitsCommit = permitsCommit
    }
    func endTool() {
        // Reconcile even failed commands: a shell can edit or commit then fail.
        _ = capture(displayRoot: root, late: false, budget: limits.patchBytes, checkpoint: true)
        permitsCommit = false
    }

    private func boundedCheckpoint(_ saved: (String, TurnRootCoverage), root: String, late: Bool,
                                   budget: Int, prefix: String = "") -> (String, TurnRootCoverage) {
        guard saved.0.utf8.count <= budget else {
            return ("", TurnRootCoverage(root: root, status: "partial",
                reason: prefix + "Retained checkpoint exceeds the remaining patch budget; its files were omitted.",
                suggestedFix: "Capture fewer folders in a turn."))
        }
        let status = saved.1.status == "complete" && late ? "late" : saved.1.status
        return (saved.0, TurnRootCoverage(root: root, status: status,
            reason: prefix + saved.1.reason, suggestedFix: saved.1.suggestedFix))
    }

    func capture(displayRoot: String, late: Bool, budget: Int, checkpoint: Bool = false, observe: Bool = true) -> (String, TurnRootCoverage) {
        let deadline = Date().addingTimeInterval(limits.baselineSeconds + limits.patchSeconds)
        guard (try? TurnFileReader(root: root))?.directoryIdentity == identity else {
            if let retained {
                return boundedCheckpoint(retained, root: displayRoot, late: true, budget: budget,
                    prefix: "Last tool checkpoint before folder removal or replacement. ")
            }
            return ("", TurnRootCoverage(root: displayRoot, status: "unavailable", reason: "Working folder is no longer available.", suggestedFix: ""))
        }
        if !observe, let retained {
            return boundedCheckpoint(retained, root: displayRoot, late: late, budget: budget)
        }
        var patch = "", incomplete = !unknown.isEmpty
        var failure = unknown.isEmpty ? "" : "baseline_conflict"
        var nextCache: [String: CachedPatch] = [:]
        do {
            try reconcile(deadline: deadline)
            // A merge may span several tools. Normalize its incoming parent
            // only for this scan; aborting the merge must restore the old baseline.
            let savedBaseline = baseline, savedUnknown = unknown
            defer { baseline = savedBaseline; unknown = savedUnknown }
            var scanTree = tree
            var scanRevision = head
            let merging = try git.run(["rev-parse", "--verify", "-q", "MERGE_HEAD"], in: root, maxStdout: 256, deadline: deadline)
            if merging.status == 0 {
                let incoming = String(decoding: merging.stdout, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
                let ancestor = String(decoding: try run(["merge-base", head, incoming], limit: 256, deadline: deadline), as: UTF8.self)
                    .trimmingCharacters(in: .whitespacesAndNewlines)
                try incorporateUpstream(originalTree: readTree(ancestor, deadline: deadline),
                                        incomingTree: readTree(incoming, deadline: deadline), deadline: deadline)
                scanTree = try readTree(incoming, deadline: deadline)
                scanRevision = incoming
            }
            incomplete = !unknown.isEmpty
            let dirty = try dirtyPaths(revision: scanRevision, deadline: deadline)
            let reader = try TurnFileReader(root: root)
            // Object IDs eliminate unchanged source files before reading bytes.
            let candidates = Set(Set(baseline.keys).union(scanTree.keys).filter { baseline[$0] != scanTree[$0] }).union(dirty)
            for path in candidates.sorted() where eligible(path) && !unknown.contains(path) {
                guard Date() < deadline else { incomplete = true; failure = "deadline"; break }
                autoreleasepool {
                    do {
                        let current = dirty.contains(path) ? try readWorking(path, reader: reader) : scanTree[path]
                        guard baseline[path] != current else { return }
                        let section: String
                        if let cached = patchCache[path], cached.old == baseline[path], cached.new == current {
                            section = cached.patch
                        } else {
                            let old = try file(baseline[path], deadline: deadline), new = try file(current, deadline: deadline)
                            guard old != new else { return }
                            section = try TurnChangeTracker.patch(path: path, old: old, new: new, budget: max(0, budget - patch.utf8.count), deadline: deadline)
                        }
                        guard section.utf8.count <= max(0, budget - patch.utf8.count) else {
                            incomplete = true; failure = "patch_limit"; return
                        }
                        patch += section
                        nextCache[path] = CachedPatch(old: baseline[path], new: current, patch: section)
                    } catch { incomplete = true; failure = String(describing: type(of: error)) }
                }
            }
            // Reserve a separate bounded identity check: exhausting patch work
            // must not erase already verified sections just because its deadline
            // also expired before this final Git command could start.
            guard reader.isStillAtRoot(), try currentHead(deadline: Date().addingTimeInterval(1)) == head else { throw Failure.changedDuringRead }
            patchCache = nextCache
        } catch {
            incomplete = true; patch = ""; failure = String(describing: error)
        }
        let usesRetained = incomplete && lastComplete != nil && lastComplete!.utf8.count <= budget
        if incomplete {
            if usesRetained { patch = lastComplete! }
            if lastFailure != failure {
                Self.logger.warning("Turn capture incomplete; retaining last complete snapshot when available. Cause: \(failure, privacy: .public)")
            }
            lastFailure = failure
        } else {
            lastComplete = patch
            patchCache = nextCache
            lastFailure = nil
        }
        let coverage = TurnRootCoverage(root: displayRoot, status: incomplete ? "partial" : late ? "late" : "complete",
            reason: incomplete ? (usesRetained ? "Last complete snapshot retained because the latest capture failed. Newer changes may be missing."
                    : "Some changed files could not be captured or an upstream change conflicted with the turn baseline. This is not a complete diff.")
                : "Git-backed starting contents compared with this turn's working changes; checkout and pull updates excluded.",
            suggestedFix: incomplete ? "Resolve capture limits or conflicting upstream changes before relying on this snapshot." : "")
        if checkpoint { retained = (patch, coverage) }
        return (patch, coverage)
    }
}
