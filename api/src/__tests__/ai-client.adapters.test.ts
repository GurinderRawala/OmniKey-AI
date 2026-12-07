/**
 * Per-provider adapter tests for temperature handling.
 *
 * The three SDKs (`openai`, `@anthropic-ai/sdk`, `@google/genai`) are mocked
 * at the module boundary using `vi.mock`. Mock spies are declared inside a
 * `vi.hoisted()` block so they are available when `vi.mock` factories run
 * (vi.mock is hoisted to the top of the file).
 *
 * These tests never contact any real API.
 */

import { describe, it, expect, vi, beforeEach } from 'vitest';
import { EventEmitter } from 'node:events';
import { PassThrough } from 'node:stream';

const mocks = vi.hoisted(() => ({
  settings: vi.fn(async () => ({ usageRecordingEnabled: true })),
  httpRequest: vi.fn(),
  openaiFetch: undefined as unknown,
  anthropicFetch: undefined as unknown,
  openaiCreate: vi.fn(),
  openaiImage: vi.fn(),
  geminiImage: vi.fn(),
  responsesCreate: vi.fn(),
  responsesStream: vi.fn(),
  anthropicCreate: vi.fn(),
  anthropicStream: vi.fn(),
  geminiGenerate: vi.fn(),
  geminiGenerateStream: vi.fn(),
}));

vi.mock('https', () => ({ request: mocks.httpRequest }));

vi.mock('openai', () => ({
  default: class MockOpenAI {
    chat = { completions: { create: mocks.openaiCreate } };
    responses = { create: mocks.responsesCreate, stream: mocks.responsesStream };
    images = { generate: mocks.openaiImage };
    constructor(opts: { fetch: unknown }) {
      mocks.openaiFetch = opts.fetch;
    }
  },
}));

vi.mock('@anthropic-ai/sdk', () => ({
  default: class MockAnthropic {
    messages = { create: mocks.anthropicCreate, stream: mocks.anthropicStream };
    constructor(opts: { fetch: unknown }) {
      mocks.anthropicFetch = opts.fetch;
    }
  },
}));

vi.mock('@google/genai', () => ({
  GoogleGenAI: class MockGoogleGenAI {
    models = {
      generateContent: mocks.geminiGenerate,
      generateContentStream: mocks.geminiGenerateStream,
      generateImages: mocks.geminiImage,
    };
    constructor(_opts: unknown) {}
  },
  // The adapter file imports these as types-only but they still need to resolve.
  Content: class {},
  Tool: class {},
}));

import { AIClient, type AIMessage } from '../ai-client';
import { withUsageContext } from '../usageContext';
import { deliverUsageEvent } from '../usageRecorder';
vi.mock('../usageRecorder', () => ({ deliverUsageEvent: vi.fn(async () => undefined) }));
vi.mock('../agentSettingsStore', () => ({
  getAgentSettings: mocks.settings,
}));

const messages = [{ role: 'user' as const, content: 'hello' }];

function asAsyncIterable<T>(chunks: T[]): AsyncIterable<T> {
  return {
    [Symbol.asyncIterator]: async function* () {
      for (const c of chunks) yield c;
    },
  };
}

beforeEach(() => {
  mocks.settings.mockReset().mockResolvedValue({ usageRecordingEnabled: true });
  vi.mocked(deliverUsageEvent).mockClear();
  mocks.openaiImage.mockReset();
  mocks.geminiImage.mockReset();
  mocks.openaiCreate.mockReset();
  mocks.responsesCreate.mockReset();
  mocks.responsesStream.mockReset();
  mocks.anthropicCreate.mockReset();
  mocks.anthropicStream.mockReset();
  mocks.geminiGenerate.mockReset();
  mocks.geminiGenerateStream.mockReset();
});

// ---------------------------------------------------------------------------
// OpenAI
// ---------------------------------------------------------------------------

