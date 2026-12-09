# Changelog

## macOS 1.9.32 - 2026-12-08

### Improved
- Show the newest five progress summaries, with Show More revealing five earlier summaries at a time.
- Collapse steered and interrupted turn details using the same disclosure as completed turns.

### Release
- macOS build 94. CLI/API and Windows versions are unchanged.

## Windows 1.22.7 - 2026-12-07

### Fixed
- Open valid saved diffs with partial capture coverage and display accurate addition/deletion totals.
- Keep previews updating during continuous edits without showing stale turn results.
- Preserve scroll, individual file expansion, and file filters across refresh and completion.
- Support large rendered diffs, remember layout across reopening, and update rendered colors on theme changes.
- Handle legacy incomplete snapshots and failed navigation without stalling later updates.

### Release
- Windows-only patch incorporating PR #128; matching Windows update metadata and rebuilt win-x64 ZIP.
- macOS changes remain in separate PR #129. CLI/API package versions are unchanged.

## macOS 1.9.31 · CLI/API 1.8.32 - 2026-12-07

### Improved
- Keep the running tool dropdown below progress summaries, with a compact one-line command preview.
- Omit sensitive arguments from previews without replacing the command with a sensitive-content marker.

### Fixed
- Keep tool lifecycle state accurate when progress summaries arrive between tool start and completion.
- Recover from Anthropic models rejecting forced tool selection, preserving progress reporting and continuing the agent run.
- Filter quoted credential options, escaped JSON request bodies, and multiline secrets from compact previews.

### Release
- macOS build 93; CLI and API 1.8.32. Windows version unchanged.

## Windows 1.22.6 - 2026-12-07

### Fixed
- Show explicit agent progress as milestones, keeping tool activity and final answers separate.
- Preserve progress, user messages, final answers, terminal output, and diff cards across chat and job history.
- Hide internal recovery instructions without suppressing genuine user input or answers.
- Prevent stale history snapshots, duplicate milestones, and overlapping pages from replacing newer live messages.

### Release
- Windows-only patch incorporating PR #122. macOS and CLI/API package versions are unchanged.

## macOS 1.9.30 · CLI/API 1.8.31 - 2026-12-06

### Improved
- Show compact, single-line script and tool previews in macOS chat, with execution states, concurrent activity indicators, and sensitive-input filtering.
- Request progress reports after extended silent tool execution and preserve recent reports across context compaction.
- Use the correct context budget for GPT-6.2 Sol.

### Fixed
- Keep sessions running when scripts contain quoted final-answer tags or progress-summary fixtures.
- Avoid false timeout recovery when source files or tool output mention timeouts, while preserving filtered execution status.
- Preserve repeated-work protection across progress reports and retain tool declarations for Anthropic reporting requests.

### Release
- macOS build 92; CLI and API 1.8.31. Windows version unchanged.

## macOS 1.9.29 · CLI/API 1.8.30 - 2026-12-06

### Fixed
- Show Anthropic progress summaries during tool execution and preserve them when reopening sessions, with duplicate suppression.
- Hide internal recovery instructions from user messages and repair affected cached session history.
- Preserve the preferred login-shell PATH for agent scripts, including commands with an explicit interpreter.
- Preserve terminal evidence, handle shell cancellation reliably, and execute only complete Anthropic tool requests.
- Isolate test journal storage and improve recovery from repeated or timed-out tool steps.

### Release
- macOS build 91; CLI and API 1.8.30. Windows version unchanged.

## macOS 1.9.28 - 2026-12-05

### Improved
- Show cached input, cache writes, uncached input, and reasoning tokens in the usage dashboard.
- Distinguish unavailable usage from confirmed zero counts and retain compatibility with older backends.
- Refresh usage cards with native rounded styling and show cached input alongside usage breakdowns.

### Release
- macOS-only patch release, build 90. CLI, API, and Windows package versions are unchanged.


## Windows 1.22.5 · CLI/API 1.8.29 - 2026-12-05

### Improved
- Show cache reads, cache writes, uncached input and reasoning tokens in the Windows Usage dashboard without inflating totals.
- Explain close-to-tray behavior in a compact rounded Fluent notification with readable typography and expandable guidance.

### Fixed
- Include Gemini thinking tokens in output while retaining a separate reasoning subset.
- Meter helper calls and provider attempts with idempotent, transactional usage recording and durable recovery.
- Preserve provider responses during accounting storage failures and isolate tests from user databases and configuration.


## Windows 1.22.4 - 2026-12-04

