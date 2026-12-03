# Turn diff capture

Live and final views share the native turn tracker. A new user turn starts a new
tracker; steering retains it. The API no longer enrolls previous-turn checkouts
as filesystem capture roots. The execution host admits only the current tool's
working directory, literal directory targets, and explicit `capture_paths`.
Older messages without directory information can use a single enrolled folder;
ambiguous multi-root messages cannot claim complete capture.
Untargeted baseline folders never contribute patches. After a tool exits, its
checkpoint is used until another tool targets that folder.

Git folders use immutable tree object IDs plus the dirty/untracked contents at
baseline time. Clean files need no content copy. Comparison enumerates changed
paths, rather than rereading the entire monorepo until a time/file budget expires.
A later nested working directory reuses its Git ancestor's baseline; it cannot
absorb edits already made earlier in the turn. Independently nested repositories
still receive their own baseline.

HEAD reflog transitions are reconciled in order. Commits and amendments during a
targeted tool retain the original comparison baseline. Other transitions (pull,
checkout, reset, etc.) update the baseline to exclude incoming history. When an
upstream transition touches a previously edited file, a three-way merge applies
that transition to the baseline, preserving the turn's difference. A conflict or
unavailable reflog/object produces partial coverage, never an invented patch.
Git commands use read-only hardening and no repository index, refs or files are
written by capture. Temporary merge inputs live in a private directory.

Non-Git and unborn repositories retain the filesystem snapshot fallback. Sensitive
paths, dependency directories, file-content/storage/patch limits and unreadable
files remain exclusions or partial coverage. Git-backed capture fixes baseline
scan starvation, not these intentional resource and privacy boundaries. Deleting
an enrolled folder retains its last tool-boundary patch. Concurrent writers in
the same targeted working directory during an opaque shell cannot be perfectly
attributed; separate worktrees remain the isolation boundary.

Regression coverage includes two checkouts, 150 upstream CI edits versus 19 turn
edits, late nested-directory registration, pre-existing dirty/untracked files,
multiple commits/amendments, mixed upstream/commit tools, upstream hunks in a
previously edited file, selected subfolders, exclusions and worktree cleanup.

## Process resource lifetime

Each Git invocation runs inside a local autorelease pool and explicitly closes
its pipes. Foundation can otherwise retain the stdout/stderr read handles on the
capture queue across repeated invocations, exhausting descriptors during live
capture. Pipe allocation is checked before launch; shell launch uses the throwing
Process API and reports allocation/launch failures as command errors. The
registrar is cleared on success and failure. Regression tests count descriptors
inside one outer pool and exercise resource exhaustion, missing executables, and
output larger than the pipe buffer.

### Merge attribution and failed scans

Merge parents, rather than the reflog's `commit (merge)` label, identify incoming
upstream changes. The collector incorporates the incoming parent's changes into
the comparison baseline, while keeping the turn's edits and merge-resolution
changes. An unfinished merge uses a temporary normalized baseline; aborting it
does not alter the turn baseline.

Live and final capture share the same recovery path. A failed scan retains the
last complete patch when it fits the response budget, with partial coverage
explicitly identifying it as an older snapshot. It cannot establish that the
working folder is unchanged. A later complete scan replaces the retained patch,
including a genuinely empty result after reverting edits. Removed worktrees
still use tool-boundary checkpoints, not arbitrary mid-cleanup live scans.

Per-file patches are cached by both old and new content identities within the
patch budget, so unchanged files do not repeatedly launch Git and diff processes.
Capture failure diagnostics are deduplicated in the native TurnCapture log; the
backend logs partial/unavailable root counts when saving filesystem snapshots.
No model calls are involved.

### Large-folder capture memory

Filesystem fallback enumeration uses `readdir` against the pinned root descriptor,
with at most 256 plain filenames in a sorting batch. It does not materialize a
whole wide directory of Foundation URLs or extract path components in the sort
comparator. Pending directories are bounded by the existing entry limit; processed
path storage is released. Each entry and each rendered file has a local
allocation pool, and each complete capture operation drains its own pool.

One process-wide permit bounds simultaneous transient capture work across chat
sessions. Live refreshes retry on a later tick when busy; baseline, final and tool
checkpoint operations wait for the permit. Waiting happens before their capture
deadline begins, and the existing per-turn queue still orders baselines before
shell execution. Idle reconciliation is timed from scan completion to avoid
immediately repeating a slow scan. Inline snapshot caches share a 64 MiB budget;
additional blobs spill to the existing bounded disk store without changing their
content identities or coverage.

The batch size is not a file-diff display limit. All eligible entries inside the
existing time, file, content and patch budgets are processed, including later
batches and nested folders. Selected roots are not silently narrowed or excluded
because they are archive directories. Unknown/unvisited paths still produce
partial coverage, never fabricated additions/deletions or a complete empty diff.
Arbitrarily large or changing non-Git trees cannot be guaranteed complete under
finite capture budgets; this change does not pretend otherwise.

`TurnCaptureMemoryTests` checks live/final coverage of 302 changed files in a
4,096-file directory, exact batch-boundary cutoffs, queued subdirectories,
symlink replacement, capture backpressure, disk fallback across concurrent stores,
and physical-footprint growth over 24 repeated 2,048-file scans inside one outer
autorelease pool. The memory regression fails early at 64 MiB of growth to avoid
exhausting the test host. It measures steady-state growth, not total app memory or
a claimed reproduction of every allocation in the December 3 system incident.
