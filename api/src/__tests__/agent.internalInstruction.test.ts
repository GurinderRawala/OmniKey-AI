import { expect, it } from 'vitest';
import { ToolProgressGuard } from '../agent/agentServer/toolProgressGuard';
import { buildTranscript } from '../agent/agentServer/transcript';
import { stripProviderMetadata } from '../agent/gitDiff/providerMetadata';

it('hides actual timeout recovery and future marked instructions without losing assistant progress', () => {
  const guard = new ToolProgressGuard();
  guard.afterRound(
    [{ id: 's', name: 'shell_script', arguments: {} }],
    [{ result: 'COMMAND ERROR: timed out', timedOut: true }],
  );
  const content = guard.takeRecoveryPrompt()!;
  expect(content).toContain('A command timed out');
  const history = [
    { role: 'user' as const, content: '<user_input>Continue</user_input>' },
    { role: 'user' as const, content },
    { role: 'user' as const, content: 'Future recovery', internal_instruction: true },
    { role: 'assistant' as const, content: '<final_answer>Finished</final_answer>' },
  ];
  expect(buildTranscript(history).map((m) => [m.role, m.text])).toEqual([
    ['user', 'Continue'],
    ['assistant', 'Finished'],
  ]);
  const request = stripProviderMetadata(history);
  expect(request[2]).toEqual({ role: 'user', content: 'Future recovery' });
  expect(history[2].internal_instruction).toBe(true);
});
