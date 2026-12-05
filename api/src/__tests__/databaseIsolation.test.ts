import fs from 'fs';
import os from 'os';
import path from 'path';
import { execFile } from 'child_process';
import { promisify } from 'util';
import { Sequelize } from 'sequelize';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { assertTestPath } from '../testSafety';

afterEach(() => {
  vi.unstubAllEnvs();
  vi.resetModules();
});

describe('database test isolation', () => {
  it.each(['true', 'false'])(
    'ignores inherited live targets (IS_SELF_HOSTED=%s) before imports',
    async (selfHosted) => {
      // This deliberately lives OUTSIDE the worker sandbox, like a user's data.
      const fixture = fs.mkdtempSync(path.join(os.tmpdir(), 'omnikey-sentinel-'));
      const database = path.join(fixture, 'live.sqlite');
      const localConfig = path.join(fixture, 'config.json');
      const sentinel = new Sequelize({ dialect: 'sqlite', storage: database, logging: false });
      let closed = false;
      try {
        await sentinel.query('CREATE TABLE agent_sessions (id TEXT PRIMARY KEY, title TEXT)');
        await sentinel.query("INSERT INTO agent_sessions VALUES ('keep-me', 'untouched session')");
        await sentinel.close();
        closed = true;
        fs.writeFileSync(
          localConfig,
          JSON.stringify({
            SQLITE_PATH: database,
            OPENAI_API_KEY: 'real-config-key-must-not-load',
            OMNIKEY_LOCAL_CONFIG_SENTINEL: 'must-not-load',
          }),
        );
        fs.writeFileSync(path.join(fixture, '.env'), 'OMNIKEY_DOTENV_SENTINEL=must-not-load\n');
        const before = fs.readFileSync(database);
        const configBefore = fs.readFileSync(localConfig);
        const apiRoot = path.resolve(__dirname, '../..');
        const vitest = path.join(
          path.dirname(require.resolve('vitest/package.json')),
          'vitest.mjs',
        );
        // Exercise the real runner/setup order, not a mock of the setup function.
        await promisify(execFile)(
          process.execPath,
          [
            vitest,
            'run',
            '--config',
            path.join(apiRoot, 'test/fixtures/isolation.config.ts'),
            '--maxWorkers=1',
          ],
          {
            cwd: fixture,
            timeout: 30000,
            env: {
              ...process.env,
              OMNIKEY_TEST_ROOT: fixture, // even an inherited test root is replaced
              OMNIKEY_CONFIG_PATH: localConfig,
              SQLITE_PATH: database,
              DATABASE_URL: 'postgres://production:secret@127.0.0.1:1/live',
              IS_SELF_HOSTED: selfHosted,
              OPENAI_API_KEY: 'inherited-key-must-not-load',
              OMNIKEY_ISOLATION_SENTINEL: database,
            },
          },
        );
        expect(fs.readFileSync(database)).toEqual(before);
        expect(fs.readFileSync(localConfig)).toEqual(configBefore);
      } finally {
        if (!closed) await sentinel.close();
        fs.rmSync(fixture, { recursive: true, force: true });
      }
    },
    40000,
  );

  it('refuses application DB imports without the isolated setup', async () => {
    vi.stubEnv('OMNIKEY_TEST_ROOT', undefined);
    await expect(import('../db')).rejects.toThrow('isolated test setup is required');
  });

  it('refuses a SQLite path outside the sandbox even after setup', async () => {
    vi.stubEnv('SQLITE_PATH', path.join(os.tmpdir(), 'never-open-this.sqlite'));
    await expect(import('../db')).rejects.toThrow('Unsafe test database');
  });

  it('refuses fallback to the real home database when SQLITE_PATH is removed', async () => {
    vi.stubEnv('SQLITE_PATH', undefined);
    await expect(import('../db')).rejects.toThrow('Unsafe test database');
  });

  it('refuses the application PostgreSQL URL even after setup', async () => {
    vi.stubEnv('IS_SELF_HOSTED', 'false');
    vi.stubEnv('DATABASE_URL', 'postgres://production:secret@127.0.0.1:1/live');
    await expect(import('../db')).rejects.toThrow('application PostgreSQL is disabled');
  });

  it('refuses config outside the sandbox', async () => {
    vi.stubEnv('OMNIKEY_CONFIG_PATH', path.join(os.tmpdir(), 'never-read-this.json'));
    await expect(import('../config')).rejects.toThrow('Unsafe test local config');
  });

  it.each([
    ['true', 'production'],
    ['false', 'test'],
  ])('guards either test marker (VITEST=%s, NODE_ENV=%s)', (vitest, nodeEnv) => {
    vi.stubEnv('VITEST', vitest);
    vi.stubEnv('NODE_ENV', nodeEnv);
    vi.stubEnv('OMNIKEY_TEST_ROOT', undefined);
    expect(() => assertTestPath('/never-open-this.sqlite', 'database')).toThrow(
      'isolated test setup',
    );
  });

  it('rejects traversal and symlink escapes, including files not yet created', () => {
    const root = process.env.OMNIKEY_TEST_ROOT!;
    expect(() => assertTestPath(path.join(root, '..', 'outside.sqlite'), 'database')).toThrow();
    const link = path.join(root, 'escape');
    fs.symlinkSync(os.tmpdir(), link, process.platform === 'win32' ? 'junction' : 'dir');
    expect(() => assertTestPath(path.join(link, 'not-created.sqlite'), 'database')).toThrow();
    expect(() => assertTestPath(`${link}/../config.json`, 'local config')).toThrow(
      'parent traversal',
    );
    fs.unlinkSync(link);
    fs.symlinkSync(
      path.join(os.tmpdir(), 'not-created-directory'),
      link,
      process.platform === 'win32' ? 'junction' : 'dir',
    );
    expect(() => assertTestPath(path.join(link, 'not-created.sqlite'), 'database')).toThrow();
    fs.unlinkSync(link);
    expect(() =>
      assertTestPath(path.join(root, 'nested', 'safe.sqlite'), 'database'),
    ).not.toThrow();
  });
});
