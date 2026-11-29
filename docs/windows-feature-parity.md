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

All six multiline inputs (chat, Skills, Task Instructions, scheduler prompts and MCP arguments/headers) use the shared AvalonEdit-based MarkdownInput with the existing Markdig parser. There is no preview button, popup, or extra preview row. Headings, emphasis, strikethrough, links, quotes and code are formatted in the editable source surface. Markdown delimiters and table/list source text remain editable; this is not a destructive rich-text conversion.

Formatting commits after a newline (Enter in instruction fields, Shift+Enter in chat), multiline paste, or leaving the editor. A 180 ms debounce restarts if typing continues. Formatting offsets track document edits; typing, selection and caret movement do not clear and reapply styling. The document and undo history are never replaced for presentation changes. IME composition defers pending formatting until composition completes.

Chat keeps Enter-to-send and Shift+Enter-to-insert-newline. Sent messages still render through MdXaml, and copying returns the original Markdown. TextBox clear buttons remain disabled. The editor inherits theme foreground/font resources and keeps its two-way source binding and disabled-during-save behavior.

## Discoverable session metadata

Each sidebar row has a persistent three-dot actions button exposing the same Rename, Pin/Unpin and Delete commands as its context menu. Skill notices are shown directly on assistant turns, outside collapsed Thinking details, including complete sanitized skill names and warning/blocked states. The GitHub button opens an anchored dismissible card with repository, branch and a scrollable list of all session-evidenced PRs; it never guesses unrelated PR associations.

## Live changes and progress

Windows now mirrors the macOS data flow: filesystem turn baselines start a bounded live tracker, captures reconcile every two seconds and at shell-tool boundaries, and a revisioned in-turn card updates without navigation. The server-provided saved session diff replaces the live card at final completion and remains available in history. Partial, empty, loading, error and completed states are explicit.

Progress prose is sanitized/redacted and rendered as persistent milestone paragraphs. Shell, web, MCP and image activity is grouped behind one keyboard-accessible disclosure whose label follows the latest tool and state. Repository/PR discovery is stable during a running turn and refreshes once after completion; its anchored button lives at the right end of the top bar.