describe('OpenAIAdapter temperature handling', () => {
  function mockCompleteResponse() {
    mocks.openaiCreate.mockResolvedValueOnce({
      choices: [{ message: { content: 'ok', tool_calls: undefined }, finish_reason: 'stop' }],
      usage: { prompt_tokens: 1, completion_tokens: 1, total_tokens: 2 },
    });
  }

  it('complete: passes temperature for gpt-4o-mini', async () => {
    mocks.responsesCreate.mockResolvedValueOnce({
      output: [{ type: 'message', content: [{ type: 'output_text', text: 'ok' }] }],
      usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
    });
    const client = new AIClient('openai', 'sk-test');
    await client.complete('gpt-4o-mini', messages, { temperature: 0.42 });
    const body = mocks.responsesCreate.mock.calls[0][0];
    expect(body).toHaveProperty('temperature', 0.42);
    expect(mocks.openaiCreate).not.toHaveBeenCalled();
  });

  it.each(['gpt-5', 'gpt-5-mini', 'gpt-5.1', 'gpt-5.5', 'gpt-6-astra'])(
    'complete: omits temperature for %s (Responses API path)',
    async (model) => {
      mocks.responsesCreate.mockResolvedValueOnce({
        output: [{ type: 'message', content: [{ type: 'output_text', text: 'ok' }] }],
        usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
      });
      const client = new AIClient('openai', 'sk-test');
      await client.complete(model, messages, { temperature: 0.42 });
      const body = mocks.responsesCreate.mock.calls[0][0];
      expect(body).not.toHaveProperty('temperature');
      expect(mocks.openaiCreate).not.toHaveBeenCalled();
    },
  );

  it('complete: sends Astra function tools through Responses API', async () => {
    mocks.responsesCreate.mockResolvedValueOnce({
      output: [{ type: 'message', content: [{ type: 'output_text', text: 'ok' }] }],
      usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
    });
    const client = new AIClient('openai', 'sk-test');
    await client.complete('gpt-6-astra', messages, {
      tools: [
        {
          name: 'lookup',
          description: 'Look something up',
          parameters: { type: 'object', properties: {} },
        },
      ],
    });

    expect(mocks.openaiCreate).not.toHaveBeenCalled();
    expect(mocks.responsesCreate.mock.calls[0][0].tools).toEqual([
      expect.objectContaining({ type: 'function', name: 'lookup' }),
    ]);
  });

  it('complete: forwards maxTokens as max_output_tokens on Responses API path', async () => {
    mocks.responsesCreate.mockResolvedValueOnce({
      output: [{ type: 'message', content: [{ type: 'output_text', text: 'ok' }] }],
      usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
    });
    const client = new AIClient('openai', 'sk-test');
    await client.complete('gpt-5.1', messages, { maxTokens: 123 });
    const body = mocks.responsesCreate.mock.calls[0][0];
    expect(body).toHaveProperty('max_output_tokens', 123);
  });

  it.each(['o1', 'o3-mini', 'o4-mini'])(
    'complete: routes reasoning model %s through Responses and omits temperature',
    async (model) => {
      mocks.responsesCreate.mockResolvedValueOnce({
        output: [{ type: 'message', content: [{ type: 'output_text', text: 'ok' }] }],
        usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
      });
      const client = new AIClient('openai', 'sk-test');
      await client.complete(model, messages, { temperature: 0.7 });
      const body = mocks.responsesCreate.mock.calls[0][0];
      expect(body).not.toHaveProperty('temperature');
      expect(mocks.openaiCreate).not.toHaveBeenCalled();
    },
  );

  it('streamComplete: passes temperature for gpt-4o-mini', async () => {
    const stream: any = asAsyncIterable([{ type: 'response.output_text.delta', delta: 'ok' }]);
    stream.finalResponse = vi.fn().mockResolvedValue({
      usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
    });
    mocks.responsesStream.mockReturnValueOnce(stream);
    const client = new AIClient('openai', 'sk-test');
    await client.streamComplete('gpt-4o-mini', messages, { temperature: 0.31 }, () => {});
    const body = mocks.responsesStream.mock.calls[0][0];
    expect(body).toHaveProperty('temperature', 0.31);
    expect(mocks.openaiCreate).not.toHaveBeenCalled();
  });

  it.each(['gpt-5', 'gpt-5-mini', 'gpt-5.1', 'gpt-5.5', 'gpt-6-astra'])(
    'streamComplete: omits temperature for %s (Responses API path)',
    async (model) => {
      const stream: any = asAsyncIterable([{ type: 'response.output_text.delta', delta: 'ok' }]);
      stream.finalResponse = vi.fn().mockResolvedValue({
        usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
      });
      mocks.responsesStream.mockReturnValueOnce(stream);
      const client = new AIClient('openai', 'sk-test');
      await client.streamComplete(model, messages, { temperature: 0.31 }, () => {});
      const body = mocks.responsesStream.mock.calls[0][0];
      expect(body).not.toHaveProperty('temperature');
      expect(mocks.openaiCreate).not.toHaveBeenCalled();
    },
  );

  it('streamComplete: forwards maxTokens as max_output_tokens on Responses API path', async () => {
    const stream: any = asAsyncIterable([{ type: 'response.output_text.delta', delta: 'ok' }]);
    stream.finalResponse = vi.fn().mockResolvedValue({
      usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
    });
    mocks.responsesStream.mockReturnValueOnce(stream);
    const client = new AIClient('openai', 'sk-test');
    await client.streamComplete('gpt-5.1', messages, { maxTokens: 456 }, () => {});
    const body = mocks.responsesStream.mock.calls[0][0];
    expect(body).toHaveProperty('max_output_tokens', 456);
  });

  it('streamComplete: omits temperature even when caller passes empty options for gpt-5.5', async () => {
    const stream: any = asAsyncIterable([{ type: 'response.output_text.delta', delta: 'ok' }]);
    stream.finalResponse = vi.fn().mockResolvedValue({
      usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
    });
    mocks.responsesStream.mockReturnValueOnce(stream);
    const client = new AIClient('openai', 'sk-test');
    await client.streamComplete('gpt-5.5', messages, {}, () => {});
    const body = mocks.responsesStream.mock.calls[0][0];
    expect(body).not.toHaveProperty('temperature');
  });

  it('complete: uses prompt_cache_options ttl for gpt-5.6', async () => {
    mocks.responsesCreate.mockResolvedValueOnce({
      output: [{ type: 'message', content: [{ type: 'output_text', text: 'ok' }] }],
      usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
    });
    const client = new AIClient('openai', 'sk-test');
    await client.complete('gpt-5.6', messages, {
      enablePromptCache: true,
      promptCacheTtl: '30m',
      promptCacheRetention: '24h',
    });
    const body = mocks.responsesCreate.mock.calls[0][0];
    expect(body).toHaveProperty('prompt_cache_options', { ttl: '30m' });
    expect(body).not.toHaveProperty('prompt_cache_retention');
  });

  it.each([['gpt-5.5', 'responses'] as const, ['gpt-4-turbo', 'chat'] as const])(
    'complete: still supports prompt_cache_retention for %s',
    async (model, apiPath) => {
      if (apiPath === 'responses') {
        mocks.responsesCreate.mockResolvedValueOnce({
          output: [{ type: 'message', content: [{ type: 'output_text', text: 'ok' }] }],
          usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
        });
      } else {
        mockCompleteResponse();
      }
      const client = new AIClient('openai', 'sk-test');
      await client.complete(model, messages, {
        enablePromptCache: true,
        promptCacheRetention: '24h',
      });
      const body =
        apiPath === 'responses'
          ? mocks.responsesCreate.mock.calls[0][0]
          : mocks.openaiCreate.mock.calls[0][0];
      expect(body).toHaveProperty('prompt_cache_retention', '24h');
      expect(body).not.toHaveProperty('prompt_cache_options');
    },
  );

  it('streamComplete: uses 0.3 default for supported model when caller omits temperature', async () => {
    const stream: any = asAsyncIterable([{ type: 'response.output_text.delta', delta: 'ok' }]);
    stream.finalResponse = vi.fn().mockResolvedValue({
      usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
    });
    mocks.responsesStream.mockReturnValueOnce(stream);
    const client = new AIClient('openai', 'sk-test');
    await client.streamComplete('gpt-4o-mini', messages, {}, () => {});
    const body = mocks.responsesStream.mock.calls[0][0];
    expect(body).toHaveProperty('temperature', 0.3);
  });
});

