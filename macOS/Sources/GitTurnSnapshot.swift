import Foundation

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
    private var permitsCommit = false

    init(root: String, store: TurnSnapshotStore, limits: TurnChangeTracker.Limits, deadline: Date) throws {
        guard let git = GitCommandRunner() else { throw Failure.unavailable }
        self.root = root; self.git = git; self.store = store; self.limits = limits
        identity = try TurnFileReader(root: root).directoryIdentity
        let result = try git.run(["rev-parse", "--verify", "HEAD"], in: root, maxStdout: 256, deadline: deadline)
        guard result.status == 0, let value = String(data: result.stdout, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines),
              value.count == 40 || value.count == 64 else { throw Failure.unavailable }
        head = value; tree = [:]; baseline = [:]
        tree = try readTree(head, deadline: deadline)
        baseline = tree
        let reader = try TurnFileReader(root: root)
        for path in try dirtyPaths(deadline: deadline) where eligible(path) {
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
        !TurnChangeTracker.sensitive(path) && !path.split(separator: "/").contains(where: {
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
    private func dirtyPaths(deadline: Date) throws -> Set<String> {
        var result = Set<String>()
        for args in [["diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--relative", "--name-only", "-z", "HEAD", "--", "."],
                     ["ls-files", "--others", "--exclude-standard", "-z", "--", "."]] {
            for bytes in try run(args, deadline: deadline).split(separator: 0) {
                guard let path = String(bytes: bytes, encoding: .utf8) else { throw Failure.unavailable }
                result.insert(path)
            }
        }
        return result
    }
    private func readWorking(_ path: String, reader: TurnFileReader, pin: Bool = false) throws -> Value? {
        do {
            switch try reader.read(path, limit: limits.fileBytes) {
            case .file(let file): return .captured(TurnChangeTracker.Entry(blob: try store.put(file.bytes, pin: pin), mode: file.mode))
            case .excluded, .directory: throw Failure.unavailable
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
        var movements: [(oid: String, isCommit: Bool)] = []
        var found = false
        for line in String(decoding: log, as: UTF8.self).split(separator: "\n") {
            let fields = line.split(separator: "\0", maxSplits: 1, omittingEmptySubsequences: false)
            guard fields.count == 2 else { throw Failure.unavailable }
            let oid = String(fields[0]), action = fields[1]
            if oid == head { found = true; break }
            movements.append((oid, action.hasPrefix("commit:") || action.hasPrefix("commit (")))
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
            if !(permitsCommit && movement.isCommit) {
                for path in Set(tree.keys).union(next.keys) where tree[path] != next[path] {
                    if baseline[path] == tree[path] { baseline[path] = next[path]; continue }
                    do {
                        let original = try file(tree[path], deadline: deadline)
                        let before = try file(baseline[path], deadline: deadline)
                        let incoming = try file(next[path], deadline: deadline)
                        if before == original { baseline[path] = next[path]; continue }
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
                    } catch { unknown.insert(path) }
                }
            }
            head = nextHead; tree = next
        }
        guard try currentHead(deadline: deadline) == finalHead else { throw Failure.changedDuringRead }
        reconciled = true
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

    func capture(displayRoot: String, late: Bool, budget: Int, checkpoint: Bool = false, observe: Bool = true) -> (String, TurnRootCoverage) {
        let deadline = Date().addingTimeInterval(limits.baselineSeconds + limits.patchSeconds)
        guard (try? TurnFileReader(root: root))?.directoryIdentity == identity else {
            if let retained { return (retained.0, TurnRootCoverage(root: displayRoot, status: "late", reason: "Last tool checkpoint before folder removal or replacement.", suggestedFix: "")) }
            return ("", TurnRootCoverage(root: displayRoot, status: "unavailable", reason: "Working folder is no longer available.", suggestedFix: ""))
        }
        if !observe, let retained {
            let status = retained.1.status == "complete" && late ? "late" : retained.1.status
            return (retained.0, TurnRootCoverage(root: displayRoot, status: status,
                reason: retained.1.reason, suggestedFix: retained.1.suggestedFix))
        }
        var patch = "", incomplete = !unknown.isEmpty
        do {
            try reconcile(deadline: deadline)
            incomplete = !unknown.isEmpty
            let dirty = try dirtyPaths(deadline: deadline)
            let reader = try TurnFileReader(root: root)
            // Object IDs eliminate unchanged source files before reading bytes.
            let candidates = Set(Set(baseline.keys).union(tree.keys).filter { baseline[$0] != tree[$0] }).union(dirty)
            for path in candidates.sorted() where eligible(path) && !unknown.contains(path) {
                do {
                    guard Date() < deadline else { incomplete = true; break }
                    let current = dirty.contains(path) ? try readWorking(path, reader: reader) : tree[path]
                    let old = try file(baseline[path], deadline: deadline), new = try file(current, deadline: deadline)
                    guard old != new else { continue }
                    patch += try TurnChangeTracker.patch(path: path, old: old, new: new, budget: max(0, budget - patch.utf8.count), deadline: deadline)
                } catch { incomplete = true }
            }
            guard reader.isStillAtRoot(), try currentHead(deadline: deadline) == head else { throw Failure.changedDuringRead }
        } catch { incomplete = true; patch = "" }
        let coverage = TurnRootCoverage(root: displayRoot, status: incomplete ? "partial" : late ? "late" : "complete",
            reason: incomplete ? "Some changed files could not be captured or an upstream change conflicted with the turn baseline. This is not a complete diff."
                : "Git-backed starting contents compared with this turn's working changes; checkout and pull updates excluded.",
            suggestedFix: incomplete ? "Resolve capture limits or conflicting upstream changes before relying on this snapshot." : "")
        if checkpoint { retained = (patch, coverage) }
        return (patch, coverage)
    }
}
