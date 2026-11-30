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

## Windows 1.22.0 changes inspector

Changes cards open an anchored right-hand panel in Agent Chat. Both live preview POSTs and saved snapshot GETs use the shared backend Pierre renderer and WebView2, with bounded HTTP reads, session isolation, cancellation, retry and unified/split layouts. The final response uses the backend `suggestedFix` coverage field; incomplete saved snapshots do not remove a locally captured live patch. Local fallback is retained for this app session, while saved snapshots remain the history source after restart.

Update metadata: Windows 1.22.0, CLI/API 1.8.25. Production discovery is `https://getomnikey.com/windows/update` and bundle download is `https://getomnikey.com/windows/download`. The source/ZIP must be deployed together before public update verification can pass. Packaging follows `windows/build_release_zip.ps1`; this repository has no Windows Authenticode signing step.

<!-- Diff panel verification marker: remove after confirming Windows 1.22.0 live diff rendering. -->

Changes are opt-in: the embedded diff browser is not created until a Changes button is clicked.
Closing the panel or switching sessions disposes that browser; background updates cannot open it.
Sending a message appends transcript rows without clearing previously displayed content.
Task Instructions, Skills and Scheduled Jobs share the Task Instructions editor style and MarkdownInput;
Skills keeps its save/conflict validation and a bounded editing area inside its scrolling form.

Compact chat labels (session title, group, locked task instruction/project) normalize line breaks
and whitespace for display only. The original prompt, saved title, and editor text are preserved.
This prevents a multiline first message from turning the auto-height chat header into many lines
and displacing the transcript and composer when a new session starts.
