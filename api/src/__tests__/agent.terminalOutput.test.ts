import { describe, expect, it } from 'vitest';
import { buildShellToolResult } from '../agent/agentServer/terminalOutput';

describe('shell evidence preservation', () => {
  it.each([140, 251, 351])('preserves every line of a %i-line file read', (count) => {
    const source = Array.from(
      { length: count },
      (_, i) => `line ${i}: unchanged source or instruction content`,
    ).join('\n');
    expect(buildShellToolResult(source, false)).toBe(`TERMINAL OUTPUT:\n${source}`);
  });
  it('preserves long source lines and failed-command evidence without keywords', () => {
    const source = 'x'.repeat(20_000);
    expect(buildShellToolResult(source, true)).toBe(`COMMAND ERROR:\n${source}`);
  });
  it('bounds enormous output with an explicit omission notice', () => {
    const output = buildShellToolResult('start' + 'x'.repeat(100_000) + 'end', false);
    expect(output).toContain('chars of output omitted');
    expect(output).toContain('start');
    expect(output.endsWith('end')).toBe(true);
    expect(output.length).toBeLessThan(81_000);
  });
  it('still allows explicit lossy log filtering', () => {
    const output = buildShellToolResult(
      'noise\n'.repeat(100) + 'needle\n' + 'noise\n'.repeat(100),
      false,
      ['needle'],
    );
    expect(output).toContain('terminal output refined');
    expect(output).toContain('needle');
    expect(output).toContain('lines omitted');
  });
});
