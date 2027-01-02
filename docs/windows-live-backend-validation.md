# Windows 1.22.9 live-backend release check

The user updated npm to 1.8.34 and restarted the Windows daemon. The opt-in smoke
uses the production Windows clients and current loopback configuration, without
updating packages, changing sessions/providers, sending chat, or restarting a daemon.

Run explicitly (not in normal CI):

```powershell
dotnet run --project windows.SmokeTests/OmniKey.Windows.SmokeTests.csproj --no-launch-profile -- --live-backend-readonly
```

Exit 0 means all exercised reads/metadata rendering succeeded with verified backend
ownership. Exit 2 means read-only client checks passed but backend ownership could
not be established; it is not a release pass. Exit 1 means a test failed. This does
not test installer transport, application update/restart, or provider requests.

## Observed results on the user's installation

- Installed CLI/package: 1.8.34. Listener on configured port 7071 is a Node child
  of the running OmniKey Windows service. Health returned status ok.
- Production Windows authentication succeeded. Providers, app settings, task
  templates, groups and 49 unique sessions loaded. No private content was logged.
- Pinned sessions have no group membership; production DTOs project into a
  duplicate-free sidebar and the live provider model is selected.
- Service-owned Node command line and executable path are unavailable to this
  non-administrator user. The backend identity probe therefore refuses to infer
  ownership from global npm alone. No elevation or alternate credential used.
- The actual Updates page renders Unknown for unverified installed/running backend
  versions and disables backend writes. The opt-in test exits 2 to preserve this gap.
- Production /windows/updates/releases.win.json returned HTTP 404.
- Production /windows/update returned HTTP 200 and Windows 1.22.8.

## Release decision

The backend is healthy and these read-only Windows integration checks passed, but
this is not a completed installer/update verification. Do not promote main into
release or advertise 1.22.9 yet: production Velopack feed/publication, backend
staging/runtime-version compatibility and controlled signed fresh-install/two-version
upgrade/tray-exit/relaunch tests remain unfinished. npm installation/restart did
not implement those missing features. Signing is not the blocker.

The existing portable app, user sessions/settings, and daemon remain untouched.
See windows-managed-updates-status.md for the full managed-update release gates.
