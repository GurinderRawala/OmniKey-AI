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

Chat, Skills instructions, and Task Instructions keep their normal Markdown source editors and show a collapsible live preview below the input. The preview uses the same MdXaml/Nord renderer as chat answers and is debounced while typing. Source text, selection, undo, keyboard shortcuts, and model identifiers are unchanged. Custom model labels no longer add a `Custom:` prefix.