### Fixed
- Fix diff viewers failing to open in dark mode by using opaque, theme-matched WebView2 backgrounds.
- Distinguish missing WebView2 Runtime, backend connection failures, and timeouts, and log diagnostic details for diff display failures.

### Validation
- Add dark-mode WebView2 initialization and theme-switching regression coverage for both diff viewers, plus optional real-session loading checks.

## Windows 1.22.3 - 2026-12-04

### Fixed
- Fix the light-mode flash when opening diffs, make collapse and expand work on the first click, and improve the file search layout.
- Keep session history visible on refresh failures and make older sessions reachable.
- Render large diffs and distinguish empty changes from failed captures.

## Windows 1.22.2 - 2026-12-04

### Added
- Choose Light or Dark in Settings > Appearance. The theme applies immediately and is remembered across restarts.

### Fixed
- Improve readability on the MCP Servers page and across Windows controls in both themes.
- Respect active Windows contrast themes regardless of the app theme preference.

## Windows 1.22.1 · CLI/API 1.8.28 - 2026-12-04

### Fixed
- Wait for a healthy local daemon during onboarding instead of treating slow startup as a failed installation.
- Reuse the configured daemon and retry local sign-in with Check Daemon without duplicate services or losing the selected port.
- Install NSSM non-interactively in machine scope and show actionable elevated-terminal recovery instructions.
- Keep successful sign-in active when an older startup activation finishes later.
- Align provider settings and model choices with the running daemon; ignore stale responses and distinguish saved settings from reload failures.
- Prompt for missing default task instructions, then resume Ctrl+T or /OmniSession requests; reject blank instructions and surface lookup failures.
- Keep pending /OmniSession work isolated to its originating chat without blocking sends in other chats.

### Improved
- Open a fresh Agent Chat draft for Ctrl+T with @omniAgent without submitting it or overwriting existing drafts.
- Start sidebar groups collapsed, preserve manual expansion choices, and keep the active conversation open.
- Improve session-history and tool-activity handling, Markdown editor binding, and task-instruction error recovery.

### Release
- Rebuilt Windows 1.22.1 self-contained win-x64 ZIP with matching update metadata and expanded bundled release notes.
- CLI/API versions are both 1.8.28; macOS remains 1.9.27 (build 89).
- Windows packaging remains unsigned under the existing release convention.

## macOS 1.9.27 (build 89) · CLI/API 1.8.27 — 2026-12-03

### Fixed
- Bound temporary memory during live and final diff capture of large folders by streaming directory entries in small batches and releasing per-file allocations promptly.
- Preserve changes across all scan batches instead of introducing a first-N file-diff cutoff; report incomplete coverage when existing capture limits are reached.

### Improved
- Coordinate capture work across sessions: busy live refreshes retry while baselines, tool checkpoints and final snapshots remain ordered.
- Share a 64 MiB inline snapshot cache across turns, spilling additional content to the existing disk store without discarding captured bytes.
- Add large-folder, memory-growth, capture-backpressure and live/final coverage regression tests.

### Release
- Universal, signed and notarized macOS 1.9.27 with matching build 89 update-feed metadata.
- CLI/API patch versions 1.8.27. Windows remains 1.22.0.

## macOS 1.9.26 (build 88) · CLI/API 1.8.26 — 2026-12-01

### Fixed
- Keep live and final diffs scoped to the current turn, excluding unrelated checkouts and incoming merge changes while preserving agent edits and conflict resolutions.
- Capture complete Git baselines in large workspaces and reuse parent coverage for nested folders.
- Keep fallback-folder checkpoints isolated between tools, avoid duplicate nested Git files, and enforce retained-snapshot size and coverage limits.
- Preserve the last complete diff with partial coverage when capture fails, and recover on subsequent successful scans.
- Prevent macOS crashes from accumulated process pipes during repeated Git captures; handle shell launch failures without aborting the app.
- Remove the obsolete additional-token warning from Diff view settings.

### Improved
- Cache unchanged per-file patches and log capture failures and incomplete final snapshots for diagnosis.

### Release
- Universal, signed and notarized macOS 1.9.26 with matching build 88 update-feed metadata.
- CLI/API patch versions 1.8.26. Windows remains 1.22.0.

## Windows 1.22.0 · CLI/API 1.8.25 - 2026-11-29

### Added
- Resizable right-hand diff inspector with shared backend rendering, unified/split layouts, file filtering, and expand/collapse-all actions.
- Per-group session pagination with compact Show more/Show less controls, selected-session markers, and running-session heartbeats.
- Agent Access diff-view preference, enabled by default; opening a session never opens its diff automatically. Select a Changes card to view it.

