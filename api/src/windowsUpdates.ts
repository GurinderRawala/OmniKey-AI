import { Router } from 'express';

// Pin a reviewed full package in the same deployment as the portable ZIP.
// Never use GitHub's "latest" URL, which also tracks CLI and macOS releases.
const full = {
  PackageId: 'OmniKeyDesktop',
  Version: '1.22.11',
  Type: 'Full',
  FileName: 'OmniKeyDesktop-1.22.11-full.nupkg',
  SHA1: '52E7691CC81404F86497F2261CC541B140EEB95F',
  SHA256: '6653FDFB219F73D91DC1BC5E910ABFC263F7C80C4D8193E763B8A264E6E4C0EB',
  Size: 84424478,
  NotesMarkdown:
    '# Windows 1.22.11\n- Install once with the signed Windows x64 Setup to receive desktop updates.\n- Open Updates to check now or opt in to automatic updates. Drafts, active work and open editors defer restarts.\n- The desktop verifies cached packages before applying them. Backend updates remain separate.',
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
