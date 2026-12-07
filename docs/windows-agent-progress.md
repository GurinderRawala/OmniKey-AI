# Windows public progress and history (PR #119 parity)

The audit used merged PR #119 (`3011dcde`) and its actual `toolLoop.ts`,
`progressSummary.ts`, `transcript.ts`, `transcriptStore.ts`, provider adapters,
and macOS history filtering. No AGENTS.md or CLAUDE.md exists in this checkout
or its applicable parent directories; CONTRIBUTING.md and DEVELOPMENT.md apply.

## Contract and fixes

- Accepted `report_progress` and eligible Anthropic `publicToolText` fallback
  arrive as the same unflagged agent text frame. Windows renders these through
  its existing assistant milestone timeline, not as user input or completion.
- Tool flags/activity metadata take precedence over progress. Tool results
  containing protocol examples must not execute commands or end the turn.
  Shell-adjacent untagged text is not inferred to be public progress; explicit
  legacy progress tags are supported. Reasoning wrappers are not public text.
- The backend replays accepted reports (not tool arguments) as `agentReasoning`.
  Windows preserves activity metadata to distinguish legacy generic tool blocks,
  filters exact recovery prefixes, and accepts mixed flat/typed history.
- `internal_instruction` is normally consumed by the backend transcript builder,
  not forwarded by the current history route. Windows also honors it when present
  and matches the backend's nine case-sensitive, leading-whitespace-tolerant
  legacy prefixes only for older flat payloads. Normalized typed/paginated user
  text has already been classified by the backend and is never reclassified
  from its wording alone. The backend rebuilds affected normalized caches on read;
  Windows never edits stored sessions. Terminal feedback is assistant activity.
- Snapshot generations prevent late HTTP loads from overwriting newer turns.
  Reopening replaces rather than appends saved milestones; an incomplete saved
  snapshot cannot erase an unsaved local tail. Existing older-page persisted-ID
  suppression remains in place. Progress deduplication is scoped to a turn or
  assistant message, not the whole session.
- Chat and job history share the same platform-neutral parser/hydrator. Tests
  link actual production message classes instead of former test substitutes.

## Backend limitation

GPT-6.1 Sol can make many tool calls without `report_progress` or public text.
Windows cannot display a milestone the backend never generated. Tool activity
and existing thinking state remain visible, but no milestone is fabricated.
This change adds neither a provider reporting policy nor backend prompts.

## Verification and isolation

Run `dotnet build windows/OmniKey.Windows.csproj --nologo` and
`dotnet test windows.Tests/OmniKey.Windows.Tests.csproj --nologo`.
Tests use in-memory provider-wire fixtures and disposable temporary history
storage, never production API/provider instances, databases, config or journals.
The production parser, router, hydration and reconciliation are exercised.

On macOS, the Windows app can be cross-built, and linked platform-neutral tests
can execute. WPF rendering, Windows WebSocket/shell integration and Windows smoke
execution cannot be validated there. Existing CI runs Windows build, WPF smoke
and contract tests on `windows-latest`; native runtime verification remains
necessary. No running application or daemon is restarted or replaced.

### Local audit results

- App cross-build: succeeded, zero warnings/errors (.NET SDK 10.0.403, macOS arm64).
- Focused progress/history/router checks: 71 passed.
- Full Windows contract suite: 351 passed, 11 failed. All 11 failures also occur
  on an untouched `a3a3905` main worktree (323 passed, 11 failed). The identical
  failures are in GitDiffCollectorTests (7), DiffWorkspaceRegistrationTests (2),
  DiffCaptureIsolationTests (1), and ReleaseReviewTests (1).
- Native Windows/WPF smoke tests were not executed on the macOS host.


## Independent Claude CLI review follow-up

The independent read-only CLI review found four actionable issues, now covered
by regressions: normalized user text must bypass legacy prefix/terminal heuristics;
local fallback must expire without resetting retained pagination; replayed MCP/generic
activity must not acquire shell labels; and sending must not invalidate an
in-flight older page. Local fallback now has a 15-second persistence grace and
normalizes the backend's `@omniagent` removal, ignores rejected steering as a
reconciliation anchor, and refreshes page metadata when adopting saved history. Retained local
tails keep their own pagination boundary to prevent duplicate older pages. Older pages use a separate snapshot-replacement generation.

Additional regressions exposed and fixed private reasoning wrappers around
progress tags, ID-bearing flat retries splitting into multiple answer bubbles,
and local transport errors preventing adoption of a saved answer. Local errors
carry display-only provenance rather than being recognized from vague wording.

Review-fix verification: focused suite 90 passed; full suite 370 passed with
exactly the same 11 main-baseline Git/diff failures (381 total); cross-build
succeeded with zero warnings/errors. Existing PR Windows CI passed before these
follow-up changes; new CI must validate the updated commit on native Windows.

Claude's follow-up also caught pagination-boundary drift when retaining a local
tail, legacy terminal labels, and user-only unpaginated normalized transcripts.
Those are fixed with conditional cursor adoption, terminal-specific mapping,
and recognition of the current backend's positional transcript-ID format.