### Fixed
- Capture Windows paths and workspaces before editing; keep completed-turn diffs accessible and isolate failures across capture roots.
- Avoid embedding large binary release payloads in diff snapshots; preserve the last successful local capture when final capture is incomplete.
- Preserve chat and composer layout on send, constrain multiline session/model labels, and keep progress updates sourced from the backend.
- Match Skills and Scheduled Jobs prompt editors to Task Instructions, add comfortable inner padding, and place user-message copy actions inside their cards.
- Improve Markdown editing, tool disclosure layout, authenticated-browser field contrast and sizing, and diff filtering visibility.

### Release
- Windows 1.22.0 self-contained win-x64 ZIP rebuilt from the latest branch; CLI/API patch versions are both 1.8.25.
- Windows update discovery uses https://getomnikey.com/windows/update and downloads use https://getomnikey.com/windows/download.
- Public update availability requires deploying the matching API metadata and bundle together; Windows packaging remains unsigned under the existing release convention.

## macOS 1.9.25 (build 87) — 2026-11-27

### Fixed
- Keep chat typing responsive during running sessions by isolating composer updates from transcript and sidebar refreshes.
- Debounce draft persistence while preserving text and caret selection across chat switches, sends, and normal app exit.
- Avoid redundant window resizing during screen changes and fullscreen transitions.

### Release
- Signed, notarized universal macOS patch with matching update-feed metadata. CLI/API package versions and Windows unchanged.

## Unreleased — Domain migration

### Changed
- Move canonical website, documentation, blog, installer, and future Windows update links to https://getomnikey.com.
- Preserve legacy download, update-feed, installer, API, and direct Cloud Run endpoints for existing installations.
- Add an opt-in, host-scoped permanent redirect for old website URLs; activate only after new-domain HTTPS is ready.


## macOS 1.9.24 (build 86) — 2026-11-16

### Fixed
- Associate GitHub PRs only from user input and agent final answers. Terminal logs, shell commands, reasoning and system context no longer attach unrelated PRs.
- Revalidate existing session PR caches once history is fully loaded, preserve older PR metadata during pagination, and refresh when eligible message content changes.

### Release
- Signed, notarized universal macOS patch. CLI/API package versions and Windows unchanged.

## macOS 1.9.23 (build 85) · CLI/API 1.8.24 — 2026-11-16

### Fixed
- Discover linked worktrees within registered scopes and support explicit capture folders for variable-based shell paths.
- Preserve turn diffs through worktree cleanup, including intentional deletions and additions made before nested-folder registration.
- Prevent duplicate nested diffs and cleanup-induced mass deletions.
- Capture larger workspaces using bounded private snapshot storage.
- Recover timed-out baselines, validate symlinked scopes, and reserve final-capture capacity for long turns.
- Distinguish incomplete coverage from unavailable captures and label turn changes separately from PR diffs.

### Release
- CLI/API 1.8.24 and universal macOS 1.9.23 (build 85). Windows unchanged.

## macOS 1.9.22 (build 84) · CLI/API 1.8.23 — 2026-11-15

### Added
- Live, turn-scoped filesystem diffs inside and outside Git repositories, with pre-existing edits included in the baseline.
- Native changes drawer, running-turn change counts, and saved completed-turn change cards.
- Compact GitHub session control showing associated pull requests and their source branches, including while the changes drawer is open.
- A pulsing thinking indicator before tool activity begins, with Reduce Motion support.

### Fixed
- Preserve captured worktree edits through cleanup, filter ignored build output, and avoid comparing replaced roots as deleted files.
- Keep incomplete snapshots accessible and capture around shell commands before subsequent cleanup can overtake them.
- Exclude unrelated checkout-branch pull requests from session results.

### Build and release
- Integrate the pnpm/Turborepo migration and dependency refresh, including portable CLI packaging and stale-artifact cleanup.
- Ship CLI/API 1.8.23 and the signed, notarized universal macOS 1.9.22 bundle. Windows unchanged.

## macOS 1.9.21 (build 83) · CLI/API 1.8.21 — 2026-11-13

### Changed
- Simplified turn diffs: Git baseline-to-working-tree capture remains authoritative, while validated unified patches from the editing agent cover non-Git or otherwise uncovered files.
- Removed shell/Python write inference, secondary AI reconstruction calls and per-command native before/after checkpoints. Agent patches are labelled unverified and may be incomplete.
- Preserved compressed per-turn snapshots, system-themed diff rendering, the 300-file cap, sensitive-path filtering and the persistent Diff view setting.
- Existing macOS clients can opt into the new backend flow through the compatibility bridge; new clients advertise the dedicated agent-patch capability.