// ---------------------------------------------------------------------------
// Anthropic
// ---------------------------------------------------------------------------

describe('AnthropicAdapter temperature handling', () => {
  function mockCompleteResponse() {
    mocks.anthropicCreate.mockResolvedValueOnce({
      content: [{ type: 'text', text: 'ok' }],
      stop_reason: 'end_turn',
      usage: { input_tokens: 1, output_tokens: 1 },
    });
  }

  function mockStreamResponse() {
    const finalMessage = vi.fn().mockResolvedValue({
      usage: { input_tokens: 1, output_tokens: 1 },
    });
    const stream: any = asAsyncIterable([
      { type: 'content_block_delta', delta: { type: 'text_delta', text: 'ok' } },
    ]);
    stream.finalMessage = finalMessage;
    mocks.anthropicStream.mockReturnValueOnce(stream);
  }

  it('complete: passes temperature for claude-sonnet-4-5', async () => {
    mockCompleteResponse();
    const client = new AIClient('anthropic', 'sk-anthropic-test');
    await client.complete('claude-sonnet-4-5', messages, { temperature: 0.42 });
    const body = mocks.anthropicCreate.mock.calls[0][0];
    expect(body).toHaveProperty('temperature', 0.42);
  });

  it.each([
    'claude-haiku-4-5-20251001',
    'claude-opus-4-5',
    'claude-opus-4-5-20251101',
    'claude-opus-4-6',
  ])('complete: passes temperature for supported model %s', async (model) => {
    mockCompleteResponse();
    const client = new AIClient('anthropic', 'sk-anthropic-test');
    await client.complete(model, messages, { temperature: 0.5 });
    const body = mocks.anthropicCreate.mock.calls[0][0];
    expect(body).toHaveProperty('temperature', 0.5);
  });

  it.each([
    'claude-opus-4-7',
    'claude-opus-4-7-20260101',
    'claude-opus-5',
    'claude-fable-5',
    'claude-sonnet-5',
    'claude-sonnet-4-6',
  ])('complete: omits temperature for unsupported model %s', async (model) => {
    mockCompleteResponse();
    const client = new AIClient('anthropic', 'sk-anthropic-test');
    await client.complete(model, messages, { temperature: 0.5 });
    const body = mocks.anthropicCreate.mock.calls[0][0];
    expect(body).not.toHaveProperty('temperature');
  });

  it('streamComplete: passes temperature for claude-sonnet-4-5', async () => {
    mockStreamResponse();
    const client = new AIClient('anthropic', 'sk-anthropic-test');
    await client.streamComplete('claude-sonnet-4-5', messages, { temperature: 0.6 }, () => {});
    const body = mocks.anthropicStream.mock.calls[0][0];
    expect(body).toHaveProperty('temperature', 0.6);
  });

  it('streamComplete: omits temperature for claude-opus-5', async () => {
    mockStreamResponse();
    const client = new AIClient('anthropic', 'sk-anthropic-test');
    await client.streamComplete('claude-opus-5', messages, { temperature: 0.6 }, () => {});
    const body = mocks.anthropicStream.mock.calls[0][0];
    expect(body).not.toHaveProperty('temperature');
  });

  it('complete: folds steering text into the tool-result user message', async () => {
    mockCompleteResponse();
    const history: AIMessage[] = [
      { role: 'user', content: '<user_input>\nSearch first.\n</user_input>' },
      {
        role: 'assistant',
        content: '',
        tool_calls: [{ id: 'call-1', name: 'web_search', arguments: { query: 'old' } }],
      },
      {
        role: 'tool',
        tool_call_id: 'call-1',
        tool_name: 'web_search',
        content: 'tool output',
      },
      {
        role: 'user',
        content:
          '<user_steering priority="current_turn" semantics="newer_user_guidance">\nUse this update.\n</user_steering>',
      },
    ];

    const client = new AIClient('anthropic', 'sk-anthropic-test');
    await client.complete('claude-sonnet-4-5', history, {});

    const body = mocks.anthropicCreate.mock.calls[0][0];
    expect(body.messages.map((message: { role: string }) => message.role)).toEqual([
      'user',
      'assistant',
      'user',
    ]);
    const finalUser = body.messages.at(-1);
    expect(Array.isArray(finalUser.content)).toBe(true);
    expect(finalUser.content).toEqual(
      expect.arrayContaining([
        expect.objectContaining({
          type: 'tool_result',
          tool_use_id: 'call-1',
          content: 'tool output',
        }),
        expect.objectContaining({
          type: 'text',
          text: expect.stringContaining('Use this update.'),
        }),
      ]),
    );
  });
});

// ---------------------------------------------------------------------------
// Gemini
// ---------------------------------------------------------------------------

