# Pin restoration and compact Windows icons

Pinning still clears active group membership and keeps the session outside groups.
The backend now atomically stores a private `pinned_group_snapshot` containing the
prior name, description, description timestamp and grouping lock. Unpin restores
that snapshot and clears it. Repeated pins do not overwrite it. SQLite upgrades add
a nullable TEXT column; Postgres uses the existing schema synchronization path.
Owner-scoped transactional reads/writes serialize pin/unpin and guarded classifier
updates. A malformed saved snapshot fails without changing persisted pin state.

The PATCH response now includes authoritative groupName/groupDescription. Windows
adopts these on unpin; macOS refreshes its session list after successful metadata
writes. Existing clients remain API-compatible. No task-instruction snapshots or
last-active ordering change.

This needs backend 1.8.36 and the new desktop. An old backend is not sufficient:
1.8.34/1.8.35 explicitly erased membership. Already-erased groups cannot be reliably
reconstructed. Legacy pinned rows that still contain group information are repaired
without losing that information; already-empty old pins remain ungrouped on unpin.
No production database or running daemon was modified by development/tests.

The original Windows icon remains 16px; the new Omni Agent mark is 20px. The original app.ico is in TitleBar.Icon, not the
navigation rail. The Omni Agent vector mark is retained, with four units of internal
padding to avoid clipping. Existing colors/radii and wordmark text are unchanged.

Verification: 30 focused API tests passed, including real SQLite migration,
repeat/concurrent pins, rollback and restoration. Full workspace tests: 1,115 API
passed, 3 skipped; CLI tests passed. API type check and rendered Windows smoke
passed. These results do not certify the portable bundle built earlier in this
session; it predates this fix and must not be released as the corrected build.

Independent read-only Claude review confirmed transaction, snapshot and migration logic. Follow-up fixes add explicit 409 PIN_SNAPSHOT_INVALID without state changes and exercise Windows production JSON deserialization before applying restored membership. Final 457 Windows units and rendered smoke passed. macOS and PostgreSQL execution not run locally (Windows host); macOS CI remains required. Earlier signed artifacts remain superseded.
