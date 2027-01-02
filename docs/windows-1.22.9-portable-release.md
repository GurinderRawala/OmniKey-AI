# HOLD: superseded artifact evidence

The signed bundles/hashes and launch checks below predate the requested 16px icon
and unpin-restoration fixes. They are historical evidence, not the current release
artifact. Rebuild and verify after backend 1.8.36 and these fixes are integrated.

# Windows 1.22.9 portable release

This release publishes only the Azure-signed win-x64 portable ZIP on GitHub.
Installer, full/delta nupkg and Velopack feed artifacts remain unpublished. Existing
managed-update release gates are not claimed complete. Production web download
metadata remains 1.22.8 until a separately verified promotion.

Extract the complete archive to a new user-owned folder. Exit the previous desktop
from its tray menu before launching `OmniKey AI.exe`. Do not overwrite running
binaries. User settings/credentials remain outside the application directory.
Do not restart or replace a daemon serving active sessions.

The portable UI explains manual replacement, links to this GitHub release, and
disables the automatic-update control once portable mode is detected. It does not
promise an available installer or seamless migration.

Verification observed:
- 457 Windows unit tests passed.
- Signed artifacts generated with existing pinned Velopack and Azure signing.
- Verification of signatures, publisher/timestamps, package identity and feed hashes
  passed locally. Only the portable ZIP is intended for public upload.
- Extracted launcher, updater and application signatures are Valid; application
  and launcher file versions are 1.22.9.0.
- Launched the extracted signed bundle with --wpfui-preview: responsive shell,
  Updates navigation, manual replacement guidance and disabled auto-update control
  verified via UI Automation. Closed only the owned test process afterwards.
- Preview intentionally avoids conflicting with the user's existing tray/hotkeys;
  this is not an installer upgrade, automatic-relaunch or hotkey test.

SHA256 of the signed portable ZIP:
3029DA912D0A90833A3F2A6894E6274C578F94D25F28FBE81CDB850C8A52EE53

Final user-requested placement: original app.ico at 16px in TitleBar.Icon, no icon in NavigationView.PaneHeader; Omni Agent mark is 20px with internal padding; wordmark text remains unchanged. Rendered pane-open and pane-closed tests pass, including ancestor clipping bounds.