describe('GeminiAdapter temperature handling', () => {
  function mockCompleteResponse() {
    mocks.geminiGenerate.mockResolvedValueOnce({
      candidates: [
        {
          content: { parts: [{ text: 'ok' }] },
          finishReason: 'STOP',
        },
      ],
      usageMetadata: { promptTokenCount: 1, candidatesTokenCount: 1, totalTokenCount: 2 },
    });
  }

  function mockStreamResponse() {
    mocks.geminiGenerateStream.mockResolvedValueOnce(
      asAsyncIterable([
        { text: 'ok' },
        {
          text: '',
          usageMetadata: { promptTokenCount: 1, candidatesTokenCount: 1, totalTokenCount: 2 },
        },
      ]),
    );
  }

  it.each(['gemini-2.5-flash', 'gemini-2.5-pro', 'gemini-3-pro'])(
    'complete: passes temperature for %s (all Gemini models accept it)',
    async (model) => {
      mockCompleteResponse();
      const client = new AIClient('gemini', 'gemini-test-key');
      await client.complete(model, messages, { temperature: 0.42 });
      const body = mocks.geminiGenerate.mock.calls[0][0];
      expect(body.config).toHaveProperty('temperature', 0.42);
    },
  );

  it('streamComplete: passes temperature for gemini-2.5-pro', async () => {
    mockStreamResponse();
    const client = new AIClient('gemini', 'gemini-test-key');
    await client.streamComplete('gemini-2.5-pro', messages, { temperature: 0.31 }, () => {});
    const body = mocks.geminiGenerateStream.mock.calls[0][0];
    expect(body.config).toHaveProperty('temperature', 0.31);
  });

  it('streamComplete: applies default 0.3 when caller omits temperature', async () => {
    mockStreamResponse();
    const client = new AIClient('gemini', 'gemini-test-key');
    await client.streamComplete('gemini-2.5-pro', messages, {}, () => {});
    const body = mocks.geminiGenerateStream.mock.calls[0][0];
    expect(body.config).toHaveProperty('temperature', 0.3);
  });

  it('complete: folds steering text into the function-response user content', async () => {
    mockCompleteResponse();
    const history: AIMessage[] = [
      { role: 'user', content: '<user_input>\nSearch first.\n</user_input>' },
      {
        role: 'assistant',
        content: '',
        tool_calls: [{ id: 'call-1', name: 'web_search', arguments: { query: 'old' } }],
      },
      {
        role: 'tool',
        tool_call_id: 'call-1',
        tool_name: 'web_search',
        content: 'tool output',
      },
      {
        role: 'user',
        content:
          '<user_steering priority="current_turn" semantics="newer_user_guidance">\nUse this update.\n</user_steering>',
      },
    ];

    const client = new AIClient('gemini', 'gemini-test-key');
    await client.complete('gemini-2.5-pro', history, {});

    const body = mocks.geminiGenerate.mock.calls[0][0];
    expect(body.contents.map((content: { role: string }) => content.role)).toEqual([
      'user',
      'model',
      'user',
    ]);
    const finalUser = body.contents.at(-1);
    expect(finalUser.parts).toEqual(
      expect.arrayContaining([
        expect.objectContaining({
          functionResponse: expect.objectContaining({
            name: 'web_search',
            response: { result: 'tool output' },
          }),
        }),
        expect.objectContaining({
          text: expect.stringContaining('Use this update.'),
        }),
      ]),
    );
  });
});

describe('completion cancellation', () => {
  it.each(['openai', 'anthropic', 'gemini', 'nemotron'] as const)(
    'forwards cancellation to %s and keeps the output budget',
    async (provider) => {
      mocks.responsesCreate.mockResolvedValue({ output: [], status: 'completed' });
      mocks.openaiCreate.mockResolvedValue({
        choices: [{ message: { content: 'ok' }, finish_reason: 'stop' }],
      });
      mocks.anthropicCreate.mockResolvedValue({
        content: [{ type: 'text', text: 'ok' }],
        stop_reason: 'end_turn',
        usage: { input_tokens: 1, output_tokens: 1 },
      });
      mocks.geminiGenerate.mockResolvedValue({
        candidates: [{ content: { parts: [{ text: 'ok' }] }, finishReason: 'STOP' }],
      });
      const controller = new AbortController();
      const client = new AIClient(provider, 'test');
      await client.complete('test-model', messages, { signal: controller.signal, maxTokens: 2400 });
      const calls =
        provider === 'anthropic'
          ? mocks.anthropicCreate.mock.calls
          : provider === 'gemini'
            ? mocks.geminiGenerate.mock.calls
            : mocks.responsesCreate.mock.calls.length
              ? mocks.responsesCreate.mock.calls
              : mocks.openaiCreate.mock.calls;
      if (provider === 'gemini') {
        expect(calls[0][0].config.abortSignal).toBe(controller.signal);
        expect(calls[0][0].config.maxOutputTokens).toBe(2400);
      } else {
        expect(calls[0][1].signal).toBe(controller.signal);
        expect(calls[0][0].max_tokens ?? calls[0][0].max_output_tokens).toBe(2400);
      }
    },
  );

  it('does not downgrade or retry a cancelled Nemotron Responses request', async () => {
    const controller = new AbortController();
    const error = new Error('aborted');
    mocks.responsesCreate.mockImplementation(async () => {
      controller.abort();
      throw error;
    });
    const client = new AIClient('nemotron', 'test', { nemotronResponsesApiEnabled: true });
    await expect(client.complete('model', messages, { signal: controller.signal })).rejects.toBe(
      error,
    );
    expect(mocks.openaiCreate).not.toHaveBeenCalled();
  });
});

describe('image generation cancellation', () => {
  it.each(['openai', 'gemini'] as const)('forwards image cancellation to %s', async (provider) => {
    mocks.openaiImage.mockResolvedValue({ data: [{ b64_json: 'aW1hZ2U=' }] });
    mocks.geminiImage.mockResolvedValue({
      generatedImages: [{ image: { imageBytes: 'aW1hZ2U=', mimeType: 'image/png' } }],
    });
    const controller = new AbortController();
    await new AIClient(provider, 'test').generateImage({
      prompt: 'Test image',
      signal: controller.signal,
    });
    if (provider === 'openai')
      expect(mocks.openaiImage.mock.calls[0][1].signal).toBe(controller.signal);
    else expect(mocks.geminiImage.mock.calls[0][0].config.abortSignal).toBe(controller.signal);
  });
});

describe('Gemini inclusive reasoning usage', () => {
  it.each([false, true])(
    'normalizes reasoning without adding it to provider total twice (stream=%s)',
    async (stream) => {
      const client = new AIClient('gemini', 'test');
      const chunk = {
        text: 'hello',
        candidates: [{ content: { parts: [{ text: 'hello' }] }, finishReason: 'STOP' }],
        usageMetadata: {
          promptTokenCount: 100,
          candidatesTokenCount: 20,
          thoughtsTokenCount: 50,
          totalTokenCount: 170,
        },
      };
      mocks.geminiGenerate.mockResolvedValue(chunk);
      mocks.geminiGenerateStream.mockResolvedValue(asAsyncIterable([chunk]));
      const result = stream
        ? await client.streamComplete('gemini-test', messages, {}, () => undefined)
        : await client.complete('gemini-test', messages);
      expect(result.usage).toMatchObject({
        prompt_tokens: 100,
        completion_tokens: 70,
        reasoning_tokens: 50,
        total_tokens: 170,
      });
    },
  );
  it('handles absent optional fields and derives a missing total', async () => {
    const client = new AIClient('gemini', 'test');
    mocks.geminiGenerate.mockResolvedValue({
      text: '',
      usageMetadata: {
        promptTokenCount: 100,
        candidatesTokenCount: 20,
        thoughtsTokenCount: 50,
        toolUsePromptTokenCount: 5,
      },
      candidates: [],
    });
    expect((await client.complete('gemini-test', messages)).usage).toMatchObject({
      prompt_tokens: 105,
      completion_tokens: 70,
      reasoning_tokens: 50,
      total_tokens: 175,
    });
    mocks.geminiGenerate.mockResolvedValue({ text: '', usageMetadata: {}, candidates: [] });
    expect((await client.complete('gemini-test', messages)).usage).toMatchObject({
      prompt_tokens: 0,
      completion_tokens: 0,
      reasoning_tokens: 0,
      total_tokens: 0,
    });
  });
});

