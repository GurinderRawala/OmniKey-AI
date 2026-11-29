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

Chat, Skills instructions, and Task Instructions now use a native inline Markdown editor rather than a separate preview. It reuses AvalonEdit 6.3.0.90 (MIT; already shipped transitively by MdXaml) for editing, selection, undo, IME, wrapping, and accessibility, and the existing Markdig parser for precise Markdown spans. Bold, italic, headings, links and code are styled in the input; supported source markers are hidden outside the caret line and revealed for editing/selection. Raw Markdown remains the source of truth. Sent answers still use MdXaml/Nord.

Library research: https://github.com/icsharpcode/AvalonEdit and its built-in MarkDownWithFontSize highlighting demonstrate native inline text styling, but do not hide source markers. The adapter uses AvalonEdit's documented line transformers/element generators with Markdig rather than implementing a new text editor or introducing a web runtime. The macOS reference is MarkdownTextEditor.swift (MarkdownEngine) and SessionGitHubCard.swift. Complex tables and fenced-code layout remain source-oriented on Windows; this does not claim pixel-identical MarkdownEngine rendering.

## Discoverable session metadata

Each sidebar row has a persistent three-dot actions button exposing the same Rename, Pin/Unpin and Delete commands as its context menu. Skill notices are shown directly on assistant turns, outside collapsed Thinking details, including complete sanitized skill names and warning/blocked states. The GitHub button opens an anchored dismissible card with repository, branch and a scrollable list of all session-evidenced PRs; it never guesses unrelated PR associations.
