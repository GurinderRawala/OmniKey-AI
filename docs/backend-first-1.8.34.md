# Backend-first release: npm 1.8.34

Publish the rebuilt omnikey-cli package (CLI, API bundle and Telegram bundle) from
main first. API and CLI package versions are both 1.8.34. Windows source remains
an unpublished 1.22.9 candidate, while WIN_VERSION deliberately stays at 1.22.8
so installed clients are not prompted to fetch an unavailable Windows release.

Do not promote main into release, replace Windows downloads, publish installer
assets, or restart the user's daemon during this stage. The user will update npm
and explicitly restart the daemon when idle, then desktop integration testing
can proceed against that installation. The unfinished updater production gates
remain documented in windows-managed-updates-status.md.

Verification: frozen-lockfile installation and complete Turbo build passed.
The 1.8.34 tarball installed into an isolated consumer; verify-cli-bundle confirmed
CLI version, dependencies, native sqlite3 and bounded symlinks. Installed backend
inspection confirmed current pin fixes and held Windows 1.22.8 metadata. Earlier
implementation evidence is recorded in the candidate/status documents; final CI
must pass before merge. npm publication is performed by publish-cli.yaml on main.
