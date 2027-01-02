# Appearance correction (latest user request)

The original pre-refresh colors and theme behavior are restored. No new colors
are introduced. Sidebar branding is now **Omni Agent** with a 20px mark; no name
or icon appears in the title bar. Updates has 20px rounded cards, an update
icon, and a spinner visible only during update operations. Pin and model fixes
remain unchanged. The earlier visual description and screenshots below are
historical and superseded by this correction.

Verification: 432 Windows unit tests passed; rendered WPF/WebView2 smoke passed,
including busy/idle spinner and card geometry checks; Release build passed.

# Windows session fixes and glass visual refresh (PR #148)

## Behavior

- Pinned sessions appear once, ahead of every group. A pin clears group name,
  description and description timestamp in the same persisted metadata update.
  An idempotent startup repair handles sessions pinned before this change.
- Unpinning leaves the chat explicitly ungrouped; it does not restore the former
  group or silently reclassify it. The grouping lock is retained. Existing saved
  task-instruction snapshots are not changed. Ordering remains last-active-first.
- Failed pin saves restore the previous pin and group fields.
- A successfully saved custom model immediately becomes the active model and is
  present in the selector. The prior model remains active on failure. Sending is
  disabled while the save is pending; the existing provider-model API persists the
  model used by the next turn, without restarting the daemon.
- Cached scheduled-job editors block restarts only while changed/loading; cancel
  restores saved fields and releases that cached blocker. Visible editor pages
  remain conservatively protected. Settings restart guidance names the Updates
  navigation path.
- Signing metadata validation rejects top-level arrays, including single-object
  arrays, before invoking the build tools.

## Visual implementation

An original orbital-bracket/spark mark and omniAgent wordmark use WPF vector paths
and live theme brushes (`Controls/OmniAgentBrand.xaml`). The shared palette supplies
layered navy/lavender glass surfaces, subtle borders, 16px cards and 10px compact
corners across chat, settings, editors, update notifications and dialogs. Menus and
tooltips share those colors. The composer retains its shadow and visible focus
ring; no per-message blur, transcript rendering or virtualization changes were made.

Mica is requested only when the OS supports it and system transparency is enabled.
Unsupported/transparency-off systems use opaque major surfaces; high contrast
uses system colors. Existing animation triggers respect ClientAreaAnimation. No
new looping animation, dependency, telemetry or background service was added.

## Verification

- Windows unit tests: 430 passed, 0 failed/skipped.
- Windows Release build: 0 warnings/errors.
- Rendered WPF/WebView2 smoke: passed, including pin top-placement/deduplication,
  reload/unpin, failed pin rollback, custom-model pending/success/failure and
  Send-command refresh, cached existing-job cancel, high-contrast branding and
  opaque fallback. Existing send/scroll/diff/update-notification smoke also passed.
- Layout exercised at 940x720, 1180x820 and 1440x900, with 100/125/150/200 percent
  layout transforms. These are layout-resilience tests, not physical mixed-DPI,
  per-monitor DPI transition or compositor-blur certification.
- Workspace tests: 1,090 API tests passed, 3 skipped; CLI tests passed.
- CLI test type checks and workspace lint passed (existing lint warnings remain).
- Workspace production build passed with the established Turbo graph using Git
  Bash and `--env-mode=loose` for its shell setting on Windows. API/CLI manifests
  and versions are unchanged; no publish is performed.
- Packaging artifact/builder regression suite passed, including the new array case.
- Changed TypeScript files pass Prettier. Repository-wide format:check still flags
  untouched baseline files; those were not reformatted.
- Full-suite Windows harness issues fixed narrowly: fixture glob separators,
  CRLF-sensitive blog expectations and closing an isolated SQLite test pool.

Independent restricted Claude session `2063c949-5723-4b86-9a83-1ade7fba2fc1`
reviewed the code and corrected screenshots. Valid findings (send-command refresh,
legacy pins, guarded grouping counts and screenshot compositing) were fixed and
rechecked. Its final follow-up found no code or visual blockers. It ran no tests;
all execution evidence above is lead-run.

## Screenshots

These are isolated fixtures, not real user conversations or provider calls.

![Dark chat](images/windows-glass/glass-chat-1180-1.png)
![Compact chat](images/windows-glass/glass-chat-940-1.png)
![Dark settings](images/windows-glass/settings-dark.png)
![Light settings](images/windows-glass/settings-light.png)
![High contrast](images/windows-glass/glass-chat-high-contrast.png)

The existing managed-updater production gates remain documented separately in
[windows-managed-updates-status.md](windows-managed-updates-status.md). This UI and
review follow-up does not certify an installer upgrade or publish a release.
