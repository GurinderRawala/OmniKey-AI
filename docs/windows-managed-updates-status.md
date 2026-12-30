# Windows managed updates — implementation status (not released)

This branch is a partial implementation. **Do not merge or publish it yet.**
Windows remains at 1.22.8; no release version is advertised for unfinished code.
The npm/API versions remain 1.8.33 because neither package has been changed.

## Implemented and locally exercised

- Velopack SDK and packaging CLI pinned to 1.2.161.
- Velopack startup hook runs before UI/tray initialization. Implicit startup apply
  is disabled so the application's restart gate controls application updates.
- Shared update lifecycle for discovery, download progress, retries, pending
  restarts, and graceful updater scheduling followed by desktop shutdown.
- Bottom notification differentiates desktop, backend, and combined updates.
  Dismissal is persisted; update actions remain on a dedicated Updates page.
- Old chat-sidebar banner and its unverified global npm action are removed.
- Automatic desktop updates are opt-in. Active chat/hotkey work, open dialogs,
  and unsent drafts block restarting. A persisted attempt marker limits loops.
- Backend inspection refuses to assume a PATH-resolved global npm package owns
  the local daemon. Installed version is separate from unknown running version.
- The previous portable ZIP packaging script remains available unchanged.

## Release blockers and unfinished work

1. **Signing:** no usable Windows code-signing certificate/private key exists in
   the current-user or machine certificate store. No signing service, signing
   repository secret, environment, or variable was found. Windows SDK signtool
   is not installed. Supply an authorized signing identity/service and tools;
   never disable verification or substitute a self-signed production identity.
2. **Backend updates:** `BackendPackageUpdater.UpdateAsync` deliberately refuses
   writes. Side-by-side package staging, verified bundle integrity/native modules,
   atomic activation on a user-authorized daemon restart, rollback, and real
   integration tests are still required. Existing NSSM services point straight
   at a package's backend-dist/index.js; overwriting that package while Node is
   running is unsafe. The backend auto-update control is disabled accordingly.
3. **Backend protocol:** current /health returns only status. Add a startup-captured
   running package version and explicit supported desktop-protocol range through
   an appropriate authenticated/local contract. Enforce it in real clients. The
   policy helper alone is not enforcement against the running daemon.
4. **Independent Claude review:** completed in a separate CLI 2.1.358 restricted
   read-only session after testing that outside-directory access is denied and no
   Write/shell tools are exposed. Its findings and resolutions are summarized below.
   This is static review, not signed-installer or runtime release certification.
5. **Production feed:** the client URL /windows/updates is reserved only in code.
   API/Docker routes, atomic artifact publication and previous-version retention
   are NOT implemented. Do not point production users at this branch.
6. **Installer:** the new script has syntax/negative-signing checks only. A real
   signed installer has NOT been produced, installed, or upgraded. Confirm per-user
   installation and retained portable output in the actual pinned packager.
7. **Remaining lifecycle verification:** safe settings-page edits/recovery,
   shutdown/tray exit, successful relaunch, network/invalid-package/interrupted
   download/full-package fallback, signature validation of package contents,
   single-instance/multiple-process coordination and settings/credential
   preservation need real two-version controlled-feed tests. UI smoke tests use
   a fake updater, not installer or download transport.
8. Bump Windows patch/project/API metadata together only once artifacts are ready.
   Follow scripts/release.md for PR review, main/release promotion and production
   deployment. npm/API changes also require synchronized package patch versions.

## Packaging entry point

`windows/build_release_installer.ps1` requires an explicit empty output directory,
certificate thumbprint and vpk executable, and accepts a prior release directory
for delta generation. It refuses a missing signing identity before building or
creating release output. It does not publish. Review and test the script with real
signing before treating its output as releasable.

## Proposed ZIP migration (not implemented or tested)

After a signed installer is available: finish active work, exit the old portable
app from its tray, run the per-user installer once, and launch the installed copy.
Keep existing user-profile settings/credentials; do not delete .omnikey. Verify
settings and shortcuts before removing the old ZIP copy. Do not advertise seamless
ZIP migration. The current migration button opens the existing download endpoint,
which still serves a ZIP; replace that link with verified installer/migration
content before release.

## Local evidence

- Baseline Windows unit suite: 394 passed.
- Updated Windows unit suite: 430 passed (36 new tests).
- Windows application build: succeeded with 0 warnings and 0 errors.
- Existing and expanded rendered WPF/WebView2 smoke suite: passed after fixing
  assembly-qualified icon resource and one-way read-only progress bindings.
