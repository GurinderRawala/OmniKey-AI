# Windows agent feature parity

Implementation checklist for the Windows native client:

- [x] Diff wire protocol and filesystem/Git capture
- [x] Native Changes pill/drawer and saved diff viewer
- [x] Worktree discovery and cleanup-safe snapshots
- [x] GitHub/pull-request session card
- [x] Older-history pagination
- [x] Reading-position preservation and jump-to-latest
- [x] Rename and pin session controls

The Windows client follows the same server contracts as the macOS client. Diff payloads are bounded and validated before capture; snapshots contain patch text rather than references to mutable working-tree files, so saved changes remain viewable after a worktree is removed.

## Markdown editors

All editable multiline fields (chat, Skills, Task Instructions, scheduler prompts and MCP arguments/headers) use the established source editor plus a 30-DIP icon-only Markdown preview button overlaid inside the top-right corner (not in a separate row), backed by MdXaml/Nord. The preview is collapsed by default. The icon toggle retains its tooltip, accessible name and keyboard focus indication; the bordered Nord preview opens in an anchored popup and updates after a short debounce only while open. The popup dismisses on outside click or Escape without resizing the editor. A narrow right-side text inset keeps typing clear of the icon. The action remains visible but disabled for empty input, avoiding layout jumps. This restores the renderer used for assistant answers and for the previous Windows editor experience. The source TextBox remains authoritative, preserving caret, selection, undo, keyboard shortcuts and literal Markdown; the preview covers headings, paragraphs, lists, links, inline/fenced code, tables and blockquotes in the current light/dark theme resources.

TextBox clear buttons are disabled through the shared WPF-UI-based style; selecting and deleting text still works normally. Sent user messages use the same Markdown renderer as assistant answers, while copying retains the original Markdown source.

## Discoverable session metadata

Each sidebar row has a persistent three-dot actions button exposing the same Rename, Pin/Unpin and Delete commands as its context menu. Skill notices are shown directly on assistant turns, outside collapsed Thinking details, including complete sanitized skill names and warning/blocked states. The GitHub button opens an anchored dismissible card with repository, branch and a scrollable list of all session-evidenced PRs; it never guesses unrelated PR associations.

## Live changes and progress

Windows now mirrors the macOS data flow: filesystem turn baselines start a bounded live tracker, captures reconcile every two seconds and at shell-tool boundaries, and a revisioned in-turn card updates without navigation. The server-provided saved session diff replaces the live card at final completion and remains available in history. Partial, empty, loading, error and completed states are explicit.

Progress prose is sanitized/redacted and rendered as persistent milestone paragraphs. Shell, web, MCP and image activity is grouped behind one keyboard-accessible disclosure whose label follows the latest tool and state. Repository/PR discovery is stable during a running turn and refreshes once after completion; its anchored button lives at the right end of the top bar.

## Agent chat presentation

Windows shows a separate thinking indicator from send until the first tool call (or final answer).
Reasoning and progress milestones remain visible in a chronological timeline alongside compact tool
rows. Expand a tool row to select/copy its details; expansion survives streaming refreshes. Skills,
changes, and final answers retain their dedicated views. Composer setup pickers wrap on their own
row above context/send controls so they do not compete for width on smaller windows.

Progress presentation accepts both tagged summaries and the plain-text prose actually emitted by
our API (including replayed history), with the same redaction and length cap. A reader following
the latest message stays at the bottom when streaming replaces the assistant row; layout growth
and nested tool-view scroll events do not change that intent. Scrolling up or loading older history
pauses following until the reader returns to the bottom or chooses Jump to latest.

The sidebar marks the selected session separately from running sessions. Session and group headers
show a running ring using per-session state, so background runs remain discoverable even in a
collapsed group. Tool disclosures use a lighter surface and a running spinner that stops when the
tool completes or the turn stops.
