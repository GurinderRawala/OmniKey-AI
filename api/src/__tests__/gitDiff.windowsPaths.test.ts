import { describe, expect, it } from 'vitest';
import {
  isSafeAbsolutePath,
  comparablePath,
  pathIsWithin,
  validateGitDiffResponse,
  validateGitBaselineResponse,
  validateGitTurnFinalResponse,
} from '../agent/gitDiff/contracts';
import {
  acceptDirectoryCandidate,
  literalScriptDirectories,
  projectContextDirectory,
  userInputDirectories,
} from '../agent/gitDiff/candidates';

describe('Windows diff workspace contract', () => {
  it.each(['C:\\Users\\dev\\repo', 'c:/Users/dev/repo', 'D:\\work\\repo with spaces'])(
    'accepts client-local drive path %s',
    (path) => {
      expect(isSafeAbsolutePath(path)).toBe(true);
      expect(acceptDirectoryCandidate(path)).not.toBeNull();
    },
  );
  it.each([
    'C:relative',
    'C:\\',
    '\\\\host\\share',
    '\\\\?\\C:\\repo',
    'C:\\work\\..\\secret',
    'C:/work/./repo',
    'C:/work/file:stream',
    'C:/work/name.',
    'C:/work/name ',
    'C:/work\u0000/file',
  ])('rejects unsafe path %s', (path) => expect(isSafeAbsolutePath(path)).toBe(false));
  it('normalizes separators/case for containment, not sibling prefixes or POSIX case', () => {
    expect(comparablePath('C:\\Work\\Repo\\')).toBe('c:/work/repo');
    expect(pathIsWithin('c:/WORK/repo/sub', 'C:\\Work\\Repo')).toBe(true);
    expect(pathIsWithin('C:/work/repo-other', 'C:/work/repo')).toBe(false);
    expect(comparablePath('/Users/Dev/Repo')).not.toBe(comparablePath('/users/dev/repo'));
    expect(acceptDirectoryCandidate('C:/Users/dev')).toBeNull();
  });
  it.each([
    "Set-Location 'C:\\work\\repo'; git status",
    'Set-Location -LiteralPath "C:\\work\\repo"\nGet-ChildItem',
    'cd C:\\work\\repo; git status',
    "# comment\nSet-Location -Path 'C:/work/repo'; git status",
  ])('recognizes literal PowerShell directory before mutation: %s', (script) => {
    expect(literalScriptDirectories(script)).toContain('C:/work/repo');
  });
  it.each([
    'Set-Location "$env:HOME\\repo"; git status',
    'Set-Location (Get-Location); git status',
    'if ($true) { Set-Location C:\\work\\repo }',
    'Set-Location "C:\\work\\$repo"; git status',
  ])('does not evaluate PowerShell %s', (script) =>
    expect(literalScriptDirectories(script)).toEqual([]),
  );
  it('extracts project context and path from prose without swallowing prose', () => {
    expect(
      projectContextDirectory(
        '<project_context>\nWorking directory: C:\\work\\repo with spaces\n</project_context>',
      ),
    ).toBe('C:/work/repo with spaces');
    expect(userInputDirectories('Fix C:\\work\\repo and continue')).toContain('C:/work/repo');
    expect(userInputDirectories('Fix "C:\\work\\repo with spaces" please')).toContain(
      'C:/work/repo with spaces',
    );
  });
  it('accepts Windows root in the snapshot validator', () => {
    expect(
      validateGitDiffResponse(
        {
          request_id: 'req',
          status: 'ok',
          repositories: [{ root: 'C:\\work\\repo', patch: 'patch' }],
        },
        { request_id: 'req', eligible_commits: [], candidate_paths: ['c:/WORK/repo'] },
      ).repositories,
    ).toHaveLength(1);
  });
  it('accepts a Windows baseline and its final snapshot end to end', () => {
    const now = Date.now();
    const baseline = {
      root: 'C:/work/repo',
      head: 'a'.repeat(40),
      capturedAt: new Date(now).toISOString(),
      source: 'before_tool' as const,
    };
    const captured = validateGitBaselineResponse(
      { request_id: 'b', status: 'ok', repositories: [], baselines: [baseline] },
      { request_id: 'b', candidate_paths: ['C:/work/repo'], baseline_source: 'before_tool' },
      { notBefore: now - 1000, now },
    );
    expect(captured.baselines).toHaveLength(1);
    const final = validateGitTurnFinalResponse(
      {
        request_id: 'f',
        status: 'ok',
        repositories: [
          {
            root: baseline.root,
            patch: 'diff --git a/a b/a\n--- a/a\n+++ b/a\n@@ -1 +1 @@\n-before\n+after\n',
            scope: 'turn',
            baselineHead: baseline.head,
            head: baseline.head,
            baselineCapturedAt: baseline.capturedAt,
            baselineSource: baseline.source,
          },
        ],
      },
      { request_id: 'f', candidate_paths: ['c:/WORK/repo'], baselines: captured.baselines },
    );
    expect(final.repositories).toHaveLength(1);
    expect(final.repositories[0].patch).toContain('+after');
  });
  it('rejects separator-only drive roots before normalization', () => {
    for (const root of ['c://', 'C:////', 'C:/\\']) expect(isSafeAbsolutePath(root)).toBe(false);
  });
  it('uses the containing folder for Windows file evidence', () => {
    expect(userInputDirectories('Edit C:/work/notes/readme.md')).toContain('C:/work/notes');
  });
});
