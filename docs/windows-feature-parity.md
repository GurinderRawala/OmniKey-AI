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

Chat, Skills instructions, and Task Instructions use the established source editor plus an explicit top-aligned Preview Markdown button backed by MdXaml/Nord. The preview is collapsed by default. A compact, fixed-label toggle sits above the editor; the bordered Nord preview panel shares its alignment and updates after a short debounce only while open. The action remains visible but disabled for empty input, avoiding layout jumps. This restores the renderer used for assistant answers and for the previous Windows editor experience. The source TextBox remains authoritative, preserving caret, selection, undo, keyboard shortcuts and literal Markdown; the preview covers headings, paragraphs, lists, links, inline/fenced code, tables and blockquotes in the current light/dark theme resources.

## Discoverable session metadata

Each sidebar row has a persistent three-dot actions button exposing the same Rename, Pin/Unpin and Delete commands as its context menu. Skill notices are shown directly on assistant turns, outside collapsed Thinking details, including complete sanitized skill names and warning/blocked states. The GitHub button opens an anchored dismissible card with repository, branch and a scrollable list of all session-evidenced PRs; it never guesses unrelated PR associations.

## Live changes and progress

Windows now mirrors the macOS data flow: filesystem turn baselines start a bounded live tracker, captures reconcile every two seconds and at shell-tool boundaries, and a revisioned in-turn card updates without navigation. The server-provided saved session diff replaces the live card at final completion and remains available in history. Partial, empty, loading, error and completed states are explicit.

Progress prose is sanitized/redacted and rendered as persistent milestone paragraphs. Shell, web, MCP and image activity is grouped behind one keyboard-accessible disclosure whose label follows the latest tool and state. Repository/PR discovery is stable during a running turn and refreshes once after completion; its anchored button lives at the right end of the top bar.
