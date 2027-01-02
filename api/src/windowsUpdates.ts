import { Router } from 'express';

// Pin a reviewed full package in the same deployment as the portable ZIP.
// Never use GitHub's "latest" URL, which also tracks CLI and macOS releases.
const full = {
  PackageId: 'OmniKeyDesktop',
  Version: '1.22.11',
  Type: 'Full',
  FileName: 'OmniKeyDesktop-1.22.11-full.nupkg',
  SHA1: 'B38ADC456AEC75ED1B8D7279A80E5E3B3821003B',
  SHA256: 'B801994800C9D1BCCC55C197844D1796AB6366B3785C3FBA68AD0A73AE2CCD87',
  Size: 84424366,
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
