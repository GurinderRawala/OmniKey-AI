import { buildTranscript } from '../agent/agentServer/transcript';
import type { AgentSendFn } from '../agent/types';
import { afterAll, beforeEach, describe, expect, it, vi } from 'vitest';

const mocks = vi.hoisted(() => {
  const log = {
    debug: vi.fn(),
    error: vi.fn(),
    info: vi.fn(),
    warn: vi.fn(),
    child: vi.fn(),
  };

  return {
    log,
    agentSession: {
      count: vi.fn(),
      destroy: vi.fn(),
      findAll: vi.fn(),
      findOne: vi.fn(),
      findOrCreate: vi.fn(),
      increment: vi.fn(),
      update: vi.fn(),
    },
    complete: vi.fn(),
    activateMcpServerForSubscription: vi.fn(),
    executeTool: vi.fn(),
    getMcpToolsForSubscription: vi.fn(),
    getAgentSettings: vi.fn(),
    replaceNormalizedTranscript: vi.fn(),
    runScript: vi.fn(),
  };
});

mocks.log.child.mockReturnValue(mocks.log);

vi.mock('../logger', () => ({ logger: mocks.log }));

vi.mock('../models/agentSession', () => ({
  AgentSession: mocks.agentSession,
}));

vi.mock('../models/subscription', () => ({
  Subscription: { increment: vi.fn() },
}));

vi.mock('../models/subscriptionUsage', () => ({
  SubscriptionUsage: { create: vi.fn() },
}));

vi.mock('../agent/agentPrompts', () => ({
  getAgentPrompt: vi.fn(() => 'system prompt'),
}));

vi.mock('../agentSettingsStore', () => ({
  getAgentSettings: mocks.getAgentSettings,
  selectedAgentModelForProvider: vi.fn(() => 'test-model'),
}));

vi.mock('../agent/mcpPromptCache', () => ({
  getPromptMcpsForSubscription: vi.fn(async () => []),
}));

vi.mock('../agent/mcpRuntime', () => ({
  CONNECT_MCP_TOOL_NAME: 'connect_mcp',
  MCP_TOOL_PREFIX: 'mcp__',
  activateMcpServerForSubscription: mocks.activateMcpServerForSubscription,
  executeMcpTool: vi.fn(),
  getMcpToolsForSubscription: mocks.getMcpToolsForSubscription,
}));

vi.mock('../featureRoutes', () => ({
  getDefaultTaskTemplateSnapshot: vi.fn(async () => null),
  getPromptForCommand: vi.fn(),
}));

vi.mock('../web-search/web-search-provider', () => ({
  WEB_FETCH_TOOL: {
    name: 'web_fetch',
    description: 'Fetch URL',
    parameters: { type: 'object', properties: {} },
  },
  WEB_SEARCH_TOOL: {
    name: 'web_search',
    description: 'Search web',
    parameters: { type: 'object', properties: {} },
  },
  executeTool: mocks.executeTool,
}));

vi.mock('../agent/agentAuth', () => ({
  createLazyAuthContext: vi.fn(),
}));

vi.mock('../authMiddleware', () => ({
  authMiddleware: vi.fn((_req, _res, next) => next()),
}));

vi.mock('../agent/imageTool', () => ({
  IMAGE_GENERATE_TOOL: {
    name: 'generate_image',
    description: 'Generate image',
    parameters: { type: 'object', properties: {} },
  },
  executeImageGenerationTool: vi.fn(),
}));

vi.mock('../agent/sessionGrouping', () => ({
  GROUPING_SESSION_PREFIX: 'grouping-',
  buildProjectContext: vi.fn(async () => null),
  updateSessionGroup: vi.fn(async () => undefined),
}));

vi.mock('../agent/agentServer/transcriptStore', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../agent/agentServer/transcriptStore')>()),
  replaceNormalizedTranscript: mocks.replaceNormalizedTranscript,
}));

vi.mock('../shellRunner', () => ({
  runScript: mocks.runScript,
}));

vi.mock('../ai-client', () => ({
  aiClient: { complete: mocks.complete },
  estimateHistoryTokens: vi.fn((history: unknown[]) => JSON.stringify(history).length),
  getContextWindowSize: vi.fn(() => 128_000),
  getDefaultModel: vi.fn(() => 'test-model'),
  getFixedHelperModel: vi.fn(() => 'summary-model'),
  getInputTokenBudget: vi.fn(() => 100_000),
  getMaxMessageContentLength: vi.fn(() => 1_000_000),
  providerSupportsImageGeneration: vi.fn(() => false),
}));

import { runAgentTurn } from '../agent/agentServer';
import { persistSessionToDB } from '../agent/agentServer/sessionStore';
import {
  activeSessions,
  pendingShellScripts,
  sessionQueues,
  sessionSteeringMessages,
} from '../agent/agentServer/runtimeState';
import { rejectPendingSteeringAtTurnEnd } from '../agent/agentServer/websocket';
import {
  drainSteeringMessagesIntoHistory,
  enqueueSteeringMessage,
  MAX_PENDING_STEERING_CONTENT_CHARS,
  MAX_PENDING_STEERING_MESSAGES,
  MAX_STEERING_RESTARTS,
  sendSteeringAppliedNotice,
} from '../agent/agentServer/steering';

function historyUpdateCalls() {
  return mocks.agentSession.update.mock.calls.filter(([values]) =>
    Object.prototype.hasOwnProperty.call(values, 'historyJson'),
  );
}

function parsedHistoryFromCall(call: unknown[]) {
  const [values] = call as [{ historyJson: string }];
  return JSON.parse(values.historyJson) as Array<{
    role: string;
    content: string;
    tool_name?: string;
    tool_call_id?: string;
  }>;
}

async function waitForCondition(predicate: () => boolean, timeoutMs = 1_000): Promise<void> {
  const start = Date.now();
  while (Date.now() - start < timeoutMs) {
    if (predicate()) return;
    await new Promise((resolve) => setTimeout(resolve, 10));
  }
  throw new Error('Timed out waiting for test condition');
}