### Release scope
- Patch release for macOS, CLI and API. Windows unchanged. No app/E2E launch or local daemon restart performed.

## macOS 1.9.20 (build 82) · CLI/API 1.8.20 — 2026-11-13

### Fixed
- Final review hardening: Git relocation and ignored-file coverage, hidden-home credential exclusions, identity-scoped diff settings, and scrollbar geometry updates.
- Complete session-turn diff recovery and the persistent token-cost opt-out, with a 300-file display cap, are included in this coordinated release.
- Fixed the confirmed code-first send crash: a queued MarkdownEngine code-selection callback reused stale token ranges after the composer was cleared. Stale snapshots and invalid UTF-16 ranges are rejected before TextKit or substring access; unused overlay work is skipped.
- Added engine regressions for queued callbacks after clear, same-length draft replacement, invalid ranges, and absent overlay subscribers. No app/E2E launch performed.

## macOS 1.9.19 (build 80) — 2026-11-13

### Fixed
- Code blocks expose a persistent horizontal scrollbar while retaining code selection, fixed copy controls and vertical transcript scrolling.
- The chat Markdown editor no longer auto-inserts an extra closing fence, preserving typed code-fenced prompts exactly across send/reset.
- Same-line backtick spans are no longer misparsed as an empty fenced block with the rest of the message swallowed as its language hint.

### Validation
- Isolated native component tests cover code-first prompts, narrow/normal widths, wheel routing, copy controls, literal composer reset and malformed/unfinished fences. No app/E2E launch performed.
- No process crash was reproduced for the reported code-first session; that session reached the backend and was cancelled. Real trackpad phased-gesture acceptance still requires user testing.

## macOS 1.9.18 (build 79) · CLI/API 1.8.20 — 2026-11-13

### Added
- Agent chat settings gear beside the context controls opens Agent Access settings directly.
- Persistent Diff view toggle explains that recovery may consume extra AI tokens. Disabling it stops new-turn Git capture, native checkpoints and AI recovery—not just the display. Running turns retain their start-time setting.
- Missing-diff recovery uses current-turn checkpoints and bounded AI reconstruction, clearly distinguishing unverified content. Known partial snapshots are withheld and checked against all known turn evidence.
- Raised the viewer and recovery file cap to 300 while preserving byte and time limits.

### Fixed
- Python literal Path bindings and narrowly recognized task bookkeeping no longer hide complete repository-plus-temporary-file snapshots.
- Protected non-Git credential/configuration paths, sensitive unresolved write targets, raw terminal evidence, applied steering, normalized history filtering, and mixed changed/unchanged repository coverage.
- Corrected temporary-directory aliases, rename paths, stale replay handling, and macOS CI physical-path assertions.

### Validation and scope
- Non-E2E regression coverage includes persistent settings, actual diff-cost opt-out, narrow composer layout and CodeRabbit findings. No app/E2E launch performed.
- Signed, notarized universal macOS package; Windows unchanged. The separate per-shell fingerprint cache proposal is deferred until cache invalidation covers Git configuration, attributes and concurrent writers safely.

## macOS 1.9.17 (build 77) · CLI/API 1.8.19 — 2026-11-12

### Fixed
- Saved turn-wide Git diffs retain a fresh baseline HEAD per user input, combine all commits in that turn with current uncommitted/untracked changes, and reset the baseline on the next turn. Existing final-answer snapshots remain immutable.
- Diff display is capped at50file panels with a clear omitted-file count. Late-discovered repositories disclose their later baseline; missing baselines never guess commit history.
- New chats retain the cached task instruction while refreshing; stale task/model responses no longer overwrite newer selections. Unsent drafts restore their project/model choices, and existing sessions no longer inherit another chat's project.
- Task, project and model names stay visible in a compact single-row composer. Full names and task-instruction excerpts are available in help text, and custom model labels retain their version identifiers.
- First sends wait for pending task-default changes to finish, preserving the draft rather than starting with mismatched instructions.
- Commit detection skips heredoc data and recognizes literal commits outside supported heredocs, including Python staged-file verification. Decoy commits inside heredoc data, unsafe expansions and malformed delimiters do not grant commit eligibility.
- Clearer hover hints on management refresh/default controls.