- Expanded coverage includes Updates page, Windows-only/backend-only/combined
  bottom notifications, dismissal, retained controls and preference persistence.
- Five update UI screenshots captured in the task evidence directory.
- Packaging script PowerShell parser: passed.
- Missing certificate test: passed; no build or release output was created.
- API/CLI builds/tests/lint: not run; no API/CLI changes have been made.
- Independent Claude review completed; no CodeRabbit approval, merge or release has occurred.

## Follow-up: Settings version display and independent review

Settings > Check for updates now explicitly labels installed npm package, running
backend daemon, and latest npm package versions. A legacy daemon that does not
report its startup version remains Unknown; we never substitute the package on
disk. A registry failure preserves an already verified installed version.

Independent Claude session `3912cec9-0c88-4bd5-998d-98696191001c` reviewed a frozen
snapshot using only Read/Grep/Glob in CLI restricted mode. The boundary was first
verified with synthetic permitted/denied files, with no credential access or Write
tool. The reviewer ran no builds/tests; those remain lead-run evidence.

Findings addressed before this draft PR:
- Preserve installed package identity/version when registry fetch fails; add four
  production discovery-policy tests rather than only injected UI state.
- Do not show an update notification for discovery failure without a known release.
- Re-read preference values after failed persistence and disable the preference
  control while an error exists.
- Conservatively block desktop update restarts while Settings or setup is open.
- Handle a failed browser launch for the migration link without escaping the command.
- Throttle page-load checks while retaining explicit manual Retry.
- Guard late dispatcher callbacks and cancel desktop downloads on shutdown.
- Do not schedule a second updater if desktop shutdown fails after scheduling.
- Restore the automatic-attempt marker if no updater was scheduled.

Remaining reviewer observations are acknowledged draft limitations: backend writes
are intentionally blocked; protocol enforcement helper is not yet used against a
versioned running backend; old discovery helpers remain; disabled backend actions
are not a completed update experience. Real probe/Velopack/packaging and automatic
scheduler integration tests are still required before release.

Rendered follow-up: the real Settings page's hosted Updates frame was exercised
with an isolated fake updater, including separate installed/running/latest values,
unknown states, notification component cases, dismissal and persisted preference.
Five screenshots are retained under `docs/images/windows-managed-updates/`.
No production package, daemon, credential or automatic-update preference was changed.
## CodeRabbit follow-up (PR #148)

All six findings on commit 8d8395d were verified as valid and addressed:

1. Restore the available backend fixture after registry-failure coverage; require
   both view-model and rendered notification visibility, not only a title.
2. Verify the signed executable from `lib/app/OmniKey.Windows.exe` in the generated
   current-version full nupkg, not the unsigned publish input. This layout and
   temporary-copy signing were checked against the Velopack 1.2.161 source commit
   recorded in its NuGet metadata. Keep setup verification and fail closed on
   missing, invalid, or wrong-publisher payloads. Extract only the exact entry and
   clean the temporary verification directory on both success and failure.
3. Include the saved pre-hotkey draft in the restart blocker. The original bug was
   reproduced by clearing the hotkey selection while the original draft remained.
4. Require a known Windows release for Windows/combined notification titles.
   Failed discovery plus an available backend update remains backend-only; the
   Windows failure and Retry action stay available in Updates.
5. Distinguish restart deferral, failed launch, and scheduled apply. Clear the
   automatic-attempt marker only on deferral. Retain it after launch failure;
   manual retry stays available.
6. Protect all six editor/setup page types and track live cached editor models.
   Discover visible models automatically and capture outgoing models before
   navigation; canceled editors release their cached-state blocker. Protection
   remains deliberately conservative, including populated Task Instructions.

Local verification after fixes: all 430 unit tests passed; expanded WPF/WebView2
smoke passed, including actual visible backend-only notification, failed Windows
check title, saved hotkey draft, automatic-attempt/manual-retry behavior, and
visible/cached job, task instruction, Skills and MCP editor guards. Synthetic
packaged-artifact tests passed with mocked Authenticode responses; they exercise
payload selection, invalid/wrong-signer refusal, manifest errors and cleanup. The
packaging regression is included in Windows CI. This is not a real signed release
or proof of installer-upgrade success; the original production gates remain.