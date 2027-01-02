# Windows managed updates

Windows 1.22.11 introduces the signed per-user desktop channel. Install from
[Windows Setup](https://getomnikey.com/windows/installer). Save drafts and exit
the ZIP app from the tray first. Use the Start Menu entry and replace shortcuts
to old copies. In Updates, choose automatic download and restart or install each
release manually. The desktop checks on launch and every four hours. The daemon
has a separate lifecycle and the desktop never upgrades it automatically.

Setup uses %LOCALAPPDATA%\OmniKeyDesktop. The separate OmniKeyAI directory holds
update preferences and must stay outside the installation root. The legacy
/windows/download route remains a flat ZIP for scripts/install.ps1. See
[the release runbook](../scripts/release.md) for the feed and rollback procedure.

## Historical 1.22.9 candidate notes

The remainder records the earlier PR 148 investigation and its original gates.
It predates both the 1.22.9 portable release and the managed desktop channel.

This branch is a partial implementation. **Do not merge or publish it yet.**
Windows 1.22.9 is staged as an unpublished local candidate; production remains unchanged.
The npm/API package versions remain 1.8.33; no npm publication is staged by this candidate.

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

1. **Signing validated locally; unattended authentication open:** Azure Public Trust profile is active. An actual
   timestamped signing probe and local 1.22.8 installer/full package/portable ZIP
   have been produced. Authenticode validates the expected publisher. Local CLI
   authentication works; unattended release authentication still needs setup.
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
6. **Installer:** actual signed artifacts have been generated locally and all seven
   shipped executables, feed hashes/size, and package identities verified. Fresh
   installation, per-user runtime behavior, and two-version upgrade/relaunch tests
   have NOT been run. Do not publish these test candidates.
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

`windows/build_release_installer.ps1` requires an empty output directory and pinned
vpk 1.2.161. Choose exactly one signing mode:

- Certificate store: `-CertificateThumbprint <SHA1>` (valid code-signing identity
  with a private key, plus signtool on PATH).
- Azure: `-AzureSigningMetadataPath <metadata.json>` and
  `-ExpectedSignerSubject '<exact Windows-rendered subject>'`. This uses vpk's
  built-in Azure signing integration, including embedded signing tools. Authenticate
  Azure CLI in the packaging process environment first; never commit tokens.

The minimal Azure metadata contains Endpoint, CodeSigningAccountName and
CertificateProfileName. Use the official HTTPS regional endpoint and a Public Trust
profile. The expected subject must come from the independently verified profile,
not from the artifact being checked. Leaf certificates rotate, so Azure mode pins
that exact subject rather than a short-lived leaf thumbprint. Windows Authenticode
trust, code-signing EKU and a timestamp are required; there is no unsigned bypass.
A matching subject alone is not a substitute for selecting the authorized profile.

The script explicitly selects `--instLocation PerUser`, generates installer,
portable ZIP, full/delta packages and feed together, and accepts a prior release
directory for delta generation. It verifies feed hashes and size, package identity,
and setup plus all six executables in the pinned full/portable layouts, including
Update.exe. Third-party DLL signing remains Velopack's responsibility. It does not
publish. Real signing checks are distinct from mocked regression tests.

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
## Azure signing follow-up (local, not released)

- Subscription authentication and Azure signing token acquisition succeeded.
- Signing probe: signtool sign and verify /pa /all succeeded, zero warnings/errors.
- Real local 1.22.8 candidate: signed Setup.exe, full nupkg, portable ZIP and feed
  generated. Seven executable signatures, timestamps, exact publisher, package
  identity, SHA1/SHA256 and file size verified against the generated artifacts.
- All 430 Windows unit tests passed again after packaging integration.
- Expanded mocked artifact and builder regressions pass, including invalid
  metadata/endpoints, mixed modes, unexpected tool version, stale hashes/size,
  missing timestamp, wrong publisher/EKU and portable updater signatures.
- Independent restricted Claude session 3a3cc15d-299a-4513-aadd-0107b8ff1652
  reviewed packaging statically. It identified hash binding, portable updater
  coverage, malformed metadata diagnostics and missing builder tests; those are
  addressed. Its trust-model note is documented above: Authenticode trust and
  exact verified subject are enforced, without inventing a nonstandard EKU pin.
- No fresh install, upgrade, migration, production feed, merge or release is
  established by these checks. The backend/protocol/production gates remain open.

Follow-up review fixes: fixtures follow the project version, builder-helper
standalone execution is refused before writes, and every listed Full/Delta asset
is hash/size checked with missing/unlisted packages rejected. Regression and real
artifact verification passed again. The seven-signature verifier covers executable
entrypoints/updaters; first-party OmniKey DLL signatures are also checked in both
archives. Third-party DLL signature enumeration is not enforced by this verifier.


Final integrated Azure packaging run completed successfully (exit 0), including
post-packaging artifact verification. Independent Claude follow-up found no new
blocking packaging defects. This does not approve PR148 for release: the backend,
production-feed, fresh-install and controlled two-version upgrade gates remain.
