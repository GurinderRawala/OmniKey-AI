import express from 'express';
import request from 'supertest';
import { describe, expect, it } from 'vitest';
import { WIN_VERSION, windowsUpdates } from '../windowsUpdates';

const app = express().use('/windows', windowsUpdates);
const root = 'https://github.com/GurinderRawala/OmniKey-AI/releases/download/windows-v';

describe('managed Windows releases', () => {
  it('serves the Velopack channel with full-package integrity metadata and stable downloads', async () => {
    const res = await request(app)
      .get('/windows/updates/releases.win.json?arch=x64&localVersion=1.22.10')
      .expect(200)
      .expect('Cache-Control', 'no-store');
    expect(res.body.Assets).toHaveLength(1);
    const asset = res.body.Assets[0];
    expect(asset).toMatchObject({
      PackageId: 'OmniKeyDesktop',
      Version: WIN_VERSION,
      Type: 'Full',
      FileName: `OmniKeyDesktop-${WIN_VERSION}-full.nupkg`,
    });
    expect(asset.SHA256).toMatch(/^[0-9A-F]{64}$/);
    expect(asset.SHA1).toMatch(/^[0-9A-F]{40}$/);
    expect(asset.Size).toBeGreaterThan(0);
    await request(app)
      .get('/windows/updates/' + asset.FileName)
      .expect(302)
      .expect('Location', root + WIN_VERSION + '/' + asset.FileName);
    await request(app)
      .get('/windows/installer')
      .expect(302)
      .expect('Location', root + WIN_VERSION + '/OmniKeyDesktop-win-Setup.exe');
  });
  it('retains versioned paths without forwarding arbitrary names or query parameters', async () => {
    await request(app)
      .get('/windows/updates/omnikeydesktop-1.22.10-full.nupkg?url=https://example.com')
      .expect(302)
      .expect('Location', root + '1.22.10/OmniKeyDesktop-1.22.10-full.nupkg');
    for (const name of [
      'Setup.exe',
      'Other-1.0.0-full.nupkg',
      '..%2Fsecret',
      'releases.osx.json',
    ]) {
      await request(app)
        .get('/windows/updates/' + name)
        .expect(404);
    }
  });
});