describe('request-scoped provider metering', () => {
  const context = { subscriptionId: 'owner', sessionId: 'session', mode: 'agent' as const };
  const events = () => vi.mocked(deliverUsageEvent).mock.calls.map((call) => call[1]);
  it('records usage once and marks results so existing callbacks cannot double count', async () => {
    const client = new AIClient('openai', 'key');
    mocks.openaiCreate.mockResolvedValue({
      model: 'gpt-4',
      choices: [{ message: { content: 'ok' }, finish_reason: 'stop' }],
      usage: { prompt_tokens: 100, completion_tokens: 20, total_tokens: 120 },
    });
    const result = await withUsageContext(context, () => client.complete('gpt-4', messages));
    expect(events()).toHaveLength(1);
    expect(events()[0]).toMatchObject({
      ...context,
      provider: 'openai',
      usage: { total_tokens: 120 },
    });
    expect(result.usage?.event_id).toBe(events()[0].id);
  });
  it('meters classification and authentication under distinct purposes', async () => {
    const { classifyGroup } = await import('../agent/sessionGrouping/llm/classifyGroup');
    const { isPageAuthenticated } = await import('../web-search/llm-auth-check');
    const { logger } = await import('../logger');
    const reply = (content: string) => ({
      model: 'helper',
      output: [{ type: 'message', content: [{ type: 'output_text', text: content }] }],
      usage: { input_tokens: 10, output_tokens: 2, total_tokens: 12 },
    });
    mocks.responsesCreate
      .mockResolvedValueOnce(reply('{"groupName":"Widget"}'))
      .mockResolvedValueOnce(reply('yes'));
    await withUsageContext({ ...context, mode: 'classification' }, () =>
      classifyGroup(['Implement widgets for the Widget application'], []),
    );
    await withUsageContext(context, () =>
      isPageAuthenticated(
        'Private project details',
        'https://internal.example.test/private',
        logger,
      ),
    );
    expect(events().map((e) => e.mode)).toEqual(['classification', 'authentication']);
    expect(events().every((e) => e.subscriptionId === 'owner' && e.sessionId === 'session')).toBe(
      true,
    );
  });
  it('retains supplied usage on provider failures and records unknown usage separately', async () => {
    const client = new AIClient('openai', 'key');
    mocks.openaiCreate.mockRejectedValueOnce(
      Object.assign(new Error('cancelled'), {
        usage: { prompt_tokens: 10, completion_tokens: 3, total_tokens: 13 },
      }),
    );
    await expect(
      withUsageContext(context, () => client.complete('gpt-4', messages)),
    ).rejects.toThrow('cancelled');
    mocks.openaiCreate.mockRejectedValueOnce(new Error('network'));
    await expect(
      withUsageContext(context, () => client.complete('gpt-4', messages)),
    ).rejects.toThrow('network');
    expect(events()[0].usage?.total_tokens).toBe(13);
    expect(events()[1].usage).toBeUndefined();
    expect(events()[0].id).not.toBe(events()[1].id);
  });
  it('retains Gemini stream usage if the consumer cancels after receiving a chunk', async () => {
    const client = new AIClient('gemini', 'key');
    mocks.geminiGenerateStream.mockResolvedValue(
      asAsyncIterable([
        {
          text: 'answer',
          usageMetadata: {
            promptTokenCount: 100,
            candidatesTokenCount: 20,
            thoughtsTokenCount: 50,
            totalTokenCount: 170,
          },
        },
      ]),
    );
    await expect(
      withUsageContext(context, () =>
        client.streamComplete('gemini-test', messages, {}, () => {
          throw new Error('consumer cancelled');
        }),
      ),
    ).rejects.toThrow('consumer cancelled');
    expect(events()[0].usage).toMatchObject({
      completion_tokens: 70,
      reasoning_tokens: 50,
      total_tokens: 170,
    });
  });
  it('keeps concurrent owners isolated', async () => {
    const client = new AIClient('gemini', 'key');
    mocks.geminiGenerate.mockResolvedValue({
      candidates: [],
      usageMetadata: { promptTokenCount: 1, totalTokenCount: 1 },
    });
    await Promise.all(
      ['alice', 'bob'].map((subscriptionId) =>
        withUsageContext({ ...context, subscriptionId }, () =>
          client.complete('gemini-test', messages),
        ),
      ),
    );
    expect(
      events()
        .map((e) => e.subscriptionId)
        .sort(),
    ).toEqual(['alice', 'bob']);
  });
});

