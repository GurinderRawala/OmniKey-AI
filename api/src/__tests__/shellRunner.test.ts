import { afterEach, beforeEach, expect, it, vi } from 'vitest';
const mocks = vi.hoisted(() => ({ exec: vi.fn(), writeFile: vi.fn(), unlink: vi.fn() }));
vi.mock('child_process', () => ({
  exec: Object.assign(vi.fn(), { [Symbol.for('nodejs.util.promisify.custom')]: mocks.exec }),
}));
vi.mock('fs/promises', () => ({ writeFile: mocks.writeFile, unlink: mocks.unlink }));
import { runScript } from '../shellRunner';
beforeEach(() => {
  vi.useFakeTimers();
  mocks.exec.mockReset();
  mocks.writeFile.mockReset().mockResolvedValue(undefined);
  mocks.unlink.mockReset().mockResolvedValue(undefined);
});
afterEach(() => vi.useRealTimers());
it.each(['', 'progress'])(
  'reports a timeout independently of captured output %j',
  async (stdout) => {
    mocks.exec.mockImplementation(
      (_command, { signal }) =>
        new Promise((_resolve, reject) => {
          signal.addEventListener(
            'abort',
            () => reject(Object.assign(new Error('aborted'), { stdout })),
            { once: true },
          );
        }),
    );
    const pending = runScript('unused fixture');
    await vi.advanceTimersByTimeAsync(60_000);
    const result = await pending;
    expect(result).toMatchObject({ isError: true, timedOut: true });
    expect(result.output).toContain('timed out');
    if (stdout) expect(result.output).toContain(stdout);
    expect(mocks.unlink).toHaveBeenCalledOnce();
    expect(vi.getTimerCount()).toBe(0);
  },
);
it('does not mistake a failed command for a timeout', async () => {
  mocks.exec.mockRejectedValue(
    Object.assign(new Error('failed'), {
      stdout: 'failure details',
      killed: true,
      code: 'ERR_CHILD_PROCESS_STDIO_MAXBUFFER',
    }),
  );
  expect(await runScript('unused fixture')).toEqual({
    output: 'failure details',
    isError: true,
    timedOut: false,
  });
  expect(vi.getTimerCount()).toBe(0);
});
it('clears the deadline after a successful command', async () => {
  mocks.exec.mockResolvedValue({ stdout: 'ok', stderr: '' });
  expect(await runScript('unused fixture')).toEqual({
    output: 'ok',
    isError: false,
    timedOut: false,
  });
  expect(vi.getTimerCount()).toBe(0);
});
