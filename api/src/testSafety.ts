import fs from 'fs';
import path from 'path';

export function isTestRuntime(): boolean {
  return process.env.VITEST === 'true' || process.env.NODE_ENV === 'test';
}

// Resolve existing ancestors too: a not-yet-created file can still escape
// through a symlinked directory. realpath also normalizes macOS /var aliases.
function canonicalPath(target: string, links = 0): string {
  if (links > 32) throw new Error('Unsafe test path: too many symbolic links');
  const absolute = path.resolve(target);
  // existsSync is false for dangling links, which must also be rejected.
  if (fs.lstatSync(absolute, { throwIfNoEntry: false })?.isSymbolicLink()) {
    return canonicalPath(
      path.resolve(path.dirname(absolute), fs.readlinkSync(absolute)),
      links + 1,
    );
  }
  if (fs.existsSync(absolute)) return fs.realpathSync(absolute);
  const parent = path.dirname(absolute);
  if (parent === absolute) throw new Error('Cannot resolve test path');
  return path.join(canonicalPath(parent, links), path.basename(absolute));
}

export function assertTestPath(target: string, purpose: string): void {
  if (!isTestRuntime()) return;
  if (target.split(/[\\/]/).includes('..')) {
    throw new Error(`Unsafe test ${purpose}: parent traversal is not permitted`);
  }
  const root = process.env.OMNIKEY_TEST_ROOT;
  if (!root || !fs.existsSync(root)) {
    throw new Error(`Unsafe test ${purpose}: isolated test setup is required`);
  }
  const relative = path.relative(fs.realpathSync(root), canonicalPath(target));
  if (
    !relative ||
    relative === '..' ||
    relative.startsWith(`..${path.sep}`) ||
    path.isAbsolute(relative)
  ) {
    throw new Error(`Unsafe test ${purpose}: path must stay inside OMNIKEY_TEST_ROOT`);
  }
}

export function assertTestDatabase(config: {
  isSelfHosted?: boolean;
  blockSaas?: boolean;
  sqlitePath?: string;
}): void {
  if (!isTestRuntime()) return;
  if (!config.isSelfHosted && config.blockSaas) return; // application uses :memory:
  if (!config.isSelfHosted) {
    throw new Error(
      'Unsafe test database: application PostgreSQL is disabled; use a disposable integration fixture',
    );
  }
  if (config.sqlitePath === ':memory:') return;
  if (!config.sqlitePath) throw new Error('Unsafe test database: explicit SQLite path required');
  assertTestPath(config.sqlitePath, 'database');
}