describe('SDK transport attempt recording', () => {
  const context = { subscriptionId: 'owner', sessionId: 'session', mode: 'agent' as const };
  function response(body: string, contentType = 'application/json', statusCode = 200) {
    mocks.httpRequest.mockImplementationOnce(
      (_options: unknown, callback: (res: unknown) => void) => {
        const request = new EventEmitter() as EventEmitter & {
          end: () => void;
          write: () => void;
          destroy: () => void;
        };
        request.write = () => undefined;
        request.destroy = () => undefined;
        request.end = () => {
          const stream = new PassThrough();
          Object.assign(stream, {
            statusCode,
            statusMessage: 'OK',
            headers: { 'content-type': contentType },
          });
          callback(stream);
          stream.end(body);
        };
        return request;
      },
    );
  }
  it('records separate retry attempts, retaining usage on HTTP error responses', async () => {
    const client = new AIClient('openai', 'key');
    response(
      JSON.stringify({
        error: { usage: { prompt_tokens: 2, completion_tokens: 1, total_tokens: 3 } },
      }),
      'application/json',
      500,
    );
    response(
      JSON.stringify({ usage: { prompt_tokens: 10, completion_tokens: 4, total_tokens: 14 } }),
    );
    mocks.openaiCreate.mockImplementationOnce(async () => {
      const fetch = mocks.openaiFetch as typeof globalThis.fetch;
      await (await fetch('https://api.openai.com/v1/chat/completions')).json();
      const data = await (await fetch('https://api.openai.com/v1/chat/completions')).json();
      return { ...data, choices: [{ message: { content: 'ok' }, finish_reason: 'stop' }] };
    });
    await withUsageContext(context, () => client.complete('gpt-4', messages));
    const events = vi.mocked(deliverUsageEvent).mock.calls.map((c) => c[1]);
    expect(events).toHaveLength(2);
    expect(events.map((e) => e.usage?.total_tokens)).toEqual([3, 14]);
    expect(events[0].id).not.toBe(events[1].id);
  });
  it('observes Google SDK fetch retries without recording a second logical event', async () => {
    const previous = globalThis.fetch;
    const delegate = vi.fn<typeof fetch>();
    globalThis.fetch = delegate;
    try {
      const client = new AIClient('gemini', 'key');
      delegate
        .mockResolvedValueOnce(
          new Response(
            JSON.stringify({
              error: { usageMetadata: { promptTokenCount: 2, totalTokenCount: 2 } },
            }),
            { status: 500 },
          ),
        )
        .mockResolvedValueOnce(
          new Response(
            JSON.stringify({
              usageMetadata: {
                promptTokenCount: 100,
                candidatesTokenCount: 20,
                thoughtsTokenCount: 50,
                totalTokenCount: 170,
              },
            }),
          ),
        );
      mocks.geminiGenerate.mockImplementationOnce(async () => {
        await (await globalThis.fetch('https://generativelanguage.googleapis.com/retry')).json();
        const data = await (
          await globalThis.fetch('https://generativelanguage.googleapis.com/complete')
        ).json();
        return { ...data, candidates: [] };
      });
      await withUsageContext(context, () => client.complete('gemini-test', messages));
      const events = vi.mocked(deliverUsageEvent).mock.calls.map((c) => c[1]);
      expect(events).toHaveLength(2);
      expect(events.map((e) => e.usage?.total_tokens)).toEqual([2, 170]);
      expect(events[1].usage).toMatchObject({ completion_tokens: 70, reasoning_tokens: 50 });
      expect(delegate).toHaveBeenCalledTimes(2);
    } finally {
      globalThis.fetch = previous;
    }
  });

  it('captures SSE usage without a space or trailing newline after settings become unavailable', async () => {
    const client = new AIClient('openai', 'key');
    response(
      'data:{"usage":{"prompt_tokens":10,"completion_tokens":4,"total_tokens":14}}',
      'text/event-stream',
    );
    mocks.openaiCreate.mockImplementationOnce(async () => {
      mocks.settings.mockRejectedValue(new Error('database unavailable'));
      const fetch = mocks.openaiFetch as typeof globalThis.fetch;
      await (await fetch('https://api.openai.com/v1/chat/completions')).text();
      return {
        choices: [{ message: { content: 'ok' }, finish_reason: 'stop' }],
        usage: { prompt_tokens: 10, completion_tokens: 4, total_tokens: 14 },
      };
    });
    await withUsageContext(context, () => client.complete('gpt-4', messages));
    expect(mocks.settings).toHaveBeenCalledTimes(1);
    expect(vi.mocked(deliverUsageEvent).mock.calls[0][1].usage?.total_tokens).toBe(14);
  });

  it('merges Anthropic streaming input/cache and output totals without replacing input', async () => {
    const client = new AIClient('anthropic', 'key');
    const data = [
      {
        type: 'message_start',
        message: {
          model: 'claude-test',
          usage: {
            input_tokens: 20,
            cache_read_input_tokens: 60,
            cache_creation_input_tokens: 20,
            output_tokens: 0,
          },
        },
      },
      { type: 'message_delta', usage: { output_tokens: 10 } },
    ]
      .map((v) => `data: ${JSON.stringify(v)}\n\n`)
      .join('');
    response(data, 'text/event-stream');
    mocks.anthropicCreate.mockImplementationOnce(async () => {
      const fetch = mocks.anthropicFetch as typeof globalThis.fetch;
      await (await fetch('https://api.anthropic.com/v1/messages')).text();
      return {
        content: [{ type: 'text', text: 'ok' }],
        stop_reason: 'end_turn',
        usage: {
          input_tokens: 20,
          cache_read_input_tokens: 60,
          cache_creation_input_tokens: 20,
          output_tokens: 10,
        },
      };
    });
    await withUsageContext(context, () => client.complete('claude-test', messages));
    expect(vi.mocked(deliverUsageEvent).mock.calls.map((c) => c[1].usage)).toEqual([
      expect.objectContaining({
        prompt_tokens: 100,
        completion_tokens: 10,
        total_tokens: 110,
        cached_tokens: 60,
        cache_write_tokens: 20,
      }),
    ]);
  });
});

