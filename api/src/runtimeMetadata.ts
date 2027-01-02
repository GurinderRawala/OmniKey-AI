import fs from 'fs';
import path from 'path';

// Evaluated once when the daemon imports this module, never per request. This
// resolves api/package.json in source/dist and cli/package.json in backend-dist.
function loadedPackageVersion(): string | null {
  try {
    const manifest = JSON.parse(
      fs.readFileSync(path.join(__dirname, '..', 'package.json'), 'utf8'),
    );
    return ['omnikey-cli', 'omnikey-ai-api'].includes(manifest.name) &&
      typeof manifest.version === 'string' &&
      /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/.test(manifest.version)
      ? manifest.version
      : null;
  } catch {
    return null;
  }
}
export const runtimeMetadata = Object.freeze({
  schemaVersion: 1,
  packageVersion: loadedPackageVersion(),
  desktopProtocol: Object.freeze({ minimum: 1, maximum: 1 }),
});