### Release and validation
- macOS 15+, universal Apple Silicon/Intel; CLI/API 1.8.19, Node 22+. Windows artifacts unchanged.
- Local new-session regression tests cover task/project/model changes, outgoing selection values, draft restore, asynchronous response ordering and narrow composer sizing. Real temporary Git repositories exercise heredoc commit capture. Live app/VoiceOver acceptance is not claimed by automated tests.
- Previously missed historical snapshots are not fabricated or backfilled; the heredoc fix applies to future executions.

## macOS 1.9.16 (build 76) · CLI/API 1.8.18 — 2026-11-12

### Added
- Automatic Git repository snapshots saved with each agent answer, compressed and restored with session history. No folder selection is required; non-Git work has no diff button.
- Right-hand diff inspector powered by Pierre server-side rendering, with Unified and Side-by-side layouts and automatic system appearance.
- Clean repositories can show the latest commit when it matches observed agent execution in the current or immediately previous session run; unrelated user commits are not inferred from author or time.

### Fixed
- Backend-bound authentication snapshots prevent credential/URL races; commit detection avoids exponential regex backtracking and provenance persistence has a bounded deadline.
- Compact chat composer menus remain usable beside the diff inspector; symlinked project roots retain verifiable identities across client/server capture.
- Side-by-side horizontal scrolling stays inside the old/new code panes instead of moving the page into blank space. Diff banners match the message column width.
- Git capture honors validated execution directories, includes staged/unstaged and eligible untracked changes, and preserves each final answer's immutable snapshot identity.
- Rendering runs in bounded, terminable workers so syntax highlighting cannot stall the API event loop. Authenticated snapshots are owner/session scoped, script-free, and isolated in the macOS WebView.

### Release scope and compatibility
- macOS 15+, universal Apple Silicon/Intel distribution. CLI and API are 1.8.18 and require Node 22+; Pierre is installed in both runtime packages.
- Windows version and artifact remain unchanged. Working-tree snapshots may include pre-existing edits; binary content and sensitive filename patterns are excluded or summarized. Commit attribution is conservative under concurrent writers.
- No app/E2E launch was performed by the release agent; the user handles UI acceptance. See docs/git-session-diffs.md for capture and rendering limits.

## macOS 1.9.15 (build 75) · CLI/API 1.8.17 — 2026-11-11

### Added
- Backend-owned Skills with authenticated management, deterministic Unicode keyword matching, match preview, and shared SQLite/PostgreSQL persistence.
- macOS Skills management with enabled/disabled state, revision-safe edits and deletes, and live application feedback.
- CLI `skills` commands for management and preview; no new CLI agent runner.

### Fixed
- Skills apply through temporary user-level context only; running turns retain immutable snapshots. Tool permissions and persisted history are unchanged.
- Saved skill instructions render as Markdown. Draft navigation offers Save, Discard or Cancel; editor sessions have isolated undo history.
- Compact, screen-bounded Skills windows and scrollable fields keep Save/Cancel reachable on small displays.
- Authentication refreshes and queued chat connections stay bound to their subscription and backend; stale activations cannot restore cleared credentials.
- Session ownership is checked before admission, and persistence is subscription-scoped. Steering acknowledgements reach their sender; applied notices wait for provider acceptance.
- Removed redundant bold headings from progress milestones and duplicate VoiceOver prefixes.

### Release scope and compatibility
- **macOS app only:** universal Apple Silicon/Intel build, Developer ID signed, notarized and stapled. Requires macOS 15 or later, matching the existing Swift package deployment target; bundle/appcast metadata now declares that minimum accurately.
- **Windows:** existing source changes are retained, but no Windows version bump or new Windows artifact is released. The previously published Windows 1.21.2 ZIP remains unchanged; Windows runtime validation is still outstanding.
- CLI/API versions remain 1.8.17. CLI publication to npm and macOS CLI tarballs/Homebrew are included in this release.
- Skills sharing requires the same backend and identity. Keywords are literal phrases, not comma-separated alternatives. Independent installations do not synchronize.
- Back up databases before upgrade. Keep Skills table data when rolling code back. Conservative context budgeting can reject large skills on small-context models.

### Validation
- Prior integrated validation: 700 API tests (2 optional PostgreSQL tests skipped locally), 41 CLI tests, 258 Swift tests, 161 Windows platform-neutral tests; Windows cross-build only.
- The user tested the pre-release macOS app from this source branch. The signed 1.9.15 bundle was verified for signature, notarization, architectures and metadata without launching a second app instance. Windows runtime testing is not claimed.

Earlier release history: https://omnikeyai.ca/changelog