describe('Anthropic tool-aware completion streaming', () => {
  const tools = [
    {
      name: 'shell_script',
      description: 'run shell',
      parameters: { type: 'object', properties: { script: { type: 'string' } } },
    },
  ];
  it('waits for complete tool arguments and preserves cache usage and cancellation', async () => {
    let finish!: (value: unknown) => void;
    const final = new Promise((resolve) => {
      finish = resolve;
    });
    mocks.anthropicStream.mockReturnValue({ finalMessage: () => final });
    const controller = new AbortController();
    const client = new AIClient('anthropic', 'test');
    const pending = client.complete('claude-opus-5', messages, {
      tools,
      signal: controller.signal,
      enablePromptCache: true,
    });
    let completed = false;
    void pending.then(() => {
      completed = true;
    });
    await vi.waitFor(() => expect(mocks.anthropicStream).toHaveBeenCalledOnce());
    expect(completed).toBe(false);
    expect(mocks.anthropicCreate).not.toHaveBeenCalled();
    expect(mocks.anthropicStream.mock.calls[0][1]).toEqual({
      signal: controller.signal,
      timeout: 120_000,
      maxRetries: 1,
    });
    expect(mocks.anthropicStream.mock.calls[0][0].tools[0].name).toBe('shell_script');
    finish({
      content: [
        { type: 'text', text: 'Checking.' },
        {
          type: 'tool_use',
          id: 'tool-1',
          name: 'shell_script',
          input: { script: 'cat README.md' },
        },
      ],
      stop_reason: 'tool_use',
      usage: {
        input_tokens: 10,
        output_tokens: 20,
        cache_read_input_tokens: 100,
        cache_creation_input_tokens: 30,
      },
    });
    const result = await pending;
    expect(result.tool_calls).toEqual([
      { id: 'tool-1', name: 'shell_script', arguments: { script: 'cat README.md' } },
    ]);
    expect(result.finish_reason).toBe('tool_calls');
    expect(result.usage).toMatchObject({
      prompt_tokens: 140,
      completion_tokens: 20,
      cached_tokens: 100,
      cache_write_tokens: 30,
    });
  });
  it('propagates a failed stream without exposing partial tools or falling back to another request', async () => {
    mocks.anthropicStream.mockReturnValue({
      finalMessage: async () => {
        throw new Error('stream interrupted');
      },
    });
    const client = new AIClient('anthropic', 'test');
    await expect(client.complete('claude-opus-5', messages, { tools })).rejects.toThrow(
      'stream interrupted',
    );
    expect(mocks.anthropicStream).toHaveBeenCalledOnce();
    expect(mocks.anthropicCreate).not.toHaveBeenCalled();
  });
});

import { REPORT_PROGRESS_TOOL } from '../agent/agentServer/progressSummary';

describe('structured progress provider adapters', () => {
  it.each(['anthropic', 'openai'] as const)(
    'preserves report_progress arguments and result history for %s',
    async (provider) => {
      const summary = 'Confirmed the cause; applying the fix.';
      const content = [
        { type: 'tool_use', id: 'progress-1', name: 'report_progress', input: { summary } },
      ];
      mocks.anthropicStream.mockReturnValue({
        finalMessage: async () => ({
          content,
          stop_reason: 'tool_use',
          usage: { input_tokens: 1, output_tokens: 1 },
        }),
      });
      mocks.responsesCreate.mockResolvedValue({
        output: [
          {
            type: 'function_call',
            call_id: 'progress-1',
            name: 'report_progress',
            arguments: JSON.stringify({ summary }),
          },
        ],
        status: 'completed',
        usage: { input_tokens: 1, output_tokens: 1 },
      });
      const client = new AIClient(provider, 'test');
      const model = provider === 'anthropic' ? 'claude-opus-5-5' : 'gpt-6-astra';
      const result = await client.complete(model, messages, { tools: [REPORT_PROGRESS_TOOL] });
      expect(result.finish_reason).toBe('tool_calls');
      expect(result.tool_calls).toEqual([
        { id: 'progress-1', name: 'report_progress', arguments: { summary } },
      ]);
      expect(result.content).toBe('');
      await client.complete(
        model,
        [
          ...messages,
          result.assistantMessage,
          {
            role: 'tool',
            tool_call_id: 'progress-1',
            tool_name: 'report_progress',
            content: JSON.stringify({ ok: true, summary }),
          },
        ],
        { tools: [REPORT_PROGRESS_TOOL] },
      );
      const request =
        provider === 'anthropic'
          ? mocks.anthropicStream.mock.calls[1][0]
          : mocks.responsesCreate.mock.calls[1][0];
      expect(request.tools).toEqual(
        expect.arrayContaining([expect.objectContaining({ name: 'report_progress' })]),
      );
      const serialized = JSON.stringify(
        provider === 'anthropic' ? request.messages : request.input,
      );
      expect(serialized).toContain(
        provider === 'anthropic' ? 'tool_result' : 'function_call_output',
      );
      expect(serialized).toContain('progress-1');
    },
  );
});

describe('Anthropic public tool text fallback', () => {
  it('exposes only public text accompanying tools, never thinking blocks', async () => {
    mocks.anthropicStream.mockReturnValue({
      finalMessage: async () => ({
        content: [
          { type: 'thinking', thinking: 'PRIVATE REASONING', signature: 'private-signature' },
          { type: 'redacted_thinking', data: 'PRIVATE REDACTED' },
          { type: 'text', text: 'The new tests pass. Next I will check the guards.' },
          { type: 'tool_use', id: 'work', name: 'shell_script', input: { script: 'test' } },
        ],
        stop_reason: 'tool_use',
        usage: { input_tokens: 1, output_tokens: 1 },
      }),
    });
    const client = new AIClient('anthropic', 'test');
    const result = await client.complete('claude-opus-5-5', messages, {
      tools: [REPORT_PROGRESS_TOOL],
    });
    expect(result.publicToolText).toBe('The new tests pass. Next I will check the guards.');
    expect(JSON.stringify(result)).not.toContain('PRIVATE');
    expect(result.tool_calls?.[0].arguments).toEqual({ script: 'test' });
    expect(mocks.anthropicStream).toHaveBeenCalledOnce();
  });

  it('does not label OpenAI assistant text as Anthropic public tool text', async () => {
    mocks.responsesCreate.mockResolvedValue({
      output: [
        { type: 'message', content: [{ type: 'output_text', text: 'ordinary assistant text' }] },
        {
          type: 'function_call',
          call_id: 'work',
          name: 'shell_script',
          arguments: '{"script":"test"}',
        },
      ],
      status: 'completed',
      usage: { input_tokens: 1, output_tokens: 1 },
    });
    const result = await new AIClient('openai', 'test').complete('gpt-6-astra', messages, {
      tools: [REPORT_PROGRESS_TOOL],
    });
    expect(result.publicToolText).toBeUndefined();
  });
});

