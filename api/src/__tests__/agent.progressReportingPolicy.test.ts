import { expect, it } from 'vitest';
import { ProgressReportingPolicy } from '../agent/agentServer/progressReportingPolicy';
import { REPORT_PROGRESS_TOOL } from '../agent/agentServer/progressSummary';
const tools = [
  REPORT_PROGRESS_TOOL,
  { name: 'shell_script', description: 'Run work', parameters: { type: 'object', properties: {} } },
];
it.each(['openai', 'anthropic'])('bounds silent work for %s without retry loops', (provider) => {
  const policy = new ProgressReportingPolicy(() => 0);
  for (let i = 0; i < 7; i++) {
    policy.completedWork();
    expect(policy.options(tools, provider, false).toolChoice).toBeUndefined();
  }
  policy.completedWork();
  const request = policy.options(tools, provider, false);
  expect(request.toolChoice).toBe('report_progress');
  expect(request.tools?.map((t) => t.name)).toEqual(['report_progress', 'shell_script']);
  expect(policy.options(tools, provider, false).toolChoice).toBeUndefined();
  expect(policy.options(tools, provider, false).tools).toHaveLength(2);
});
it('keeps recent reports in request tools independently of compacted history', () => {
  const policy = new ProgressReportingPolicy();
  policy.add('The failure is in history hydration.');
  expect(policy.options(tools, 'openai', false).tools?.[0].description).toContain(
    'The failure is in history hydration.',
  );
  expect(policy.options(tools, 'openai', false).tools?.[0].description).toContain('Do not restate');
  expect(policy.has('THE FAILURE IS IN HISTORY HYDRATION.')).toBe(true);
  expect(policy.has('The failure is fixed in history hydration.')).toBe(false);
});
it('requests a report after elapsed silence only once completed work exists', () => {
  let now = 0;
  const policy = new ProgressReportingPolicy(() => now);
  now = 90_000;
  expect(policy.options(tools, 'openai', false).toolChoice).toBeUndefined();
  policy.completedWork();
  expect(policy.options(tools, 'openai', false).toolChoice).toBe('report_progress');
  policy.add('Checked the status; the build is pending.');
  policy.completedWork();
  expect(policy.options(tools, 'openai', false).toolChoice).toBeUndefined();
});
it('does not force reports in cron, unsupported providers, or without the tool', () => {
  const policy = new ProgressReportingPolicy(() => 0);
  for (let i = 0; i < 8; i++) policy.completedWork();
  expect(policy.options(tools, 'openai', true).toolChoice).toBeUndefined();
  expect(policy.options(tools, 'gemini', false).toolChoice).toBeUndefined();
  expect(policy.options(tools.slice(1), 'openai', false).toolChoice).toBeUndefined();
});

it('counts work after a report for elapsed silence without counting it as a silent round', () => {
  let now = 0;
  const policy = new ProgressReportingPolicy(() => now);
  policy.add('Starting the build.');
  now = 120_000;
  policy.completedWork(false);
  expect(policy.options(tools, 'anthropic', false).toolChoice).toBe('report_progress');
  expect(policy.options(tools, 'anthropic', false).toolChoice).toBeUndefined();
  policy.completedWork(false);
  policy.add('Build completed.');
  now += 120_000;
  expect(policy.options(tools, 'anthropic', false).toolChoice).toBeUndefined();
});