describe('agent session persistence checkpoints', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mocks.log.child.mockReturnValue(mocks.log);
    mocks.agentSession.findOne.mockResolvedValue(null);
    mocks.agentSession.findOrCreate.mockResolvedValue([{ id: 'session-1' }, true]);
    mocks.agentSession.update.mockResolvedValue([1]);
    mocks.agentSession.count.mockResolvedValue(1);
    mocks.agentSession.findAll.mockResolvedValue([]);
    mocks.agentSession.destroy.mockResolvedValue(0);
    mocks.agentSession.increment.mockResolvedValue([1]);
    mocks.executeTool.mockResolvedValue('tool result');
    mocks.getMcpToolsForSubscription.mockResolvedValue({ aiTools: [], dispatch: new Map() });
    mocks.getAgentSettings.mockResolvedValue({
      id: 'default',
      terminalAccess: 'full',
      webSearchEnabled: true,
      usageRecordingEnabled: true,
      browserAccessEnabled: false,
      browserAccessMethod: null,
      browserJavascriptEventBrowsers: [],
      openaiModel: 'test-model',
      anthropicModel: 'test-model',
      geminiModel: 'test-model',
      nemotronModel: 'test-model',
      grammarEnhancementModel: null,
      grammarEnhancementProvider: null,
    });
    mocks.runScript.mockResolvedValue({ output: 'script output', isError: false });
    activeSessions.clear();
    pendingShellScripts.clear();
    sessionQueues.clear();
    sessionSteeringMessages.clear();
  });

  it('keeps concurrent sessions on their own models and histories', async () => {
    let release!: () => void;
    const gate = new Promise<void>((resolve) => {
      release = resolve;
    });
    mocks.complete.mockImplementation(async (model, history) => {
      if (model === 'model-a') await gate;
      const text = JSON.stringify(history);
      expect(text).toContain(model === 'model-a' ? '/repo/a' : '/repo/b');
      expect(text).not.toContain(model === 'model-a' ? '/repo/b' : '/repo/a');
      const content = `<final_answer>Done with ${model}</final_answer>`;
      return {
        content,
        model,
        finish_reason: 'stop',
        assistantMessage: { role: 'assistant', content },
      };
    });
    const sendA = vi.fn();
    const sendB = vi.fn();
    const a = runAgentTurn(
      'session-a',
      { id: 'subscription-1' } as any,
      {
        sender: 'client',
        session_id: 'session-a',
        content: 'Work in /repo/a',
        model: 'model-a',
      },
      sendA,
      mocks.log as any,
      { skipGrouping: true },
    );
    await waitForCondition(() => mocks.complete.mock.calls.length === 1);
    await runAgentTurn(
      'session-b',
      { id: 'subscription-1' } as any,
      {
        sender: 'client',
        session_id: 'session-b',
        content: 'Work in /repo/b',
        model: 'model-b',
      },
      sendB,
      mocks.log as any,
      { skipGrouping: true },
    );
    release();
    await a;
    expect(mocks.complete.mock.calls.map(([model]) => model)).toEqual(['model-a', 'model-b']);
    expect(
      sendA.mock.calls.some(([message]) => message.content.includes('Done with model-a')),
    ).toBe(true);
    expect(
      sendB.mock.calls.some(([message]) => message.content.includes('Done with model-b')),
    ).toBe(true);
    for (const [values, options] of historyUpdateCalls()) {
      expect(values.historyJson).not.toContain(
        options.where.id === 'session-a' ? '/repo/b' : '/repo/a',
      );
    }
  });

  it.each(['', 'bad model', 'x'.repeat(201), 123])(
    'rejects invalid per-turn model %s before loading a session',
    async (model) => {
      const send = vi.fn();
      await runAgentTurn(
        'session-1',
        { id: 'subscription-1' } as any,
        {
          sender: 'client',
          session_id: 'session-1',
          content: 'Task',
          model: model as string,
        },
        send,
        mocks.log as any,
      );
      expect(send).toHaveBeenCalledWith(
        expect.objectContaining({ is_error: true, content: 'Invalid model name.' }),
      );
      expect(mocks.agentSession.findOne).not.toHaveBeenCalled();
    },
  );

  it('persists the first user turn before calling the model', async () => {
    mocks.complete.mockRejectedValueOnce(new Error('provider unavailable'));

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Please inspect the repo and fix the bug.',
        platform: 'macos',
      },
      vi.fn(),
      mocks.log as any,
      { skipGrouping: true },
    );

    const calls = mocks.agentSession.update.mock.calls;
    const firstHistoryCallIndex = calls.findIndex(([values]) =>
      Object.prototype.hasOwnProperty.call(values, 'historyJson'),
    );
    expect(firstHistoryCallIndex).toBeGreaterThanOrEqual(0);
    expect(mocks.agentSession.update.mock.invocationCallOrder[firstHistoryCallIndex]).toBeLessThan(
      mocks.complete.mock.invocationCallOrder[0],
    );
    expect(mocks.replaceNormalizedTranscript).toHaveBeenCalled();
    expect(mocks.replaceNormalizedTranscript.mock.invocationCallOrder[0]).toBeLessThan(
      mocks.complete.mock.invocationCallOrder[0],
    );

    const history = parsedHistoryFromCall(calls[firstHistoryCallIndex]);
    expect(history).toEqual(
      expect.arrayContaining([
        expect.objectContaining({
          role: 'user',
          content: expect.stringContaining('Please inspect the repo and fix the bug.'),
        }),
      ]),
    );
    expect(history.find((msg) => msg.role === 'user')?.content).toContain('<user_input>');
  });

  it('persists completed tool-call batches before the follow-up model call', async () => {
    const toolCall = {
      id: 'call-1',
      name: 'web_search',
      arguments: { query: 'checkpoint regression' },
    };

    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [toolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [toolCall],
      })
      .mockRejectedValueOnce(new Error('provider unavailable after tools'));

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Use search, then continue.',
        platform: 'macos',
      },
      vi.fn(),
      mocks.log as any,
      { skipGrouping: true },
    );

    const calls = historyUpdateCalls();
    const toolCheckpointIndex = calls.findIndex((call) =>
      parsedHistoryFromCall(call).some(
        (msg) => msg.role === 'tool' && msg.tool_name === 'web_search',
      ),
    );

    expect(toolCheckpointIndex).toBeGreaterThanOrEqual(0);
    expect(
      mocks.agentSession.update.mock.invocationCallOrder[
        mocks.agentSession.update.mock.calls.indexOf(calls[toolCheckpointIndex])
      ],
    ).toBeLessThan(mocks.complete.mock.invocationCallOrder[1]);

    const history = parsedHistoryFromCall(calls[toolCheckpointIndex]);
    expect(history).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ role: 'assistant', tool_calls: [toolCall] }),
        expect.objectContaining({
          role: 'tool',
          tool_name: 'web_search',
          content: 'tool result',
        }),
      ]),
    );
  });

  it('connects an MCP serially and exposes its tools to the follow-up model call', async () => {
    const connectTool = {
      name: 'connect_mcp',
      description: 'Connect an MCP server',
      parameters: {
        type: 'object',
        properties: { name: { type: 'string' } },
        required: ['name'],
      },
    };
    const slackTool = {
      name: 'mcp_slack__search',
      description: 'Search Slack',
      parameters: { type: 'object', properties: {} },
    };
    const dispatch = new Map();
    const toolCall = {
      id: 'call-connect-slack',
      name: 'connect_mcp',
      arguments: { name: 'Slack' },
    };

    mocks.getMcpToolsForSubscription.mockResolvedValue({
      aiTools: [connectTool],
      dispatch,
    });
    mocks.activateMcpServerForSubscription.mockResolvedValue({
      message: 'Connected to MCP server "Slack".',
      aiTools: [slackTool],
      replaceExistingTools: true,
    });
    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [toolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [toolCall],
      })
      .mockResolvedValueOnce({
        assistantMessage: {
          role: 'assistant',
          content: '<final_answer>Slack is connected.</final_answer>',
        },
        content: '<final_answer>Slack is connected.</final_answer>',
        finish_reason: 'stop',
        model: 'test-model',
      });

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Use Slack to summarize a thread.',
        platform: 'macos',
      },
      vi.fn(),
      mocks.log as any,
      { skipGrouping: true },
    );

    expect(mocks.activateMcpServerForSubscription).toHaveBeenCalledWith(
      'subscription-1',
      'Slack',
      dispatch,
      mocks.log,
    );
    expect(mocks.complete).toHaveBeenCalledTimes(2);
    expect(mocks.complete.mock.calls[1]?.[2]?.tools).toEqual(
      expect.arrayContaining([expect.objectContaining({ name: 'mcp_slack__search' })]),
    );
    const finalHistory = parsedHistoryFromCall(historyUpdateCalls().at(-1) ?? []);
    expect(finalHistory).toEqual(
      expect.arrayContaining([
        expect.objectContaining({
          role: 'tool',
          tool_name: 'connect_mcp',
          content: 'Connected to MCP server "Slack".',
        }),
      ]),
    );
  });

  it('publishes normalized rows for a new incomplete tool turn', async () => {
    const state = {
      history: [
        { role: 'user', content: '<user_input>Earlier request</user_input>' },
        { role: 'assistant', content: '<final_answer>Earlier answer</final_answer>' },
        { role: 'user', content: '<user_input>New request</user_input>' },
        {
          role: 'assistant',
          content: '',
          tool_calls: [{ id: 'call-new', name: 'web_search', arguments: { query: 'new' } }],
        },
        {
          role: 'tool',
          tool_call_id: 'call-new',
          tool_name: 'web_search',
          content: 'new tool result',
        },
      ],
      turns: 2,
      activeModel: 'test-model',
      subscription: { id: 'subscription-1' },
    } as any;

    await persistSessionToDB('session-1', state);

    const [values] = historyUpdateCalls().at(-1) as [{ transcriptRevision: string }];
    expect(values.transcriptRevision).toMatch(/^[a-f0-9]{64}$/);
    expect(mocks.replaceNormalizedTranscript).toHaveBeenCalledWith(
      'session-1',
      state.history,
      values.transcriptRevision,
      'subscription-1',
    );
  });

  it('persists a failed model call as the newest visible answer', async () => {
    const send = vi.fn();
    mocks.complete.mockRejectedValueOnce(new Error('provider offline'));

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Run the task.',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    const latestHistory = parsedHistoryFromCall(historyUpdateCalls().at(-1) ?? []);
    expect(latestHistory.at(-1)).toEqual(
      expect.objectContaining({
        role: 'assistant',
        content: expect.stringContaining(
          '<final_answer>\n**Error:** Agent failed to call language model.',
        ),
      }),
    );
    expect(send).toHaveBeenCalledWith(
      expect.objectContaining({
        is_error: true,
        content: expect.stringContaining(
          '<final_answer>\n**Error:** Agent failed to call language model.',
        ),
      }),
    );
  });

  it('keeps the new authoritative revision when normalized publication fails', async () => {
    mocks.replaceNormalizedTranscript.mockRejectedValueOnce(new Error('injected publish failure'));
    const state = {
      history: [
        { role: 'user', content: '<user_input>Question</user_input>' },
        { role: 'assistant', content: '<final_answer>Current answer</final_answer>' },
      ],
      turns: 1,
      activeModel: 'test-model',
      subscription: { id: 'subscription-1' },
    } as any;

    await persistSessionToDB('session-1', state);

    const [values] = historyUpdateCalls().at(-1) as [{ transcriptRevision: string }];
    expect(values.transcriptRevision).toMatch(/^[a-f0-9]{64}$/);
    expect(mocks.replaceNormalizedTranscript).toHaveBeenCalledWith(
      'session-1',
      state.history,
      values.transcriptRevision,
      'subscription-1',
    );
    expect(mocks.log.error).toHaveBeenCalledWith(
      'Failed to publish normalized agent transcript',
      expect.objectContaining({
        sessionId: 'session-1',
        transcriptRevision: values.transcriptRevision,
      }),
    );
  });

  it('does not publish transcript rows after the parent session was deleted', async () => {
    mocks.agentSession.update.mockResolvedValueOnce([0]);
    const state = {
      history: [
        { role: 'user', content: '<user_input>Internal helper work</user_input>' },
        { role: 'assistant', content: '<final_answer>Done</final_answer>' },
      ],
      turns: 1,
      activeModel: 'test-model',
      subscription: { id: 'subscription-1' },
    } as any;

    await persistSessionToDB('grouping-subscription-1', state);

    expect(mocks.replaceNormalizedTranscript).not.toHaveBeenCalled();
    expect(mocks.log.debug).toHaveBeenCalledWith(
      'Skipping transcript publication for a deleted agent session',
      { sessionId: 'grouping-subscription-1' },
    );
  });

  it('applies steering messages before acting on a stale model response', async () => {
    const staleToolCall = {
      id: 'call-stale',
      name: 'web_search',
      arguments: { query: 'old direction' },
    };
    let resolveFirstCompletion: (value: unknown) => void = () => {};
    const firstCompletion = new Promise((resolve) => {
      resolveFirstCompletion = resolve;
    });
    const send = vi.fn();

    mocks.complete.mockReturnValueOnce(firstCompletion).mockResolvedValueOnce({
      assistantMessage: {
        role: 'assistant',
        content: '<final_answer>\nFollowed the steering update.\n</final_answer>',
      },
      content: '<final_answer>\nFollowed the steering update.\n</final_answer>',
      finish_reason: 'stop',
      model: 'test-model',
    });

    const turn = runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Search the web for the old direction.',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    await waitForCondition(() => mocks.complete.mock.calls.length === 1);
    enqueueSteeringMessage(
      'session-1',
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Do not search. Use the local result we already have.',
        is_steering: true,
        platform: 'macos',
      },
      mocks.log as any,
    );
    resolveFirstCompletion({
      assistantMessage: { role: 'assistant', content: '', tool_calls: [staleToolCall] },
      content: '',
      finish_reason: 'tool_calls',
      model: 'test-model',
      tool_calls: [staleToolCall],
    });

    await turn;

    expect(mocks.complete).toHaveBeenCalledTimes(2);
    expect(mocks.executeTool).not.toHaveBeenCalled();
    expect(
      send.mock.calls.some(([msg]) =>
        String(msg.content).includes('Followed the steering update.'),
      ),
    ).toBe(true);

    const histories = historyUpdateCalls().map(parsedHistoryFromCall);
    expect(
      histories.some((history) =>
        history.some(
          (msg) =>
            msg.role === 'user' &&
            msg.content.includes('<user_steering') &&
            msg.content.includes('Do not search. Use the local result we already have.'),
        ),
      ),
    ).toBe(true);
  });

  it('restarts instead of sending a final answer when steering arrives during final persistence', async () => {
    let storedHistoryJson: string | null = null;
    let storedTurns = 0;
    let resolveFinalPersistStarted: () => void = () => {};
    let releaseFinalPersist: () => void = () => {};
    const finalPersistStarted = new Promise<void>((resolve) => {
      resolveFinalPersistStarted = resolve;
    });
    const finalPersistRelease = new Promise<void>((resolve) => {
      releaseFinalPersist = resolve;
    });
    const send = vi.fn();

    mocks.agentSession.findOne.mockImplementation(async () => {
      if (!storedHistoryJson) return null;
      return {
        id: 'session-1',
        historyJson: storedHistoryJson,
        turns: storedTurns,
        groupName: null,
        groupLocked: false,
      };
    });
    mocks.agentSession.update.mockImplementation(
      async (values: { historyJson?: string; turns?: number }) => {
        if (Object.prototype.hasOwnProperty.call(values, 'historyJson')) {
          storedHistoryJson = values.historyJson ?? storedHistoryJson;
          storedTurns = values.turns ?? storedTurns;
          const history = JSON.parse(storedHistoryJson ?? '[]') as Array<{ content: string }>;
          if (history.some((msg) => msg.content.includes('Stale final answer'))) {
            resolveFinalPersistStarted();
            await finalPersistRelease;
          }
        }
        return [1];
      },
    );

    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: {
          role: 'assistant',
          content: '<final_answer>\nStale final answer.\n</final_answer>',
        },
        content: '<final_answer>\nStale final answer.\n</final_answer>',
        finish_reason: 'stop',
        model: 'test-model',
      })
      .mockResolvedValueOnce({
        assistantMessage: {
          role: 'assistant',
          content: '<final_answer>\nSteered final answer.\n</final_answer>',
        },
        content: '<final_answer>\nSteered final answer.\n</final_answer>',
        finish_reason: 'stop',
        model: 'test-model',
      });

    const turn = runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Answer with the original plan.',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    await finalPersistStarted;
    enqueueSteeringMessage(
      'session-1',
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Use the new direction before finalizing.',
        is_steering: true,
        platform: 'macos',
      },
      mocks.log as any,
    );
    releaseFinalPersist();

    await turn;

    expect(mocks.complete).toHaveBeenCalledTimes(2);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('Stale final answer')),
    ).toBe(false);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('Steered final answer')),
    ).toBe(true);
    expect(JSON.parse(storedHistoryJson ?? '[]')).toEqual(
      expect.arrayContaining([
        expect.objectContaining({
          role: 'user',
          content: expect.stringContaining('Use the new direction before finalizing.'),
        }),
      ]),
    );
  });

  it('rejects stranded steering instead of running it on a closing turn socket', () => {
    const send = vi.fn();

    enqueueSteeringMessage(
      'session-1',
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Apply this if the current turn already finished.',
        is_steering: true,
        steering_id: 'steer-follow-up',
        platform: 'macos',
      },
      mocks.log as any,
    );

    const rejectedCount = rejectPendingSteeringAtTurnEnd('session-1', send, mocks.log as any);

    expect(rejectedCount).toBe(1);
    expect(sessionSteeringMessages.get('session-1')).toBeUndefined();
    expect(sessionQueues.get('session-1')).toBeUndefined();
    expect(send).toHaveBeenCalledWith(
      expect.objectContaining({
        is_steering: true,
        steering_id: 'steer-follow-up',
        steering_status: 'rejected',
        is_error: true,
      }),
    );
  });

  it('preserves steering ids through acceptance and applied acknowledgment', () => {
    const send = vi.fn();
    const accepted = enqueueSteeringMessage(
      'session-1',
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Use the correlated update.',
        is_steering: true,
        steering_id: 'steer-correlated',
      },
      mocks.log as any,
    );
    expect(accepted.accepted).toBe(true);

    const applied = drainSteeringMessagesIntoHistory(
      'session-1',
      {
        history: [{ role: 'user', content: 'Original request' }],
        activeModel: 'test-model',
      } as any,
      false,
      mocks.log as any,
    );
    expect(applied.map((message) => message.steeringId)).toEqual(['steer-correlated']);

    sendSteeringAppliedNotice(send, 'session-1', applied);
    expect(send).toHaveBeenCalledWith(
      expect.objectContaining({
        is_steering: true,
        steering_id: 'steer-correlated',
        steering_status: 'applied',
      }),
    );
  });

  it('rejects steering messages once pending queue limits are reached', () => {
    for (let i = 0; i < MAX_PENDING_STEERING_MESSAGES; i++) {
      const result = enqueueSteeringMessage(
        'session-1',
        {
          session_id: 'session-1',
          sender: 'client',
          content: `Steering ${i}`,
          is_steering: true,
          platform: 'macos',
        },
        mocks.log as any,
      );
      expect(result.accepted).toBe(true);
    }

    const tooMany = enqueueSteeringMessage(
      'session-1',
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'One more update',
        is_steering: true,
        platform: 'macos',
      },
      mocks.log as any,
    );

    expect(tooMany.accepted).toBe(false);
    expect(tooMany.pendingCount).toBe(MAX_PENDING_STEERING_MESSAGES);
    expect(tooMany.rejectionReason).toContain('Too many steering updates');

    sessionSteeringMessages.clear();
    const tooLarge = enqueueSteeringMessage(
      'session-1',
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'x'.repeat(MAX_PENDING_STEERING_CONTENT_CHARS + 1),
        is_steering: true,
        platform: 'macos',
      },
      mocks.log as any,
    );

    expect(tooLarge.accepted).toBe(false);
    expect(tooLarge.pendingCount).toBe(0);
    expect(tooLarge.rejectionReason).toContain('too large');
  });

  it('keeps pending steering retryable when history mutation fails', () => {
    enqueueSteeringMessage(
      'session-1',
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Retry this steering later.',
        is_steering: true,
        platform: 'macos',
      },
      mocks.log as any,
    );

    const history = [
      { role: 'system', content: 'system prompt' },
      { role: 'user', content: 'Original request' },
    ] as any[];
    const originalPush = history.push.bind(history);
    let pushCalls = 0;
    history.push = ((...items: any[]) => {
      pushCalls += 1;
      if (pushCalls === 1) throw new Error('push failed');
      return originalPush(...items);
    }) as typeof history.push;

    expect(() =>
      drainSteeringMessagesIntoHistory(
        'session-1',
        { history, activeModel: 'test-model' } as any,
        false,
        mocks.log as any,
      ),
    ).toThrow('push failed');

    expect(sessionSteeringMessages.get('session-1')).toHaveLength(1);
    expect(history.at(-1)).toEqual({ role: 'user', content: 'Original request' });
  });

  it('stops repeated steering restarts with a steering-specific budget', async () => {
    const send = vi.fn();

    mocks.complete.mockImplementation(async () => {
      enqueueSteeringMessage(
        'session-1',
        {
          session_id: 'session-1',
          sender: 'client',
          content: `Rapid steering update ${mocks.complete.mock.calls.length}`,
          is_steering: true,
          platform: 'macos',
        },
        mocks.log as any,
      );
      return {
        assistantMessage: {
          role: 'assistant',
          content: '<final_answer>\nWould otherwise finish.\n</final_answer>',
        },
        content: '<final_answer>\nWould otherwise finish.\n</final_answer>',
        finish_reason: 'stop',
        model: 'test-model',
      };
    });

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Answer while steering keeps arriving.',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    expect(mocks.complete).toHaveBeenCalledTimes(MAX_STEERING_RESTARTS + 1);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('too many steering updates')),
    ).toBe(true);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('Would otherwise finish.')),
    ).toBe(false);
  });

  it.each([false, true])(
    'falls back to public Anthropic milestones without replay duplicates or extra requests (cron=%s)',
    async (isCronJob) => {
      const text = 'The new tests pass. api_key=private-value Next I will check the guards.';
      const expected = 'The new tests pass. api_key=[REDACTED] Next I will check the guards.';
      const work = { id: 'work-1', name: 'web_search', arguments: { query: 'inspect' } };
      const response = {
        assistantMessage: { role: 'assistant', content: text, tool_calls: [work] },
        content: text,
        publicToolText: text,
        tool_calls: [work],
        finish_reason: 'tool_calls',
        model: 'claude-opus-5-5',
      };
      mocks.complete
        .mockResolvedValueOnce(response)
        .mockResolvedValueOnce({
          ...response,
          tool_calls: [{ ...work, id: 'work-2' }],
          assistantMessage: {
            ...response.assistantMessage,
            tool_calls: [{ ...work, id: 'work-2' }],
          },
        })
        .mockResolvedValueOnce({
          assistantMessage: { role: 'assistant', content: '<final_answer>Done</final_answer>' },
          content: '<final_answer>Done</final_answer>',
          finish_reason: 'stop',
          model: 'claude-opus-5-5',
        });
      mocks.executeTool.mockResolvedValue('evidence');
      const send = vi.fn();
      await runAgentTurn(
        'session-1',
        { id: 'subscription-1' } as any,
        {
          session_id: 'session-1',
          sender: 'client',
          content: 'Continue.',
          model: 'claude-opus-5-5',
        },
        send,
        mocks.log as any,
        { skipGrouping: true, isCronJob },
      );
      expect(send.mock.calls.filter(([frame]) => frame.content === expected)).toHaveLength(
        isCronJob ? 0 : 1,
      );
      const history = historyUpdateCalls().map(parsedHistoryFromCall).at(-1)!;
      const blocks = buildTranscript(history).flatMap((message) => message.blocks ?? []);
      expect(blocks.filter((block) => block.text === expected)).toHaveLength(1);
      expect(JSON.stringify(blocks)).not.toContain('private-value');
      expect(mocks.complete).toHaveBeenCalledTimes(3);
      expect(mocks.executeTool).toHaveBeenCalledTimes(2);
      expect(
        mocks.complete.mock.calls[2][1].some(
          (message: any) => message.progress_summary !== undefined,
        ),
      ).toBe(false);
    },
  );

  it.each(['claude-opus-5-5', 'gpt-6-astra'])(
    'displays and persists structured progress before work for %s',
    async (model) => {
      const progress = {
        id: 'progress-1',
        name: 'report_progress',
        arguments: { summary: '<b>Found the cause.</b> api_key=private-value' },
      };
      const shell = { id: 'work-1', name: 'web_search', arguments: { query: 'inspect' } };
      mocks.complete
        .mockResolvedValueOnce({
          assistantMessage: {
            role: 'assistant',
            content: 'private scratch text',
            tool_calls: [progress, shell],
          },
          content: 'private scratch text',
          publicToolText: 'Public fallback must not duplicate an explicit report.',
          tool_calls: [progress, shell],
          finish_reason: 'tool_calls',
          model,
        })
        .mockResolvedValueOnce({
          assistantMessage: { role: 'assistant', content: '<final_answer>Done</final_answer>' },
          content: '<final_answer>Done</final_answer>',
          finish_reason: 'stop',
          model,
        });
      mocks.executeTool.mockResolvedValueOnce('evidence');
      const send = vi.fn();
      await runAgentTurn(
        'session-1',
        { id: 'subscription-1' } as any,
        {
          session_id: 'session-1',
          sender: 'client',
          content: 'Investigate.',
          platform: 'macos',
          model,
        },
        send,
        mocks.log as any,
        { skipGrouping: true },
      );
      const frames = send.mock.calls.map(([frame]) => frame);
      expect(
        frames.filter((frame) => frame.content === 'Found the cause. api_key=[REDACTED]'),
      ).toHaveLength(1);
      expect(
        frames.findIndex((frame) => frame.content === 'Found the cause. api_key=[REDACTED]'),
      ).toBeLessThan(frames.findIndex((frame) => frame.activity_id === 'work-1'));
      expect(JSON.stringify(frames)).not.toContain('private scratch text');
      expect(JSON.stringify(frames)).not.toContain('Public fallback must not duplicate');
      expect(JSON.stringify(frames)).not.toContain('private-value');
      const history = historyUpdateCalls().map(parsedHistoryFromCall).at(-1)!;
      expect(
        history.find((entry) => entry.role === 'tool' && entry.tool_name === 'report_progress')
          ?.content,
      ).toBe(JSON.stringify({ ok: true, summary: 'Found the cause. api_key=[REDACTED]' }));
      expect(
        mocks.complete.mock.calls[0][2].tools.some((tool: any) => tool.name === 'report_progress'),
      ).toBe(true);
      expect(mocks.complete).toHaveBeenCalledTimes(2);
    },
  );

  it.each([false, true])(
    'acknowledges progress-only calls, rejects invalid reports and suppresses duplicates (cron=%s)',
    async (isCronJob) => {
      const calls = [
        { id: 'p1', name: 'report_progress', arguments: { summary: 'Confirmed the cause.' } },
        { id: 'p2', name: 'report_progress', arguments: { summary: 'Confirmed the cause.' } },
        { id: 'p3', name: 'report_progress', arguments: { summary: 42 } },
      ];
      mocks.complete
        .mockResolvedValueOnce({
          assistantMessage: { role: 'assistant', content: '', tool_calls: calls },
          content: '',
          tool_calls: calls,
          finish_reason: 'tool_calls',
          model: 'test-model',
        })
        .mockResolvedValueOnce({
          assistantMessage: { role: 'assistant', content: '<final_answer>Done</final_answer>' },
          content: '<final_answer>Done</final_answer>',
          finish_reason: 'stop',
          model: 'test-model',
        });
      const send = vi.fn();
      await runAgentTurn(
        'session-1',
        { id: 'subscription-1' } as any,
        { session_id: 'session-1', sender: 'client', content: 'Investigate.' },
        send,
        mocks.log as any,
        { skipGrouping: true, isCronJob },
      );
      expect(
        send.mock.calls.filter(([frame]) => frame.content === 'Confirmed the cause.'),
      ).toHaveLength(isCronJob ? 0 : 1);
      const history = historyUpdateCalls().map(parsedHistoryFromCall).at(-1)!;
      expect(
        history.filter((entry) => entry.role === 'tool' && entry.tool_name === 'report_progress'),
      ).toHaveLength(3);
      expect(history.find((entry) => entry.tool_call_id === 'p3')?.content).toContain(
        'Error: summary',
      );
      expect(mocks.executeTool).not.toHaveBeenCalled();
      expect(mocks.runScript).not.toHaveBeenCalled();
    },
  );

  it.each(['progress', ''])(
    'passes cron timeout metadata to the next completion for output %j',
    async (output) => {
      const toolCall = {
        id: 'timeout-shell',
        name: 'shell_script',
        arguments: { script: 'query' },
      };
      mocks.runScript.mockResolvedValueOnce({ output, isError: true, timedOut: true });
      mocks.complete
        .mockResolvedValueOnce({
          assistantMessage: { role: 'assistant', content: '', tool_calls: [toolCall] },
          content: '',
          tool_calls: [toolCall],
          finish_reason: 'tool_calls',
          model: 'test-model',
        })
        .mockResolvedValueOnce({
          assistantMessage: { role: 'assistant', content: '<final_answer>Done</final_answer>' },
          content: '<final_answer>Done</final_answer>',
          finish_reason: 'stop',
          model: 'test-model',
        });
      await runAgentTurn(
        'session-1',
        { id: 'subscription-1' } as any,
        {
          session_id: 'session-1',
          sender: 'client',
          content: 'Inspect logs.',
          platform: 'macos',
        },
        vi.fn(),
        mocks.log as any,
        { isCronJob: true, skipGrouping: true },
      );
      expect(mocks.complete).toHaveBeenCalledTimes(2);
      expect(JSON.stringify(mocks.complete.mock.calls[1][1])).toContain('A command timed out');
    },
  );

  it('refines verbose shell_script output before storing the tool result', async () => {
    const toolCall = {
      id: 'call-shell-1',
      name: 'shell_script',
      arguments: {
        script: 'printf "verbose test output"',
        filter_keywords: ['KEEP_ME', 'needle.spec.ts'],
      },
    };
    const noisyOutput = [
      ...Array.from({ length: 80 }, (_, index) => `noise before ${index}`),
      'KEEP_ME summary: selected result',
      'nearby context line',
      ...Array.from({ length: 80 }, (_, index) => `noise middle ${index}`),
      'needle.spec.ts:42 failed expectation',
      ...Array.from({ length: 80 }, (_, index) => `noise after ${index}`),
    ].join('\n');

    mocks.runScript.mockResolvedValueOnce({ output: noisyOutput, isError: false });
    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [toolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [toolCall],
      })
      .mockResolvedValueOnce({
        assistantMessage: {
          role: 'assistant',
          content: '<final_answer>\nShell output reviewed.\n</final_answer>',
        },
        content: '<final_answer>\nShell output reviewed.\n</final_answer>',
        finish_reason: 'stop',
        model: 'test-model',
      });

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Run the verbose shell command.',
        platform: 'macos',
      },
      vi.fn(),
      mocks.log as any,
      { isCronJob: true, skipGrouping: true },
    );

    const histories = historyUpdateCalls().map(parsedHistoryFromCall);
    const toolMessage = histories
      .flat()
      .find((msg) => msg.role === 'tool' && msg.tool_name === 'shell_script');

    expect(toolMessage?.content).toContain('TERMINAL OUTPUT:');
    expect(toolMessage?.content).toContain('terminal output refined');
    expect(toolMessage?.content).toContain('KEEP_ME summary: selected result');
    expect(toolMessage?.content).toContain('needle.spec.ts:42 failed expectation');
    expect(toolMessage?.content).not.toContain('noise middle 40');
    expect(toolMessage?.content.length ?? 0).toBeLessThan(noisyOutput.length);
    expect(mocks.runScript).toHaveBeenCalledWith('printf "verbose test output"');
  });

  it('removes stale injected recovery prompts before appending a real follow-up', async () => {
    mocks.agentSession.findOne.mockResolvedValueOnce({
      id: 'session-1',
      historyJson: JSON.stringify([
        { role: 'system', content: 'sys' },
        { role: 'user', content: '<user_input>\nOriginal task\n</user_input>' },
        { role: 'assistant', content: 'Work in progress.' },
        {
          role: 'user',
          content:
            'Web research is complete. The results are in the conversation above.\n\nNow respond.',
        },
        {
          role: 'user',
          content:
            'Your previous response exceeded the output length limit and was cut off.\n\nRespond immediately.',
        },
      ]),
      turns: 3,
      sessionMemory: 'Original task in repo, through first recovery prompt',
      sessionMemoryHistoryLength: 4,
      groupName: null,
      groupLocked: false,
    });

    mocks.complete.mockResolvedValueOnce({
      assistantMessage: {
        role: 'assistant',
        content: '<final_answer>\nRecovered.\n</final_answer>',
      },
      content: '<final_answer>\nRecovered.\n</final_answer>',
      finish_reason: 'stop',
      model: 'test-model',
    });

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Please continue from where you got stuck.',
        platform: 'macos',
      },
      vi.fn(),
      mocks.log as any,
      { skipGrouping: true },
    );

    expect(historyUpdateCalls()[0][0].sessionMemoryHistoryLength).toBe(3);
    const history = parsedHistoryFromCall(historyUpdateCalls()[0]);
    expect(history.some((msg) => msg.content.startsWith('Web research is complete'))).toBe(false);
    expect(
      history.some((msg) =>
        msg.content.startsWith('Your previous response exceeded the output length limit'),
      ),
    ).toBe(false);
    expect(history.at(-1)).toEqual(
      expect.objectContaining({
        role: 'user',
        content: expect.stringContaining('Please continue from where you got stuck.'),
      }),
    );
  });

  it('recovers a length-truncated tool loop and continues tool work when requested', async () => {
    const firstToolCall = {
      id: 'call-1',
      name: 'web_search',
      arguments: { query: 'length regression' },
    };
    const recoveryToolCall = {
      id: 'call-2',
      name: 'web_search',
      arguments: { query: 'continue after length' },
    };
    const send = vi.fn();

    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [firstToolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [firstToolCall],
      })
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '' },
        content: '',
        finish_reason: 'length',
        model: 'test-model',
      })
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: 'Partial recovery output' },
        content: 'Partial recovery output',
        finish_reason: 'length',
        model: 'test-model',
      })
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [recoveryToolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [recoveryToolCall],
      })
      .mockResolvedValueOnce({
        assistantMessage: {
          role: 'assistant',
          content: '<final_answer>\nRecovered and continued.\n</final_answer>',
        },
        content: '<final_answer>\nRecovered and continued.\n</final_answer>',
        finish_reason: 'stop',
        model: 'test-model',
      });

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Search, then answer concisely.',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    const histories = historyUpdateCalls().map(parsedHistoryFromCall);
    expect(
      histories.some((history) =>
        history.some((msg) => msg.content.startsWith('Web research is complete')),
      ),
    ).toBe(false);
    expect(
      histories.some((history) =>
        history.some((msg) => msg.content.includes('- a tool call, if you need to keep working')),
      ),
    ).toBe(true);
    expect(mocks.complete.mock.calls[2]?.[2]).toHaveProperty('tools');
    expect(mocks.complete.mock.calls[3]?.[2]).toHaveProperty('tools');
    expect(mocks.executeTool).toHaveBeenCalledTimes(2);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('Recovered and continued.')),
    ).toBe(true);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('hit the output limit')),
    ).toBe(false);
  });

  it('executes complete tool calls returned with a length finish reason', async () => {
    const toolCall = {
      id: 'call-1',
      name: 'web_search',
      arguments: { query: 'parsed tool call despite length' },
    };
    const send = vi.fn();

    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [toolCall] },
        content: '',
        finish_reason: 'length',
        model: 'test-model',
        tool_calls: [toolCall],
      })
      .mockResolvedValueOnce({
        assistantMessage: {
          role: 'assistant',
          content: '<final_answer>\nTool call completed.\n</final_answer>',
        },
        content: '<final_answer>\nTool call completed.\n</final_answer>',
        finish_reason: 'stop',
        model: 'test-model',
      });

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Search once.',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    const histories = historyUpdateCalls().map(parsedHistoryFromCall);
    expect(
      histories.some((history) =>
        history.some((msg) =>
          msg.content.startsWith('Your previous response exceeded the output length limit'),
        ),
      ),
    ).toBe(false);
    expect(mocks.executeTool).toHaveBeenCalledTimes(1);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('Tool call completed.')),
    ).toBe(true);
  });

  it('serializes multiple interactive shell_script calls instead of overwriting the pending resolver', async () => {
    const shellOne = {
      id: 'call-shell-1',
      name: 'shell_script',
      arguments: { script: 'echo one' },
    };
    const shellTwo = {
      id: 'call-shell-2',
      name: 'shell_script',
      arguments: { script: 'echo two' },
    };
    const send = vi.fn();

    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [shellOne, shellTwo] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [shellOne, shellTwo],
      })
      .mockResolvedValueOnce({
        assistantMessage: {
          role: 'assistant',
          content: '<final_answer>\nBoth scripts completed.\n</final_answer>',
        },
        content: '<final_answer>\nBoth scripts completed.\n</final_answer>',
        finish_reason: 'stop',
        model: 'test-model',
      });

    const turn = runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Run two shell checks.',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    await waitForCondition(() =>
      send.mock.calls.some(([msg]) => String(msg.content).includes('echo one')),
    );
    expect(send.mock.calls.some(([msg]) => String(msg.content).includes('echo two'))).toBe(false);
    pendingShellScripts.get('session-1')?.resolve('TERMINAL OUTPUT:\none', false);

    await waitForCondition(() =>
      send.mock.calls.some(([msg]) => String(msg.content).includes('echo two')),
    );
    pendingShellScripts.get('session-1')?.resolve('TERMINAL OUTPUT:\ntwo', false);

    await turn;

    const calls = historyUpdateCalls();
    const finalHistory = parsedHistoryFromCall(calls[calls.length - 1]);
    const shellResults = finalHistory.filter(
      (msg) => msg.role === 'tool' && msg.tool_name === 'shell_script',
    );
    expect(shellResults.map((msg) => msg.content)).toEqual([
      'TERMINAL OUTPUT:\none',
      'TERMINAL OUTPUT:\ntwo',
    ]);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('Both scripts completed.')),
    ).toBe(true);
  });

  it('allows long valid tool loops to continue past twenty iterations', async () => {
    const send = vi.fn();

    for (let i = 0; i < 21; i++) {
      const toolCall = {
        id: `call-${i}`,
        name: 'web_search',
        arguments: { query: `valid lookup ${i}` },
      };
      mocks.complete.mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [toolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [toolCall],
      });
    }
    mocks.complete.mockResolvedValueOnce({
      assistantMessage: {
        role: 'assistant',
        content: '<final_answer>\nFinished after extended tool work.\n</final_answer>',
      },
      content: '<final_answer>\nFinished after extended tool work.\n</final_answer>',
      finish_reason: 'stop',
      model: 'test-model',
    });

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Keep searching.',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    expect(mocks.executeTool).toHaveBeenCalledTimes(21);
    expect(
      send.mock.calls.some(([msg]) =>
        String(msg.content).includes('Finished after extended tool work.'),
      ),
    ).toBe(true);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('too many tool calls')),
    ).toBe(false);
  });

  it('interrupts repeated web-tool failure and recovers with shell_script fallback', async () => {
    const webToolCall = {
      id: 'call-web',
      name: 'web_search',
      arguments: { query: 'loop during outage' },
    };
    const shellToolCall = {
      id: 'call-shell',
      name: 'shell_script',
      arguments: { script: 'curl -fsSL https://example.com/status' },
    };
    const send = vi.fn();

    mocks.executeTool.mockResolvedValue('Error searching: upstream outage');
    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [webToolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [webToolCall],
      })
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [shellToolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [shellToolCall],
      })
      .mockResolvedValueOnce({
        assistantMessage: {
          role: 'assistant',
          content: '<final_answer>\nRecovered through shell.\n</final_answer>',
        },
        content: '<final_answer>\nRecovered through shell.\n</final_answer>',
        finish_reason: 'stop',
        model: 'test-model',
      });

    const turn = runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Keep searching during outage.',
        model: 'session-specific-model',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    await waitForCondition(() =>
      send.mock.calls.some(([msg]) => String(msg.content).includes('curl -fsSL')),
    );
    pendingShellScripts.get('session-1')?.resolve('TERMINAL OUTPUT:\nfallback data', false);

    await turn;

    expect(mocks.executeTool).toHaveBeenCalledTimes(1);
    expect(mocks.complete).toHaveBeenCalledTimes(3);
    expect(mocks.complete.mock.calls.map(([model]) => model)).toEqual(
      Array(3).fill('session-specific-model'),
    );
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('Recovered through shell.')),
    ).toBe(true);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('too many tool calls')),
    ).toBe(false);
    const recoveryTools = (mocks.complete.mock.calls[1][2]?.tools ?? []).map(
      (tool: { name: string }) => tool.name,
    );
    expect(recoveryTools).toContain('shell_script');
    expect(recoveryTools).not.toContain('web_search');
    expect(recoveryTools).not.toContain('web_fetch');
    expect(
      historyUpdateCalls()
        .map(parsedHistoryFromCall)
        .some((history) =>
          history.some((msg) => msg.content.startsWith('IMPORTANT: The web search tool failed')),
        ),
    ).toBe(true);
  });

  it('directs failed web retrieval to JavaScript Events when configured', async () => {
    const webToolCall = {
      id: 'call-web',
      name: 'web_fetch',
      arguments: { url: 'https://github.com/example/private/pull/42' },
    };
    const send = vi.fn();

    mocks.getAgentSettings.mockResolvedValue({
      id: 'default',
      terminalAccess: 'full',
      webSearchEnabled: true,
      usageRecordingEnabled: true,
      browserAccessEnabled: true,
      browserAccessMethod: 'javascript-events',
      browserJavascriptEventBrowsers: ['Chrome'],
      openaiModel: 'test-model',
      anthropicModel: 'test-model',
      geminiModel: 'test-model',
      nemotronModel: 'test-model',
      grammarEnhancementModel: null,
      grammarEnhancementProvider: null,
    });
    mocks.executeTool.mockResolvedValue('Error fetching URL: Request failed with status code 404');
    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [webToolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [webToolCall],
      })
      .mockResolvedValueOnce({
        assistantMessage: {
          role: 'assistant',
          content: '<final_answer>Fallback instruction captured.</final_answer>',
        },
        content: '<final_answer>Fallback instruction captured.</final_answer>',
        finish_reason: 'stop',
        model: 'test-model',
      });

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Read the private pull request.',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    const recoveryPrompt = historyUpdateCalls()
      .map(parsedHistoryFromCall)
      .flat()
      .find(
        (message) =>
          message.role === 'user' &&
          message.content.startsWith('IMPORTANT: The web search tool failed'),
      )?.content;

    expect(recoveryPrompt).toContain('JavaScript Events on macOS');
    expect(recoveryPrompt).toContain('osascript -l JavaScript');
    expect(recoveryPrompt).toContain('Do NOT retry the URL with curl');
  });

  it('stops recursive web fallback if the model keeps requesting unavailable web tools', async () => {
    const webToolCall = {
      id: 'call-web',
      name: 'web_search',
      arguments: { query: 'loop during outage' },
    };
    const send = vi.fn();

    mocks.executeTool.mockResolvedValue('Error searching: upstream outage');
    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [webToolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [webToolCall],
      })
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [webToolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [webToolCall],
      });

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Keep searching during outage.',
        model: 'session-specific-model',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    expect(mocks.executeTool).toHaveBeenCalledTimes(1);
    expect(mocks.complete).toHaveBeenCalledTimes(2);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('did not switch to terminal')),
    ).toBe(true);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('too many tool calls')),
    ).toBe(false);
  });

  it('accepts plain text after successful tools without restarting investigation', async () => {
    const calls = [{ id: 'status', name: 'web_search', arguments: { query: 'PR status' } }];
    const send = vi.fn();
    mocks.executeTool.mockResolvedValueOnce('No PR found.');
    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: calls },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: calls,
      })
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: 'No PR has been raised yet.' },
        content: 'No PR has been raised yet.',
        finish_reason: 'stop',
        model: 'test-model',
      });
    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      { session_id: 'session-1', sender: 'client', content: 'Where is the PR?', platform: 'macos' },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );
    expect(mocks.executeTool).toHaveBeenCalledTimes(1);
    expect(mocks.complete).toHaveBeenCalledTimes(2);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('No PR has been raised yet.')),
    ).toBe(true);
    const history = parsedHistoryFromCall(historyUpdateCalls().at(-1)!);
    expect(history.some((msg) => msg.content.startsWith('Web research is complete'))).toBe(false);
    expect(history.at(-1)?.content).toContain('<final_answer>');
  });

  it('ignores old web-tool failures when the current tool loop succeeds', async () => {
    mocks.agentSession.findOne.mockResolvedValueOnce({
      id: 'session-1',
      historyJson: JSON.stringify([
        { role: 'system', content: 'sys' },
        { role: 'user', content: '<user_input>\nOld task\n</user_input>' },
        {
          role: 'assistant',
          content: '',
          tool_calls: [{ id: 'old-call', name: 'web_search', arguments: { query: 'old' } }],
        },
        {
          role: 'tool',
          tool_call_id: 'old-call',
          tool_name: 'web_search',
          content: 'Error searching: old outage',
        },
      ]),
      turns: 1,
      groupName: null,
      groupLocked: false,
    });

    const freshToolCall = {
      id: 'fresh-call',
      name: 'web_search',
      arguments: { query: 'fresh' },
    };
    const send = vi.fn();
    mocks.executeTool.mockResolvedValueOnce('fresh search result');
    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [freshToolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [freshToolCall],
      })
      .mockResolvedValueOnce({
        assistantMessage: {
          role: 'assistant',
          content: '<final_answer>\nFresh result is usable.\n</final_answer>',
        },
        content: '<final_answer>\nFresh result is usable.\n</final_answer>',
        finish_reason: 'stop',
        model: 'test-model',
      });

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Search again.',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    const histories = historyUpdateCalls().map(parsedHistoryFromCall);
    expect(
      histories.some((history) =>
        history.some((msg) => msg.content.startsWith('IMPORTANT: The web search tool failed')),
      ),
    ).toBe(false);
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('Fresh result is usable.')),
    ).toBe(true);
  });

  it('treats plain text from any provider as a final answer without format retries', async () => {
    const send = vi.fn();
    mocks.complete.mockResolvedValueOnce({
      assistantMessage: { role: 'assistant', content: 'Plain but useful answer.' },
      content: 'Plain but useful answer.',
      finish_reason: 'stop',
      model: 'test-model',
    });

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Answer directly.',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    expect(mocks.complete).toHaveBeenCalledTimes(1);
    expect(
      send.mock.calls.some(([msg]) =>
        String(msg.content).includes('<final_answer>\nPlain but useful answer.\n</final_answer>'),
      ),
    ).toBe(true);
  });

  it('refuses disabled special tools before trying to execute them', async () => {
    const imageToolCall = {
      id: 'call-image',
      name: 'generate_image',
      arguments: { prompt: 'draw a dashboard' },
    };
    const send = vi.fn();

    mocks.complete
      .mockResolvedValueOnce({
        assistantMessage: { role: 'assistant', content: '', tool_calls: [imageToolCall] },
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: [imageToolCall],
      })
      .mockResolvedValueOnce({
        assistantMessage: {
          role: 'assistant',
          content: '<final_answer>\nImage tool unavailable.\n</final_answer>',
        },
        content: '<final_answer>\nImage tool unavailable.\n</final_answer>',
        finish_reason: 'stop',
        model: 'test-model',
      });

    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      {
        session_id: 'session-1',
        sender: 'client',
        content: 'Generate an image.',
        platform: 'macos',
      },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );

    expect(send.mock.calls.map(([msg]) => msg)).toContainEqual(
      expect.objectContaining({
        content: expect.stringContaining('Tool "generate_image" is not enabled'),
        is_error: true,
        activity_id: 'call-image',
        activity_phase: 'failed',
      }),
    );
    expect(
      send.mock.calls.some(([msg]) => String(msg.content).includes('Image tool unavailable.')),
    ).toBe(true);
  });
  it('cancels a waiting shell, checkpoints every call, and never starts the next script', async () => {
    const controller = new AbortController();
    const calls = ['first', 'second'].map((id) => ({
      id,
      name: 'shell_script',
      arguments: { script: `echo ${id}` },
    }));
    mocks.complete.mockReset().mockResolvedValue({
      content: '',
      finish_reason: 'tool_calls',
      model: 'test-model',
      tool_calls: calls,
      assistantMessage: { role: 'assistant', content: '', tool_calls: calls },
    });
    const send = vi.fn();
    const turn = runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      { session_id: 'session-1', sender: 'client', content: 'Run checks', platform: 'macos' },
      send,
      mocks.log as any,
      { skipGrouping: true, signal: controller.signal },
    );
    await waitForCondition(() => pendingShellScripts.has('session-1'));
    controller.abort();
    await turn;
    expect(pendingShellScripts.has('session-1')).toBe(false);
    expect(mocks.complete).toHaveBeenCalledTimes(1);
    expect(send.mock.calls.some(([m]) => String(m.content).includes('echo second'))).toBe(false);
    const history = parsedHistoryFromCall(historyUpdateCalls().at(-1)!);
    expect(history.filter((m) => m.role === 'tool').map((m) => m.content)).toEqual([
      expect.stringContaining('execution outcome is unknown'),
      expect.stringContaining('cancelled before tool execution'),
    ]);
    expect(history.some((m) => m.content.includes('failed to call language model'))).toBe(false);
  });

  it('ignores a completion delivered after cancellation', async () => {
    const controller = new AbortController();
    let resolve!: (result: unknown) => void;
    mocks.complete.mockReset().mockImplementation(
      () =>
        new Promise((r) => {
          resolve = r;
        }),
    );
    const send = vi.fn();
    const turn = runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      { session_id: 'session-1', sender: 'client', content: 'Inspect', platform: 'macos' },
      send,
      mocks.log as any,
      { skipGrouping: true, signal: controller.signal },
    );
    await waitForCondition(() => mocks.complete.mock.calls.length === 1);
    expect(mocks.complete.mock.calls[0][2].signal).toBe(controller.signal);
    controller.abort();
    const calls = [{ id: 'late', name: 'web_search', arguments: { query: 'should not execute' } }];
    resolve({
      content: '',
      finish_reason: 'tool_calls',
      model: 'test-model',
      tool_calls: calls,
      assistantMessage: { role: 'assistant', content: '', tool_calls: calls },
    });
    await turn;
    expect(mocks.executeTool).not.toHaveBeenCalled();
    expect(mocks.complete).toHaveBeenCalledTimes(1);
    expect(send.mock.calls.some(([m]) => m.is_error)).toBe(false);
  });

  it('checkpoints repeated results and emits a resumable pause instead of looping forever', async () => {
    const send = vi.fn();
    mocks.complete.mockReset().mockImplementation(async () => {
      const calls = [
        {
          id: `repeat-${mocks.complete.mock.calls.length}`,
          name: 'web_search',
          arguments: { query: 'unchanged' },
        },
      ];
      return {
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: calls,
        assistantMessage: { role: 'assistant', content: '', tool_calls: calls },
      };
    });
    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      { session_id: 'session-1', sender: 'client', content: 'Investigate', platform: 'macos' },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );
    expect(mocks.executeTool).toHaveBeenCalledTimes(9);
    expect(mocks.complete).toHaveBeenCalledTimes(9);
    const history = parsedHistoryFromCall(historyUpdateCalls().at(-1)!);
    expect(history.filter((m) => m.role === 'tool')).toHaveLength(9);
    expect(send.mock.calls.some(([m]) => String(m.content).includes('evidence already seen'))).toBe(
      true,
    );
  });
  it('lets the agent recover at the progress checkpoint before the repetition stop', async () => {
    const send = vi.fn();
    mocks.complete.mockReset().mockImplementation(async (_model, history) => {
      if (history.some((m: any) => m.content.startsWith('Agent progress checkpoint:'))) {
        return {
          content: 'Completed the next action.',
          finish_reason: 'stop',
          model: 'test-model',
          assistantMessage: { role: 'assistant', content: 'Completed the next action.' },
        };
      }
      const calls = [
        {
          id: `r${mocks.complete.mock.calls.length}`,
          name: 'web_search',
          arguments: { query: 'same evidence' },
        },
      ];
      return {
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: calls,
        assistantMessage: { role: 'assistant', content: '', tool_calls: calls },
      };
    });
    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      { session_id: 'session-1', sender: 'client', content: 'Investigate', platform: 'macos' },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );
    expect(mocks.executeTool).toHaveBeenCalledTimes(5);
    expect(
      send.mock.calls.some(([m]) => String(m.content).includes('Completed the next action.')),
    ).toBe(true);
    expect(send.mock.calls.some(([m]) => String(m.content).includes('Paused'))).toBe(false);
  });

  it('requests a milestone after eight silent work rounds and replays it exactly once', async () => {
    let work = 0;
    const send = vi.fn();
    mocks.complete.mockReset().mockImplementation(async (model, _history, options) => {
      let calls;
      if (options?.toolChoice === 'report_progress') {
        expect(options.tools.map((t: any) => t.name)).toEqual(
          expect.arrayContaining(['report_progress', 'shell_script']),
        );
        calls = [
          {
            id: 'milestone',
            name: 'report_progress',
            arguments: {
              summary: 'The eight checks located the failing history path. Next I will fix it.',
            },
          },
        ];
      } else if (work < 8) {
        calls = [
          {
            id: `w${++work}`,
            name: 'web_search',
            arguments: { query: `different evidence ${work}` },
          },
        ];
      } else {
        expect(options.tools.find((t: any) => t.name === 'report_progress').description).toContain(
          'The eight checks',
        );
        return {
          content: '<final_answer>Done</final_answer>',
          finish_reason: 'stop',
          model,
          assistantMessage: { role: 'assistant', content: '<final_answer>Done</final_answer>' },
        };
      }
      return {
        content: '',
        finish_reason: 'tool_calls',
        model,
        tool_calls: calls,
        assistantMessage: { role: 'assistant', content: '', tool_calls: calls },
      };
    });
    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      { session_id: 'session-1', sender: 'client', content: 'Fix history', platform: 'macos' },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );
    expect(mocks.executeTool).toHaveBeenCalledTimes(8);
    expect(mocks.complete).toHaveBeenCalledTimes(10);
    expect(send.mock.calls.filter(([m]) => m.content.startsWith('The eight checks'))).toHaveLength(
      1,
    );
    const history = parsedHistoryFromCall(historyUpdateCalls().at(-1)!);
    const blocks = buildTranscript(history).flatMap((m) => m.blocks ?? []);
    expect(
      blocks.filter((b) => b.kind === 'agentReasoning' && b.text.startsWith('The eight checks')),
    ).toHaveLength(1);
    expect(history.filter((m) => m.role === 'user')).toHaveLength(1);
  });

  it('finishes productive work beyond 120 tool rounds', async () => {
    const send = vi.fn();
    mocks.executeTool.mockImplementation(async (_name, args) => `New evidence: ${args.query}`);
    mocks.complete.mockReset().mockImplementation(async () => {
      const step = mocks.complete.mock.calls.length;
      if (step > 125)
        return {
          content: 'Done after 125 tools.',
          finish_reason: 'stop',
          model: 'test-model',
          assistantMessage: { role: 'assistant', content: 'Done after 125 tools.' },
        };
      const calls = [{ id: `c${step}`, name: 'web_search', arguments: { query: `item ${step}` } }];
      return {
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: calls,
        assistantMessage: { role: 'assistant', content: '', tool_calls: calls },
      };
    });
    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      { session_id: 'session-1', sender: 'client', content: 'Investigate', platform: 'macos' },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );
    expect(mocks.executeTool).toHaveBeenCalledTimes(125);
    expect(send.mock.calls.some(([m]) => String(m.content).includes('Done after 125 tools.'))).toBe(
      true,
    );
  });

  it('keeps the repetition budget across output-length recovery', async () => {
    const send = vi.fn();
    mocks.complete.mockReset().mockImplementation(async () => {
      const step = mocks.complete.mock.calls.length;
      if (step === 5)
        return {
          content: 'truncated',
          finish_reason: 'length',
          model: 'test-model',
          assistantMessage: { role: 'assistant', content: 'truncated' },
        };
      const calls = [
        { id: `repeat-${step}`, name: 'web_search', arguments: { query: 'unchanged' } },
      ];
      return {
        content: '',
        finish_reason: 'tool_calls',
        model: 'test-model',
        tool_calls: calls,
        assistantMessage: { role: 'assistant', content: '', tool_calls: calls },
      };
    });
    await runAgentTurn(
      'session-1',
      { id: 'subscription-1' } as any,
      { session_id: 'session-1', sender: 'client', content: 'Investigate', platform: 'macos' },
      send,
      mocks.log as any,
      { skipGrouping: true },
    );
    expect(mocks.executeTool).toHaveBeenCalledTimes(9);
    expect(mocks.complete).toHaveBeenCalledTimes(10);
    expect(send.mock.calls.some(([m]) => String(m.content).includes('evidence already seen'))).toBe(
      true,
    );
  });
  it('does not generate activity-count messages after long-running shell calls', async () => {
    let now = 100_000;
    const clock = vi.spyOn(Date, 'now').mockImplementation(() => now);
    let mainCalls = 0;
    let shellCalls = 0;
    const send = vi.fn((message) => {
      if (!String(message.content).startsWith('<shell_script>')) return;
      const failed = ++shellCalls === 1;
      now += 90_000;
      pendingShellScripts
        .get('session-1')!
        .resolve(
          failed
            ? 'COMMAND ERROR:\nTypecheck failed.'
            : 'TERMINAL OUTPUT:\n' +
                'Source fixture: tests failing; credentials expired.\n'.repeat(200) +
                '55 tasks successful.',
          failed,
        );
    });
    mocks.complete.mockReset().mockImplementation(async (model) => {
      if (++mainCalls <= 2) {
        const calls = [
          {
            id: `check-${mainCalls}`,
            name: 'shell_script',
            arguments: { script: `check-${mainCalls}` },
          },
        ];
        return {
          content: '',
          finish_reason: 'tool_calls',
          model,
          tool_calls: calls,
          assistantMessage: { role: 'assistant', content: '', tool_calls: calls },
        };
      }
      return {
        content: '<final_answer>Done</final_answer>',
        finish_reason: 'stop',
        model,
        assistantMessage: { role: 'assistant', content: '<final_answer>Done</final_answer>' },
      };
    });
    try {
      await runAgentTurn(
        'session-1',
        { id: 'subscription-1' } as any,
        { session_id: 'session-1', sender: 'client', content: 'Fix it', platform: 'macos' },
        send,
        mocks.log as any,
        { skipGrouping: true },
      );
      const summaries = parsedHistoryFromCall(historyUpdateCalls().at(-1)!)
        .filter(
          (message) =>
            message.role === 'assistant' && message.content.startsWith('<progress_summary>'),
        )
        .map((message) => message.content);
      expect(summaries).toEqual([]);
      const history = parsedHistoryFromCall(historyUpdateCalls().at(-1)!);
      expect(history.some((m) => m.content.startsWith('Progress update delivered.'))).toBe(false);
      expect(send.mock.calls.some(([m]) => m.content.startsWith('Received '))).toBe(false);
      expect(mocks.complete).toHaveBeenCalledTimes(3);
    } finally {
      clock.mockRestore();
    }
  });

  it('sends and persists only the model milestone during long-running tools', async () => {
    let now = 100_000;
    const clock = vi.spyOn(Date, 'now').mockImplementation(() => now);
    const send = vi.fn();
    let mainCalls = 0;
    mocks.executeTool.mockImplementation(async () => {
      now += 90_000;
      return 'Validation: 79 tests passed.';
    });
    mocks.complete.mockReset().mockImplementation(async (model) => {
      if (++mainCalls === 1) {
        const calls = [
          { id: 'work', name: 'web_search', arguments: { query: 'validation result' } },
        ];
        return {
          content:
            '<progress_summary>The diagnosis is confirmed; I am verifying the fix.</progress_summary>',
          finish_reason: 'tool_calls',
          model,
          tool_calls: calls,
          assistantMessage: {
            role: 'assistant',
            content:
              '<progress_summary>The diagnosis is confirmed; I am verifying the fix.</progress_summary>',
            tool_calls: calls,
          },
        };
      }
      return {
        content: '<final_answer>Done</final_answer>',
        finish_reason: 'stop',
        model,
        assistantMessage: { role: 'assistant', content: '<final_answer>Done</final_answer>' },
      };
    });
    try {
      await runAgentTurn(
        'session-1',
        { id: 'subscription-1' } as any,
        { session_id: 'session-1', sender: 'client', content: 'Fix it', platform: 'macos' },
        send,
        mocks.log as any,
        { skipGrouping: true },
      );
      expect(send.mock.calls.map(([msg]) => msg)).toContainEqual(
        expect.objectContaining({
          content: 'The diagnosis is confirmed; I am verifying the fix.',
          is_error: false,
          is_terminal_output: false,
        }),
      );
      const history = parsedHistoryFromCall(historyUpdateCalls().at(-1)!);
      expect(
        history.some(
          (m) =>
            m.content ===
            '<progress_summary>The diagnosis is confirmed; I am verifying the fix.</progress_summary>',
        ),
      ).toBe(true);
      expect(history.some((m) => m.content.startsWith('Progress update delivered.'))).toBe(false);
      expect(send.mock.calls.some(([m]) => m.content.startsWith('Received '))).toBe(false);
      expect(mainCalls).toBe(2);
      expect(mocks.complete).toHaveBeenCalledTimes(2);
      const mainRequest = mocks.complete.mock.calls
        .filter(([model]) => model === 'test-model')
        .at(-1)![1];
      expect(mainRequest.at(-1)).toMatchObject({
        role: 'tool',
        content: 'Validation: 79 tests passed.',
      });
    } finally {
      clock.mockRestore();
    }
  });

  describe('progress-only response recovery', () => {
    const summary =
      'Received 6 tool results since the last update. The latest command reported success. Work is continuing.';
    const progress = `<progress_summary>${summary}</progress_summary>`;
    const completion = (content: string, finish_reason = 'stop') => ({
      content,
      finish_reason,
      model: 'test-model',
      assistantMessage: { role: 'assistant', content },
    });
    const toolCompletion = (id: string) => {
      const calls = [{ id, name: 'web_search', arguments: { query: id } }];
      return {
        ...completion('', 'tool_calls'),
        tool_calls: calls,
        assistantMessage: { role: 'assistant', content: '', tool_calls: calls },
      };
    };
    const run = (send: AgentSendFn, options = {}) =>
      runAgentTurn(
        'session-1',
        { id: 'subscription-1' } as any,
        { session_id: 'session-1', sender: 'client', content: 'Finish the fix', platform: 'macos' },
        send,
        mocks.log as any,
        { skipGrouping: true, ...options },
      );

    it.each([
      { afterTools: false, nested: false },
      { afterTools: true, nested: false },
      { afterTools: false, nested: true },
      { afterTools: true, nested: true },
    ])('continues in the same turn with existing evidence: %j', async ({ afterTools, nested }) => {
      mocks.complete.mockReset();
      if (afterTools) mocks.complete.mockResolvedValueOnce(toolCompletion('inspect'));
      mocks.complete
        .mockResolvedValueOnce(
          completion(nested ? `<final_answer>${progress}</final_answer>` : progress),
        )
        .mockResolvedValueOnce(toolCompletion('verify'))
        .mockResolvedValueOnce(completion('<final_answer>Fixed and verified.</final_answer>'));
      const send = vi.fn();
      await run(send);
      expect(mocks.complete).toHaveBeenCalledTimes(afterTools ? 4 : 3);
      expect(mocks.executeTool).toHaveBeenCalledTimes(afterTools ? 2 : 1);
      expect(send.mock.calls.map(([m]) => m.content)).toContain(summary);
      const finals = send.mock.calls
        .map(([m]) => m.content)
        .filter((c) => c.includes('<final_answer>'));
      expect(finals).toEqual(['<final_answer>Fixed and verified.</final_answer>']);
      const history = parsedHistoryFromCall(historyUpdateCalls().at(-1)!);
      expect(history.some((m) => m.content === progress)).toBe(true);
      expect(history.filter((m) => m.content.includes('<user_input>'))).toHaveLength(1);
      expect(
        mocks.log.info.mock.calls.filter(([message]) => message === 'Starting agent turn'),
      ).toHaveLength(1);
      const request = mocks.complete.mock.calls[afterTools ? 2 : 1][1];
      expect(request.at(-1)).toMatchObject({
        role: 'user',
        content: expect.stringContaining('Progress-only response recovery:'),
      });
      if (afterTools)
        expect(request.some((m: any) => m.role === 'tool' && m.tool_call_id === 'inspect')).toBe(
          true,
        );
      const transcript = buildTranscript(history as any);
      expect(transcript.filter((m) => m.role === 'user')).toHaveLength(1);
      expect(JSON.stringify(transcript)).not.toContain('Progress-only response recovery:');
    });

    it('keeps running through repeated progress updates until tools and a real final answer', async () => {
      mocks.complete.mockReset();
      for (let i = 0; i < 8; i++) {
        mocks.complete.mockResolvedValueOnce(
          completion(`<final_answer>${progress}</final_answer>`),
        );
      }
      mocks.complete
        .mockResolvedValueOnce(toolCompletion('next-action'))
        .mockResolvedValueOnce(completion('<final_answer>Fixed and verified.</final_answer>'));
      const send = vi.fn();
      await run(send);
      expect(mocks.complete).toHaveBeenCalledTimes(10);
      expect(mocks.executeTool).toHaveBeenCalledTimes(1);
      expect(send.mock.calls.some(([m]) => m.is_error)).toBe(false);
      expect(
        send.mock.calls.map(([m]) => m.content).filter((c) => c.includes('<final_answer>')),
      ).toEqual(['<final_answer>Fixed and verified.</final_answer>']);
      expect(
        mocks.log.info.mock.calls.filter(([message]) => message === 'Starting agent turn'),
      ).toHaveLength(1);
    });

    it('honors cancellation after many progress-only continuations without fabricating a final answer', async () => {
      const controller = new AbortController();
      let responses = 0;
      mocks.complete.mockReset().mockImplementation(async () => {
        if (++responses === 9) {
          controller.abort();
          return toolCompletion('must-not-run');
        }
        return completion(progress);
      });
      const send = vi.fn();
      await run(send, { signal: controller.signal });
      expect(mocks.complete).toHaveBeenCalledTimes(9);
      expect(mocks.complete.mock.calls[8][2].signal).toBe(controller.signal);
      expect(mocks.executeTool).not.toHaveBeenCalled();
      expect(send.mock.calls.some(([m]) => m.content.includes('<final_answer>'))).toBe(false);
    });

    it('applies steering received during progress recovery before acting on a stale response', async () => {
      mocks.complete
        .mockReset()
        .mockResolvedValueOnce(completion(progress))
        .mockImplementationOnce(async () => {
          enqueueSteeringMessage(
            'session-1',
            {
              session_id: 'session-1',
              sender: 'client',
              content: 'Only report the status now.',
              is_steering: true,
              steering_id: 'progress-steer',
            },
            mocks.log as any,
          );
          return toolCompletion('stale-action');
        })
        .mockResolvedValueOnce(completion('<final_answer>Status reported.</final_answer>'));
      const send = vi.fn();
      await run(send);
      expect(mocks.complete).toHaveBeenCalledTimes(3);
      expect(mocks.executeTool).not.toHaveBeenCalled();
      expect(send.mock.calls.map(([m]) => m)).toContainEqual(
        expect.objectContaining({
          steering_id: 'progress-steer',
          steering_status: 'applied',
        }),
      );
      expect(send.mock.calls.map(([m]) => m.content)).toContain(
        '<final_answer>Status reported.</final_answer>',
      );
    });

    it('allows substantive final text alongside progress without a recovery request', async () => {
      const content = `${progress}<final_answer>Fixed and verified.</final_answer>`;
      mocks.complete.mockReset().mockResolvedValueOnce(completion(content));
      const send = vi.fn();
      await run(send);
      expect(mocks.complete).toHaveBeenCalledTimes(1);
      expect(send.mock.calls.map(([m]) => m.content)).toContain(content);
    });

    it('handles output truncation during progress recovery', async () => {
      mocks.complete
        .mockReset()
        .mockResolvedValueOnce(completion(progress))
        .mockResolvedValueOnce(completion('<final_answer>Cut off', 'length'))
        .mockResolvedValueOnce(completion('<final_answer>Verified.</final_answer>'));
      const send = vi.fn();
      await run(send);
      expect(mocks.complete).toHaveBeenCalledTimes(3);
      expect(
        send.mock.calls.map(([m]) => m.content).filter((c) => c.includes('<final_answer>')),
      ).toEqual(['<final_answer>Verified.</final_answer>']);
    });

    it('recovers scheduled tasks without sending live progress messages', async () => {
      mocks.complete
        .mockReset()
        .mockResolvedValueOnce(completion(progress))
        .mockResolvedValueOnce(completion('Task finished.'));
      const send = vi.fn();
      await run(send, { isCronJob: true });
      expect(mocks.complete).toHaveBeenCalledTimes(2);
      expect(send.mock.calls.map(([m]) => m.content)).not.toContain(summary);
      expect(send.mock.calls.map(([m]) => m.content)).toContain(
        '<final_answer>\nTask finished.\n</final_answer>',
      );
    });
  });
});

// Windows cannot remove the isolated SQLite sandbox while this pool is open.
afterAll(async () => {
  const { sequelize } = await import('../db');
  await sequelize.close();
});
