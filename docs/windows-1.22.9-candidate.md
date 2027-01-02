# Windows 1.22.9 release candidate (not published)

Windows project/assembly/file versions are staged at 1.22.9. API WIN_VERSION remains at 1.22.8 during the backend-first npm 1.8.34 release.
The original app.ico is restored in NavigationView.PaneHeader, with rendered
visibility/source assertions. No icon/name was added to the title bar; no palette
or radius changes were made in this follow-up.

Four additional CodeRabbit findings were verified and fixed:
- Classification guard regression uses user history and asserts no classification
  query, so empty input cannot hide a missing pin/lock guard.
- Pin metadata writes explicitly include all supplied fields, preventing stale
  Sequelize instances from omitting group clears. Real SQLite tests cover both
  classification-before-read and classification-between-read/write orderings.
- Reload/unpin fixture updates every duplicate copy and asserts the retained row
  is unpinned/ungrouped outside the pinned section.
- A pinned active chat displays No project rather than the former selected group;
  existing ungrouped rows also show No project. Only pending sessions without a row retain the selection fallback.

Observed verification: 105 focused API tests passed (including a stale-null negative control); API TypeScript check passed;
432 Windows unit tests passed; full rendered Windows smoke passed after icon and
review fixes; signed candidate packaging and artifact-verifier regressions passed.

Azure-signed local artifacts: Setup.exe, portable ZIP, full nupkg and feed metadata.
Signatures/publisher/timestamps, package identity and advertised hashes verified.
These are candidate artifacts, not evidence of installation/upgrade success.

## Publication gates still open

Do not merge, advertise or publish this candidate as a working managed updater:
- BackendPackageUpdater.UpdateAsync still refuses writes; safe staging/activation
  and explicit running-daemon compatibility policy are unfinished.
- Production /windows/updates route and atomic asset publication are not implemented.
- Real fresh-install/two-version upgrade, settings preservation, tray exit/relaunch,
  failure/full fallback and ZIP migration are not yet verified.
- Final revision review and CI must pass, not merely earlier-commit checks.

See windows-managed-updates-status.md. Signing is working; this is not a certificate
blocker. Windows 1.22.9 has NOT been released. Existing production stays unchanged.

Independent restricted Claude review completed in session 0b821522-8099-458c-8caf-017b689c346a. The adjacent unpin project-chip issue was fixed and re-reviewed as resolved at code level. The reviewer ran no tests and did not certify release. Full workspace tests passed (1,092 API tests, 3 skips, CLI tests passed); the later negative control passed in the focused suite. Workspace production build and API type check passed. The refreshed signed candidate includes the final chip fix.
