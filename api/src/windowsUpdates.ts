import { Router } from 'express';

// Pin a reviewed full package in the same deployment as the portable ZIP.
// Never use GitHub's "latest" URL, which also tracks CLI and macOS releases.
const full = {
  PackageId: 'OmniKeyDesktop',
  Version: '1.22.12',
  Type: 'Full',
  FileName: 'OmniKeyDesktop-1.22.12-full.nupkg',
  SHA1: 'D2EF00E334ABB8FFD0393808EB78F89AA6DABBE8',
  SHA256: 'F6A44FCA5A3CFBCA6830EC02FCEDB05CC50E10FCCCB226DC4E95EB389023E8F3',
  Size: 84472637,
  NotesMarkdown:
    '# Windows 1.22.12\n- Reopening OmniKey restores your existing window from the tray.\n- Pinned chats retain their project label. CLI/API 1.8.38 restores it after reload.\n- Show More reveals earlier progress summaries and script activities five at a time.\n- Opt in to npm downloads in Updates. Installation waits for the local Windows service to stop.',
};
export const WIN_VERSION = full.Version;
const releases = 'https://github.com/GurinderRawala/OmniKey-AI/releases/download/windows-v';
export const windowsUpdates = Router();

windowsUpdates.get('/installer', (_req, res) => {
  res.set('Cache-Control', 'no-store');
  res.redirect(302, `${releases}${WIN_VERSION}/OmniKeyDesktop-win-Setup.exe`);
});

windowsUpdates.get('/updates/releases.win.json', (_req, res) => {
  res.set('Cache-Control', 'no-store');
  res.json({ Assets: [full] });
});

// Keep in-flight downloads working when a new version is promoted.
// Only construct canonical full-package URLs under our Windows release tags.
windowsUpdates.get('/updates/:name', (req, res) => {
  const match = /^OmniKeyDesktop-([0-9]+\.[0-9]+\.[0-9]+)-full\.nupkg$/i.exec(req.params.name);
  if (!match) {
    res.sendStatus(404);
    return;
  }
  const version = match[1];
  res.redirect(302, `${releases}${version}/OmniKeyDesktop-${version}-full.nupkg`);
});