it('forces only the requested reporting tool through the OpenAI Responses API', async () => {
  mocks.responsesCreate.mockResolvedValueOnce({
    output: [
      {
        type: 'function_call',
        call_id: 'p',
        name: 'report_progress',
        arguments: '{"summary":"Tests passed"}',
      },
    ],
    usage: { input_tokens: 1, output_tokens: 1 },
  });
  const client = new AIClient('openai', 'sk-test');
  const result = await client.complete('gpt-6.2-sol', messages, {
    tools: [
      {
        name: 'report_progress',
        description: 'Report',
        parameters: { type: 'object', properties: {} },
      },
    ],
    toolChoice: 'report_progress',
  });
  expect(mocks.responsesCreate.mock.calls[0][0].tool_choice).toEqual({
    type: 'function',
    name: 'report_progress',
  });
  expect(result.tool_calls?.[0].name).toBe('report_progress');
});
it('forwards named reporting choice to Anthropic', async () => {
  mocks.anthropicStream.mockReturnValueOnce({
    finalMessage: vi.fn().mockResolvedValue({
      content: [
        { type: 'tool_use', id: 'p', name: 'report_progress', input: { summary: 'Tests passed' } },
      ],
      stop_reason: 'tool_use',
      usage: { input_tokens: 1, output_tokens: 1 },
    }),
  });
  const client = new AIClient('anthropic', 'sk-test');
  await client.complete('claude-sonnet-4-5', messages, {
    tools: [
      {
        name: 'report_progress',
        description: 'Report',
        parameters: { type: 'object', properties: {} },
      },
    ],
    toolChoice: 'report_progress',
  });
  expect(mocks.anthropicStream.mock.calls[0][0].tool_choice).toEqual({
    type: 'tool',
    name: 'report_progress',
  });
});

describe('Anthropic models without forced tool choice', () => {
  const rejection = () =>
    Object.assign(
      new Error(
        '400 {"type":"error","error":{"type":"invalid_request_error","message":"tool_choice: type \\"tool\\" and \\"any\\" are not supported for this model."}}',
      ),
      { status: 400 },
    );
  const options = {
    tools: [
      {
        name: 'report_progress',
        description: 'A progress update is due. Report new results.',
        parameters: { type: 'object', properties: {} },
      },
      {
        name: 'shell_script',
        description: 'Run work',
        parameters: { type: 'object', properties: {} },
      },
    ],
    toolChoice: 'report_progress',
    enablePromptCache: true,
  };
  const response = {
    content: [
      {
        type: 'tool_use',
        id: 'progress',
        name: 'report_progress',
        input: { summary: 'Tests passed' },
      },
    ],
    stop_reason: 'tool_use',
    usage: { input_tokens: 12, output_tokens: 4 },
  };

  it('retries the reported Opus error with automatic choice, retaining tools and progress instructions', async () => {
    const signal = new AbortController().signal;
    mocks.anthropicStream
      .mockReturnValueOnce({ finalMessage: vi.fn().mockRejectedValue(rejection()) })
      .mockReturnValue({ finalMessage: vi.fn().mockResolvedValue(response) });
    const client = new AIClient('anthropic', 'sk-test');
    const result = await client.complete('claude-opus-5-5', messages, { ...options, signal });
    expect(mocks.anthropicStream).toHaveBeenCalledTimes(2);
    const [forced, retry] = mocks.anthropicStream.mock.calls;
    expect(forced[0].tool_choice).toEqual({ type: 'tool', name: 'report_progress' });
    expect(retry[0].tool_choice).toBeUndefined();
    const rest = { ...forced[0] };
    delete rest.tool_choice;
    expect(retry[0]).toEqual(rest);
    expect(retry[1]).toEqual(forced[1]);
    expect(retry[1].signal).toBe(signal);
    expect(retry[0].tools[0].description).toContain('progress update is due');
    expect(result.tool_calls?.[0].name).toBe('report_progress');
    expect(result.usage?.prompt_tokens).toBe(12);
    // Remember the capability only for this adapter/model, avoiding repeated 400s.
    await client.complete('claude-opus-5-5', messages, options);
    expect(mocks.anthropicStream.mock.calls[2][0].tool_choice).toBeUndefined();
    await client.complete('claude-sonnet-4-5', messages, options);
    expect(mocks.anthropicStream.mock.calls[3][0].tool_choice?.type).toBe('tool');
    await new AIClient('anthropic', 'other-key').complete('claude-opus-5-5', messages, options);
    expect(mocks.anthropicStream.mock.calls[4][0].tool_choice?.type).toBe('tool');
  });

  it.each([
    Object.assign(new Error('tool_choice: unknown tool name'), { status: 400 }),
    Object.assign(new Error('tool_choice: type tool is not supported for this model.'), {
      status: 500,
    }),
    new Error('stream disconnected after partial arguments'),
  ])('does not retry unrelated errors or partial streams: %s', async (error) => {
    mocks.anthropicStream.mockReturnValue({ finalMessage: vi.fn().mockRejectedValue(error) });
    await expect(
      new AIClient('anthropic', 'sk-test').complete('claude-opus-5-5', messages, options),
    ).rejects.toBe(error);
    expect(mocks.anthropicStream).toHaveBeenCalledTimes(1);
  });

  it('does not retry again when automatic selection fails', async () => {
    const error = rejection();
    mocks.anthropicStream.mockReturnValue({ finalMessage: vi.fn().mockRejectedValue(error) });
    await expect(
      new AIClient('anthropic', 'sk-test').complete('claude-opus-5-5', messages, options),
    ).rejects.toBe(error);
    expect(mocks.anthropicStream).toHaveBeenCalledTimes(2);
  });

  it('does not retry an aborted request or one without forced selection', async () => {
    const controller = new AbortController();
    const error = rejection();
    mocks.anthropicStream.mockReturnValue({
      finalMessage: vi.fn().mockImplementation(async () => {
        controller.abort();
        throw error;
      }),
    });
    await expect(
      new AIClient('anthropic', 'sk-test').complete('claude-opus-5-5', messages, {
        ...options,
        signal: controller.signal,
      }),
    ).rejects.toBe(error);
    expect(mocks.anthropicStream).toHaveBeenCalledTimes(1);
    mocks.anthropicStream.mockClear();
    await expect(
      new AIClient('anthropic', 'sk-test').complete('claude-opus-5-5', messages, {
        tools: options.tools,
      }),
    ).rejects.toBe(error);
    expect(mocks.anthropicStream).toHaveBeenCalledTimes(1);
  });
});
