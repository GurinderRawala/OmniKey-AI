import { afterEach, expect, it, vi } from 'vitest';
import fs from 'fs';
afterEach(() => {
  vi.restoreAllMocks();
  vi.resetModules();
});
it('captures package version at import rather than reporting replaced disk files', async () => {
  vi.resetModules();
  const read = vi
    .spyOn(fs, 'readFileSync')
    .mockReturnValue(JSON.stringify({ name: 'omnikey-cli', version: '1.8.35' }));
  const { runtimeMetadata } = await import('../runtimeMetadata');
  read.mockReturnValue(JSON.stringify({ name: 'omnikey-cli', version: '1.8.36' }));
  expect(runtimeMetadata.packageVersion).toBe('1.8.35');
  expect(Object.isFrozen(runtimeMetadata)).toBe(true);
  expect(Object.isFrozen(runtimeMetadata.desktopProtocol)).toBe(true);
});
it('reports unknown instead of inventing a version for an unsupported package', async () => {
  vi.resetModules();
  vi.spyOn(fs, 'readFileSync').mockReturnValue(
    JSON.stringify({ name: 'unrelated', version: '1.2.3' }),
  );
  expect((await import('../runtimeMetadata')).runtimeMetadata.packageVersion).toBeNull();
});
