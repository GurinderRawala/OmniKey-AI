import {
  captureUsage,
  usageContext,
  usageAttempt,
  newUsageAttempt,
  withUsagePurpose,
} from './usageContext';
import type { SessionDiffSummary } from './agent/gitDiff/contracts';
import * as https from 'https';
import { Readable } from 'stream';
import OpenAI from 'openai';
import Anthropic from '@anthropic-ai/sdk';
import { GoogleGenAI, Content, Tool as GeminiTool } from '@google/genai';
import cuid from 'cuid';
import { config } from './config';

// ---------------------------------------------------------------------------
// Common types
// ---------------------------------------------------------------------------

export type AIProvider = 'openai' | 'gemini' | 'anthropic' | 'nemotron';

export interface AIMessage {
  role: 'system' | 'user' | 'assistant' | 'tool';
  content: string;
  /** Present on assistant messages when the model requested tool calls */
  tool_calls?: AIToolCall[];
  /** Present on tool-result messages — matches the id in the corresponding tool_call */
  tool_call_id?: string;
  /** Name of the tool that produced this result (used by some providers) */
  tool_name?: string;
  /**
   * Presentation metadata on a final assistant message (Git snapshot summary).
   * Never sent to a provider: see agent/gitDiff/providerMetadata.ts.
   */
  session_diff?: SessionDiffSummary;
  /** Accepted UI-only progress; null records suppression. Never sent to a provider. */
  progress_summary?: string | null;
  /** Internal recovery instruction, never a human chat message. */
  internal_instruction?: boolean;
}

export interface AIToolCall {
  id: string;
  name: string;
  arguments: Record<string, unknown>;
}

export interface AITool {
  name: string;
  description: string;
  /** JSON Schema object describing the function parameters */
  parameters: Record<string, unknown>;
}

export interface AIUsage {
  event_id?: string;
  provider?: string;
  prompt_tokens: number;
  completion_tokens: number;
  total_tokens: number;
  cached_tokens?: number;
  cache_write_tokens?: number;
  reasoning_tokens?: number;
}

export interface AICompletionResult {
  content: string;
  /** Public Anthropic text accompanying work tools; never thinking/redacted-thinking blocks. */
  publicToolText?: string;
  finish_reason: 'stop' | 'tool_calls' | 'length';
  tool_calls?: AIToolCall[];
  /** Internal guard used when the agent tool loop stopped itself for safety. */
  toolLoopStopped?: boolean;
  usage?: AIUsage;
  model: string;
  /** Normalised assistant message ready to push into history */
  assistantMessage: AIMessage;
}

export interface CompletionOptions {
  signal?: AbortSignal;
  temperature?: number;
  tools?: AITool[];
  /** Force a named reporting tool on supported agent providers. */
  toolChoice?: string;
  maxTokens?: number;
  promptCacheKey?: string;
  promptCacheRetention?: 'in_memory' | '24h';
  promptCacheTtl?: '30m';
  enablePromptCache?: boolean;
}

/**
 * Normalized options for image generation across supported providers.
 */
export interface AIImageGenerateOptions {
  signal?: AbortSignal;
  prompt: string;
  format?: 'png' | 'webp' | 'jpeg';
  size?: '1024x1024' | '1024x1536' | '1536x1024';
  quality?: 'low' | 'medium' | 'high';
  background?: 'transparent' | 'opaque' | 'auto';
}

/**
 * Provider-agnostic image generation result.
 *
 * `imageBase64` contains raw image bytes encoded as base64 and is intended
 * to be persisted by callers (e.g. agent tools) to a local file.
 */
export interface AIImageGenerateResult {
  imageBase64: string;
  mimeType: string;
  provider: 'openai' | 'gemini';
  note?: string;
}

// ---------------------------------------------------------------------------
// Default model mapping
// ---------------------------------------------------------------------------

const DEFAULT_MODELS: Record<AIProvider, { fast: string; smart: string }> = {
  // Smart-tier picks track each provider's current flagship for
  // reasoning/coding workloads. Update here when a newer model becomes
  // generally available so both the feature routes and the agent server pick
  // it up automatically. When swapping a smart model in, also verify whether
  // it accepts the `temperature` parameter and update
  // `modelSupportsTemperature` accordingly.
  openai: { fast: 'gpt-4o-mini', smart: 'gpt-5.5' },
  gemini: { fast: 'gemini-2.5-flash', smart: 'gemini-2.5-pro' },
  anthropic: { fast: 'claude-haiku-4-5-20251001', smart: 'claude-opus-4-5' },
  // Generic OpenAI-compatible open-model provider. The defaults remain NVIDIA
  // Nemotron because the legacy provider id is still `nemotron`, but users can
  // type any exact model id from the chat model picker and point the base URL at
  // any compatible gateway.
  nemotron: {
    fast: 'nvidia/nemotron-3-nano-omni-30b-a3b-reasoning',
    smart: 'nvidia/nemotron-3-ultra-550b-a55b',
  },
};

export function getDefaultModel(provider: AIProvider, tier: 'fast' | 'smart'): string {
  return DEFAULT_MODELS[provider][tier];
}

/**
 * Fixed low-cost model for helper checks and keyboard shortcuts. This is
 * intentionally not DB-backed: changing the selected agent model should affect
 * agent/task turns, not tiny classifier/auth/shortcut helpers.
 */
export function getFixedHelperModel(provider: AIProvider): string {
  return DEFAULT_MODELS[provider].fast;
}

/**
 * Returns whether a given model is known to accept the `temperature` parameter.
 *
 * This is intentionally an allowlist. Unknown and future models return false so
 * callers do not send an optional sampling parameter that the API may reject.
 */
export function modelSupportsTemperature(model: string): boolean {
  // OpenAI non-reasoning chat models.
  if (/^gpt-(?:3\.5|4o|4\.1)(?:$|[._-])/i.test(model)) return true;
  if (
    /^gpt-4(?:$|-(?:turbo|32k|0314|0613|1106-preview|0125-preview|vision-preview)(?:$|[._-]))/i.test(
      model,
    )
  ) {
    return true;
  }

  // Gemini generations currently used or selectable by this application.
  if (/^gemini-(?:1\.5|2(?:\.\d+)?|3(?:\.\d+)?)(?:$|[-_])/i.test(model)) return true;

  // NVIDIA Nemotron models exposed through the OpenAI-compatible provider.
  if (/^(?:nvidia\/)?nemotron(?:$|[\/_-])/i.test(model)) return true;

  // Anthropic models without adaptive thinking enabled.
  if (/^claude-3(?:$|[-_])/i.test(model)) return true;
  if (/^claude-(?:haiku|sonnet)-4-5(?:$|[-_])/i.test(model)) return true;
  if (/^claude-opus-4-[56](?:$|[-_])/i.test(model)) return true;

  return false;
}

/**
 * Realistic context-window sizes (in tokens) for the specific models this app
 * uses, plus common alternatives a deployment might select from the model picker.
 *
 * These are the *real* published windows — getting them right matters because
 * the char budgets below are derived from them, and an over-stated window means
 * the length-based trimming never fires and the provider rejects the turn with
 * a context-length error instead. Numbers verified against provider docs
 * (July 2026):
 *   - GPT-6 Astra:                1,050,000 tok
 *   - GPT-5.6 / GPT-5.5 / GPT-5.4: ~1,000,000 tok API window (400K in Codex)
 *   - GPT-5 / 5.1 (base):         400,000 tok (272K input cap historically)
 *   - GPT-4.1:                    1,000,000 tok
 *   - GPT-4o / 4o-mini / 4-turbo: 128,000 tok
 *   - o1 / o3 / o4 reasoning:     200,000 tok
 *   - Claude Opus 4.5/4.7/5:      1,000,000 tok (1M is the default, no beta hdr)
 *   - Other Claude 4.x / Haiku:   200,000 tok (1M only via beta header)
 *   - Gemini 1.5/2.5 (all tiers): 1,048,576 tok
 *   - Nemotron 3 (Ultra/Super/Nano): 262,144 tok NATIVE via NIM. 1M is only
 *     served when the deployment sets VLLM_ALLOW_LONG_MAX_MODEL_LEN=1 — use the
 *     AI_CONTEXT_WINDOW override in that case. Defaulting to 256K here is what
 *     prevents "input exceeds the context window" on the stock NIM endpoint.
 */
function contextWindowForModel(model: string, provider: AIProvider): number {
  const m = model.toLowerCase();

  // API windows, not the smaller default used by Codex/ChatGPT Work.
  // https://developers.openai.com/api/docs/models/gpt-6.1-sol
  // https://developers.openai.com/api/docs/models/gpt-6.1-terra
  if (/^gpt-6\.1-(?:sol|terra)(?:$|[._-])/.test(m)) return 1_050_000;
  // https://developers.openai.com/api/docs/models/gpt-6.2-sol
  if (/^gpt-6\.2-sol(?:$|[._-])/.test(m)) return 1_050_000;
  // OpenAI
  if (/^gpt-6-astra(?:$|[._-])/.test(m)) return 1_050_000;
  if (/^gpt-5\.[456]/.test(m)) return 1_000_000;
  if (/^gpt-5(\b|[.\-])/.test(m)) return 400_000;
  if (/^gpt-4\.1/.test(m)) return 1_000_000;
  if (/^gpt-4o/.test(m) || /^gpt-4-turbo/.test(m) || /^gpt-4/.test(m)) return 128_000;
  if (/^gpt-3\.5/.test(m)) return 16_384;
  if (/^o[134](\b|[-_])/.test(m)) return 200_000;
  if (/^codex/.test(m)) return 400_000;

  // Anthropic Claude — Claude 5 family and Opus 4.5+ default to 1M; older
  // Claude models are 200K unless the caller opts into the 1M beta (which this
  // app does not).
  if (/^claude-(opus|fable|sonnet)-5/.test(m)) return 1_000_000;
  if (/^claude-opus-4-[5678]/.test(m)) return 1_000_000;
  if (/^claude/.test(m)) return 200_000;

  // Google Gemini — 1.5 and 2.5 families expose a ~1M-token window.
  if (/^gemini/.test(m)) return 1_048_576;

  // Nemotron defaults — 256K native on the stock NIM endpoint.
  if (/nemotron/.test(m)) return 262_144;

  return CONTEXT_WINDOW_BY_PROVIDER[provider];
}

/**
 * Conservative provider fallbacks for models not matched above. Set to the
 * smallest realistic window for each provider's model family so an unknown
 * model under-promises (safe) rather than over-promises (overflow).
 */
const CONTEXT_WINDOW_BY_PROVIDER: Record<AIProvider, number> = {
  anthropic: 200_000,
  openai: 128_000,
  gemini: 1_048_576,
  nemotron: 262_144,
};

// Tokens held back from the raw window for the model's output + system-prompt
// overhead before computing the input history budget.
const OUTPUT_TOKEN_RESERVE = 40_000;

// Conservative chars-per-token used to convert a token budget into a character
// budget for the cheap length-based trimming in pushToSessionHistory. Real text
// averages ~4 chars/token; we deliberately use 2 so dense JSON/code/tool-result
// content (and denser tokenizers like Opus 4.7's) stays under the real window.
const CHARS_PER_TOKEN = 2;

/**
 * Resolves the token context window for the given provider, honouring the
 * AI_CONTEXT_WINDOW deployment override and otherwise using the realistic
 * per-model default for the provider's active smart-tier model.
 */
export function getContextWindowSize(provider: AIProvider, model?: string): number {
  if (config.aiContextWindowOverride && config.aiContextWindowOverride > 0) {
    return config.aiContextWindowOverride;
  }
  const resolved = model ?? getDefaultModel(provider, 'smart');
  return contextWindowForModel(resolved, provider);
}

/**
 * Total character budget across all history messages, derived from the model's
 * real context window: (window − output reserve) input tokens × chars/token.
 */
export function getMaxHistoryLength(provider: AIProvider, model?: string): number {
  const inputTokens = getInputTokenBudget(provider, model);
  return inputTokens * CHARS_PER_TOKEN;
}

/**
 * Maximum character length for a single message content string.
 *
 * Anthropic enforces a hard ~10 MB per-string limit at the API layer regardless
 * of the context window, so we cap just below it. Every other provider is bound
 * only by the context window, so a single message can be as large as the whole
 * history budget.
 */
export function getMaxMessageContentLength(provider: AIProvider, model?: string): number {
  if (provider === 'anthropic') return 10_000_000;
  return getMaxHistoryLength(provider, model);
}

// Realistic average chars-per-token used only for *estimating* how full a
// stored history is (English prose ≈ 4, code/JSON ≈ 3; 3.5 is a middle
// ground). Deliberately distinct from CHARS_PER_TOKEN, which is pessimistic on
// purpose so the trimming budget under-fills the real window.
const ESTIMATE_CHARS_PER_TOKEN = 3.5;

/**
 * Estimates the token footprint of a conversation history — every content
 * string plus serialized tool-call arguments (which the provider also counts,
 * but the cheap length-based budget in pushToSessionHistory does not).
 *
 * Used to drive an accurate "context remaining" figure in the UI and to
 * proactively trim before a request would overflow. Approximate by design: the
 * provider's own tokenizer is authoritative but only observable *after* a
 * successful call, which is exactly why a failed/oversized turn otherwise leaves
 * the UI showing a stale, too-optimistic number.
 */
export function estimateHistoryTokens(history: AIMessage[]): number {
  let chars = 0;
  for (const msg of history) {
    if (typeof msg.content === 'string') chars += msg.content.length;
    else if (msg.content != null) chars += JSON.stringify(msg.content).length;
    if (msg.tool_calls?.length) chars += JSON.stringify(msg.tool_calls).length;
  }
  return Math.ceil(chars / ESTIMATE_CHARS_PER_TOKEN);
}

/**
 * Safe input-token budget for a turn: the real context window minus the reserve
 * held back for the model's output. Requests estimated to exceed this should be
 * trimmed before being sent.
 */
export function getInputTokenBudget(provider: AIProvider, model?: string): number {
  const budget = Math.max(0, getContextWindowSize(provider, model) - OUTPUT_TOKEN_RESERVE);
  const resolved = model ?? getDefaultModel(provider, 'smart');
  return /^gpt-6\.2-sol(?:$|[._-])/i.test(resolved) ? Math.min(budget, 922_000) : budget;
}

function readCacheTokens(details: any): { cached_tokens: number; cache_write_tokens: number } {
  return {
    cached_tokens: details?.cached_tokens ?? details?.cachedContentTokenCount ?? 0,
    cache_write_tokens: details?.cache_write_tokens ?? details?.cacheWriteTokens ?? 0,
  };
}

function usageFromOpenAIChatUsage(usage: any): AIUsage | undefined {
  if (!usage) return undefined;
  return captureUsage({
    prompt_tokens: usage.prompt_tokens ?? 0,
    completion_tokens: usage.completion_tokens ?? 0,
    total_tokens: usage.total_tokens ?? 0,
    ...readCacheTokens(usage.prompt_tokens_details),
    reasoning_tokens: usage.completion_tokens_details?.reasoning_tokens ?? 0,
  });
}

function usageFromOpenAIResponsesUsage(usage: any): AIUsage | undefined {
  if (!usage) return undefined;
  return captureUsage({
    prompt_tokens: usage.input_tokens ?? 0,
    completion_tokens: usage.output_tokens ?? 0,
    total_tokens: usage.total_tokens ?? 0,
    ...readCacheTokens(usage.input_tokens_details),
    reasoning_tokens: usage.output_tokens_details?.reasoning_tokens ?? 0,
  });
}

function usageFromAnthropicUsage(usage: any): AIUsage {
  const uncachedInput = usage?.input_tokens ?? 0;
  const cacheRead = usage?.cache_read_input_tokens ?? 0;
  const cacheWrite = usage?.cache_creation_input_tokens ?? 0;
  const promptTokens = uncachedInput + cacheRead + cacheWrite;
  const completionTokens = usage?.output_tokens ?? 0;

  return captureUsage({
    prompt_tokens: promptTokens,
    completion_tokens: completionTokens,
    total_tokens: promptTokens + completionTokens,
    cached_tokens: cacheRead,
    cache_write_tokens: cacheWrite,
  });
}

function usageFromGeminiMetadata(usageMeta: any): AIUsage | undefined {
  if (!usageMeta) return undefined;
  const cachedTokens =
    usageMeta.totalCachedTokens ??
    usageMeta.total_cached_tokens ??
    usageMeta.cachedContentTokenCount ??
    usageMeta.cached_content_token_count ??
    0;

  return captureUsage({
    prompt_tokens: (usageMeta.promptTokenCount ?? 0) + (usageMeta.toolUsePromptTokenCount ?? 0),
    completion_tokens: (usageMeta.candidatesTokenCount ?? 0) + (usageMeta.thoughtsTokenCount ?? 0),
    reasoning_tokens: usageMeta.thoughtsTokenCount ?? 0,
    total_tokens:
      usageMeta.totalTokenCount ??
      (usageMeta.promptTokenCount ?? 0) +
        (usageMeta.toolUsePromptTokenCount ?? 0) +
        (usageMeta.candidatesTokenCount ?? 0) +
        (usageMeta.thoughtsTokenCount ?? 0),
    cached_tokens: cachedTokens,
    cache_write_tokens: 0,
  });
}

function openAICacheRequestOptions(options: CompletionOptions): Record<string, unknown> {
  if (!options.enablePromptCache) return {};
  return {
    ...(options.promptCacheKey ? { prompt_cache_key: options.promptCacheKey } : {}),
    ...(options.promptCacheTtl ? { prompt_cache_options: { ttl: options.promptCacheTtl } } : {}),
    ...(options.promptCacheRetention && !options.promptCacheTtl
      ? { prompt_cache_retention: options.promptCacheRetention }
      : {}),
  };
}

// ---------------------------------------------------------------------------
// OpenAI adapter
// ---------------------------------------------------------------------------

class OpenAIAdapter {
  private client: OpenAI;

  constructor(apiKey: string) {
    this.client = new OpenAI({ apiKey, fetch: meteredFetch as unknown as typeof fetch });
  }

  async complete(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions,
  ): Promise<AICompletionResult> {
    const oaiMessages = toOpenAIMessages(messages);
    const tools = options.tools?.length ? toOpenAITools(options.tools) : undefined;

    const completion = await this.client.chat.completions.create(
      {
        model,
        messages: oaiMessages,
        tools: tools?.length ? tools : undefined,
        ...(options.toolChoice
          ? { tool_choice: { type: 'function', function: { name: options.toolChoice } } }
          : {}),
        ...(modelSupportsTemperature(model) ? { temperature: options.temperature ?? 0.2 } : {}),
        max_tokens: options.maxTokens,
        ...openAICacheRequestOptions(options),
      } as any,
      { signal: options.signal },
    );

    const choice = completion.choices[0];
    const msg = choice.message;
    const content = (msg.content ?? '').toString().trim();

    const tool_calls: AIToolCall[] | undefined = msg.tool_calls
      ?.filter(
        (
          tc,
        ): tc is OpenAI.Chat.Completions.ChatCompletionMessageToolCall & {
          type: 'function';
          function: { name: string; arguments: string };
        } => tc.type === 'function' && 'function' in tc,
      )
      .map((tc) => ({
        id: tc.id,
        name: tc.function.name,
        arguments: JSON.parse(tc.function.arguments || '{}') as Record<string, unknown>,
      }));

    const finishReason =
      choice.finish_reason === 'tool_calls'
        ? 'tool_calls'
        : choice.finish_reason === 'length'
          ? 'length'
          : 'stop';

    const usage = usageFromOpenAIChatUsage(completion.usage);

    const assistantMessage: AIMessage = {
      role: 'assistant',
      content,
      ...(tool_calls?.length ? { tool_calls } : {}),
    };

    return { content, finish_reason: finishReason, tool_calls, usage, model, assistantMessage };
  }

  async streamComplete(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions,
    onDelta: (delta: string) => void,
  ): Promise<{ usage?: AIUsage; model: string }> {
    const oaiMessages = toOpenAIMessages(messages);

    const stream = (await this.client.chat.completions.create({
      model,
      messages: oaiMessages,
      ...(modelSupportsTemperature(model) ? { temperature: options.temperature ?? 0.3 } : {}),
      stream: true,
      stream_options: { include_usage: true },
      ...openAICacheRequestOptions(options),
    } as any)) as unknown as AsyncIterable<any>;

    let usage: AIUsage | undefined;

    for await (const part of stream) {
      const delta = part.choices?.[0]?.delta?.content ?? '';
      if (delta) {
        onDelta(delta);
      }
      if (part.usage) {
        usage = usageFromOpenAIChatUsage(part.usage);
      }
    }

    return { usage, model };
  }

  /**
   * Generates an image using OpenAI and returns base64 image bytes.
   *
   * @param options - Unified image-generation options.
   * @returns Provider-normalized image payload.
   */
  async generateImage(options: AIImageGenerateOptions): Promise<AIImageGenerateResult> {
    const format = options.format ?? 'png';
    const size = options.size ?? '1024x1024';
    const quality = options.quality ?? 'medium';
    const background = options.background ?? 'auto';

    const response: any = await this.client.images.generate(
      {
        model: 'gpt-image-1',
        prompt: options.prompt,
        size,
        quality,
        background,
        output_format: format,
      },
      { signal: options.signal },
    );

    const b64 = response?.data?.[0]?.b64_json;
    if (!b64 || typeof b64 !== 'string') {
      throw new Error('OpenAI image generation returned no image data');
    }

    const mimeType =
      format === 'jpeg' ? 'image/jpeg' : format === 'webp' ? 'image/webp' : 'image/png';
    return { imageBase64: b64, mimeType, provider: 'openai' };
  }
}

// ---------------------------------------------------------------------------
// Anthropic adapter
// ---------------------------------------------------------------------------

class AnthropicAdapter {
  private client: Anthropic;
  private readonly automaticToolChoiceModels = new Set<string>();

  constructor(apiKey: string) {
    this.client = new Anthropic({ apiKey, fetch: meteredFetch as unknown as typeof fetch });
  }

  async complete(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions,
  ): Promise<AICompletionResult> {
    const { system, messages: anthropicMessages } = toAnthropicMessages(messages);
    const tools = options.tools?.length ? toAnthropicTools(options.tools) : undefined;

    const request = {
      model,
      max_tokens: options.maxTokens ?? 8192,
      ...(system ? { system } : {}),
      messages: anthropicMessages,
      ...(tools?.length ? { tools } : {}),
      ...(options.toolChoice && !this.automaticToolChoiceModels.has(model)
        ? { tool_choice: { type: 'tool', name: options.toolChoice } }
        : {}),
      ...(modelSupportsTemperature(model) ? { temperature: options.temperature ?? 0.2 } : {}),
      ...(options.enablePromptCache ? { cache_control: { type: 'ephemeral' } } : {}),
    } as any;
    // Tool arguments are assembled by the SDK and only exposed after the whole
    // message completes. Streaming avoids buffering a long tool response at the
    // HTTP layer; a failed stream must never execute partial arguments.
    const requestOptions = { signal: options.signal, timeout: 120_000, maxRetries: 1 };
    const send = (body: typeof request) =>
      tools?.length
        ? this.client.messages.stream(body, requestOptions).finalMessage()
        : this.client.messages.create(body, requestOptions);
    let response: Anthropic.Message;
    try {
      response = await send(request);
    } catch (error) {
      // Some models accept tools but reject forced tool selection. Only retry
      // that explicit pre-generation validation error, never a failed stream,
      // cancellation, or generic 400. No partial tool arguments are exposed.
      const failure = error as { status?: number; message?: string } | null;
      if (
        !request.tool_choice ||
        options.signal?.aborted ||
        failure?.status !== 400 ||
        typeof failure.message !== 'string' ||
        !/tool_choice[^\n]*not supported for this model/i.test(failure.message)
      ) {
        throw error;
      }
      this.automaticToolChoiceModels.add(model);
      const automaticRequest = { ...request };
      delete automaticRequest.tool_choice;
      // Keep every tool and its progress-due instructions. The model can still
      // report progress or continue work using its supported automatic choice.
      response = await send(automaticRequest);
    }

    const textContent = response.content
      .filter((b) => b.type === 'text')
      .map((b) => (b as Anthropic.TextBlock).text)
      .join('');

    const tool_calls: AIToolCall[] | undefined = response.content
      .filter((b) => b.type === 'tool_use')
      .map((b) => {
        const tu = b as Anthropic.ToolUseBlock;
        return {
          id: tu.id,
          name: tu.name,
          arguments: tu.input as Record<string, unknown>,
        };
      });

    const finishReason =
      response.stop_reason === 'tool_use'
        ? 'tool_calls'
        : response.stop_reason === 'max_tokens'
          ? 'length'
          : 'stop';

    const usage = usageFromAnthropicUsage(response.usage);

    const assistantMessage: AIMessage = {
      role: 'assistant',
      content: textContent,
      ...(tool_calls?.length ? { tool_calls } : {}),
    };

    return {
      content: textContent,
      ...(tool_calls?.length && textContent ? { publicToolText: textContent } : {}),
      finish_reason: finishReason,
      tool_calls: tool_calls?.length ? tool_calls : undefined,
      usage,
      model,
      assistantMessage,
    };
  }

  async streamComplete(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions,
    onDelta: (delta: string) => void,
  ): Promise<{ usage?: AIUsage; model: string }> {
    const { system, messages: anthropicMessages } = toAnthropicMessages(messages);

    const stream = this.client.messages.stream(
      {
        model,
        max_tokens: options.maxTokens ?? 8192,
        ...(system ? { system } : {}),
        messages: anthropicMessages,
        ...(modelSupportsTemperature(model) ? { temperature: options.temperature ?? 0.3 } : {}),
        ...(options.enablePromptCache ? { cache_control: { type: 'ephemeral' } } : {}),
      } as any,
      { signal: options.signal, timeout: 120_000, maxRetries: 1 },
    );

    for await (const event of stream) {
      if (
        event.type === 'content_block_delta' &&
        event.delta.type === 'text_delta' &&
        event.delta.text
      ) {
        onDelta(event.delta.text);
      }
    }

    const finalMsg = await stream.finalMessage();
    const usage = usageFromAnthropicUsage(finalMsg.usage);

    return { usage, model };
  }
}

// ---------------------------------------------------------------------------
// OpenAI Responses API adapter
// ---------------------------------------------------------------------------

/**
 * Responses is the default for OpenAI models so newly released models inherit
 * the current API path without requiring another allowlist update. Only legacy
 * GPT families that are known to require Chat Completions stay on that adapter.
 */
export function modelUsesOpenAIResponsesApi(model: string): boolean {
  const requiresChatCompletions =
    /^gpt-3\.5(?:$|[._-])/i.test(model) ||
    /^gpt-4(?:$|-(?:turbo|32k|0314|0613|1106-preview|0125-preview|vision-preview)(?:$|[._-]))/i.test(
      model,
    );

  return !requiresChatCompletions;
}

/**
 * Translates our generic AIMessage[] history into the Responses API input
 * format.
 *
 * Key translation rules:
 * - system  → top-level `instructions` string (concatenated if multiple)
 * - user    → EasyInputMessage { role:'user', content }
 *   - "TERMINAL OUTPUT:" / "COMMAND ERROR:" messages that follow a shell call
 *     are re-emitted as function_call_output items so the model sees the result
 *     against the correct call_id.
 * - assistant with tool_calls → text part (if any) + one function_call per tool
 * - tool role → function_call_output
 */
function toResponsesInput(messages: AIMessage[]): {
  instructions: string | null;
  input: any[];
} {
  let instructions: string | null = null;
  const input: any[] = [];

  for (const msg of messages) {
    if (msg.role === 'system') {
      instructions = instructions ? `${instructions}\n${msg.content}` : msg.content;
      continue;
    }

    if (msg.role === 'user') {
      input.push({ role: 'user', content: msg.content });
      continue;
    }

    if (msg.role === 'assistant') {
      if (msg.tool_calls?.length) {
        if (msg.content) {
          input.push({ role: 'assistant', content: msg.content });
        }
        for (const tc of msg.tool_calls) {
          input.push({
            type: 'function_call',
            call_id: tc.id,
            name: tc.name,
            arguments: JSON.stringify(tc.arguments),
          });
        }
      } else {
        input.push({ role: 'assistant', content: msg.content });
      }
      continue;
    }

    if (msg.role === 'tool' && msg.tool_call_id) {
      input.push({
        type: 'function_call_output',
        call_id: msg.tool_call_id,
        output: msg.content,
      });
      continue;
    }
  }

  return { instructions, input };
}

/**
 * Translates our AITool[] definition list into the Responses API FunctionTool
 * format. The outer shape differs from Chat Completions: here `name`,
 * `description`, and `parameters` sit at the top level (not nested under
 * `function`).
 */
function toResponsesTools(tools: AITool[]): any[] {
  return tools.map((t) => ({
    type: 'function' as const,
    name: t.name,
    description: t.description,
    parameters: t.parameters as { [key: string]: unknown },
    strict: false,
  }));
}

/**
 * Translates a Responses API response object into our normalised
 * AICompletionResult.
 *
 * Priority order for output classification:
 * 1. Function calls -> return as tool_calls (shell_script, MCP, web-search, etc.).
 * 2. Text output -> pass through. The agent runner handles any response-format
 *    normalization uniformly across providers.
 */
function fromResponsesOutput(response: any, modelName: string): AICompletionResult {
  const output: any[] = response.output ?? [];

  const textContent: string = output
    .filter((item: any) => item.type === 'message')
    .flatMap((item: any) => item.content ?? [])
    .filter((c: any) => c.type === 'output_text')
    .map((c: any) => (c.text ?? '') as string)
    .join('');

  const functionCalls: any[] = output.filter((item: any) => item.type === 'function_call');

  // 1. Function calls (shell_script, MCP tools, web search, etc.)
  const tool_calls: AIToolCall[] = functionCalls.map((item: any) => ({
    id: item.call_id as string,
    name: item.name as string,
    arguments: JSON.parse(item.arguments || '{}') as Record<string, unknown>,
  }));

  const finishReason: 'stop' | 'tool_calls' | 'length' =
    tool_calls.length > 0 ? 'tool_calls' : response.status === 'incomplete' ? 'length' : 'stop';

  const usage = usageFromOpenAIResponsesUsage(response.usage);

  const assistantMessage: AIMessage = {
    role: 'assistant',
    content: textContent,
    ...(tool_calls.length ? { tool_calls } : {}),
  };

  return {
    content: textContent,
    finish_reason: finishReason,
    tool_calls: tool_calls.length ? tool_calls : undefined,
    usage,
    model: response.model ?? modelName,
    assistantMessage,
  };
}

/**
 * Fetch wrapper backed by Node's https module (HTTP/1.1 only).
 *
 * Node's built-in fetch uses undici which maintains a global HTTP/2 session
 * pool. When a session is destroyed after an idle period (common on long-running
 * tasks) the very next request on the same pool throws ERR_HTTP2_INVALID_SESSION
 * which the SDKs surface as "Connection error.". Because the pool is global,
 * creating a new client instance does NOT help — it still reuses the stale
 * session. Using https.request forces HTTP/1.1 and bypasses undici entirely,
 * eliminating the error at its root. Applied to all AI provider adapters.
 */
const geminiFetchMarker = Symbol.for('omnikey.usage.geminiFetch');
function installGeminiUsageTransport(): void {
  if ((globalThis.fetch as unknown as Record<symbol, boolean>)[geminiFetchMarker]) return;
  const delegate = globalThis.fetch;
  const wrapped: typeof fetch = (input, init) =>
    usageAttempt.getStore()?.provider === 'gemini'
      ? meteredFetch(input, init, delegate)
      : delegate(input, init);
  (wrapped as unknown as Record<symbol, boolean>)[geminiFetchMarker] = true;
  globalThis.fetch = wrapped;
}

let meteringDependencies:
  | Promise<
      [
        typeof import('./agentSettingsStore'),
        typeof import('./usageRecorder'),
        typeof import('./logger'),
      ]
    >
  | undefined;
async function persistAttempt(attempt: ReturnType<typeof newUsageAttempt>): Promise<void> {
  const context = usageContext.getStore();
  if (!context || !attempt.recordingEnabled) return;
  const [, { deliverUsageEvent }, { logger }] = await (meteringDependencies ??= Promise.all([
    import('./agentSettingsStore'),
    import('./usageRecorder'),
    import('./logger'),
  ]));
  try {
    await deliverUsageEvent(logger, {
      ...context,
      id: attempt.id,
      provider: attempt.provider,
      model: attempt.model,
      usage: attempt.usage,
      createdAt: new Date().toISOString(),
    });
  } catch (error) {
    logger.error('Usage persistence failed; provider outcome preserved', {
      eventId: attempt.id,
      error,
    });
  }
}

// SDK retries call fetch again. Each HTTP attempt gets its own durable identity;
// observing a response never consumes or changes the SDK's copy of its payload.
async function meteredFetch(
  input: Parameters<typeof fetch>[0],
  init?: Parameters<typeof fetch>[1],
  transport: typeof fetch = http1Fetch,
): ReturnType<typeof fetch> {
  const parent = usageAttempt.getStore();
  const context = usageContext.getStore();
  if (!parent || !context) return transport(input, init);
  parent.transportObserved = true;
  const attempt = newUsageAttempt(parent.provider, parent.model);
  attempt.recordingEnabled = parent.recordingEnabled;
  let response: Response;
  try {
    response = await transport(input, init);
  } catch (error) {
    await persistAttempt(attempt);
    throw error;
  }
  const parse = (value: any) => {
    const u = value?.usage ?? value?.error?.usage;
    const normalized =
      attempt.provider === 'gemini'
        ? usageFromGeminiMetadata(value?.usageMetadata ?? value?.error?.usageMetadata)
        : attempt.provider === 'anthropic'
          ? u && value?.type !== 'message_delta'
            ? usageFromAnthropicUsage(u)
            : undefined
          : u
            ? 'input_tokens' in u
              ? usageFromOpenAIResponsesUsage(u)
              : usageFromOpenAIChatUsage(u)
            : undefined;
    if (normalized) attempt.usage = normalized;
    // Anthropic message_delta contains output totals, while message_start has input.
    if (value?.message?.usage) attempt.usage = usageFromAnthropicUsage(value.message.usage);
    if (value?.type === 'message_delta' && u && attempt.usage) {
      attempt.usage.completion_tokens = u.output_tokens ?? attempt.usage.completion_tokens;
      attempt.usage.total_tokens =
        (attempt.usage.prompt_tokens ?? 0) + (attempt.usage.completion_tokens ?? 0);
    }
    if (value?.response?.usage) attempt.usage = usageFromOpenAIResponsesUsage(value.response.usage);
    if (value?.model ?? value?.message?.model ?? value?.response?.model)
      attempt.model = value.model ?? value.message?.model ?? value.response?.model;
  };
  const reader = response.body?.getReader();
  if (!reader) {
    await persistAttempt(attempt);
    return response;
  }
  const decoder = new TextDecoder();
  const sse = response.headers.get('content-type')?.includes('text/event-stream');
  let buffer = '';
  let done = false;
  const finish = async () => {
    if (done) return;
    done = true;
    if (buffer) {
      try {
        parse(JSON.parse(sse ? buffer.replace(/^data: ?/, '') : buffer));
      } catch {
        /* not a usage payload */
      }
    }
    await usageContext.run(context, () => persistAttempt(attempt));
  };
  const body = new ReadableStream<Uint8Array>({
    async pull(controller) {
      try {
        const next = await reader.read();
        if (next.done) {
          await finish();
          controller.close();
          return;
        }
        buffer += decoder.decode(next.value, { stream: true });
        if (sse) {
          const lines = buffer.split('\n');
          buffer = lines.pop() ?? '';
          for (const line of lines)
            if (line.startsWith('data:')) {
              try {
                parse(JSON.parse(line.slice(5).replace(/^ /, '')));
              } catch {
                /* done marker/non-JSON */
              }
            }
        }
        controller.enqueue(next.value);
      } catch (error) {
        try {
          await finish();
        } finally {
          controller.error(error);
        }
      }
    },
    async cancel(reason) {
      try {
        await reader.cancel(reason);
      } finally {
        await finish();
      }
    },
  });
  return new Response(body, {
    status: response.status,
    statusText: response.statusText,
    headers: response.headers,
  });
}

async function http1Fetch(
  input: Parameters<typeof fetch>[0],
  init?: Parameters<typeof fetch>[1],
): ReturnType<typeof fetch> {
  const urlStr =
    typeof input === 'string'
      ? input
      : input instanceof URL
        ? input.toString()
        : (input as Request).url;
  const url = new URL(urlStr);

  const method = init?.method ?? (input instanceof Request ? (input as Request).method : 'GET');

  const rawHeaders: Record<string, string> = {};
  if (input instanceof Request) {
    (input as Request).headers.forEach((v: string, k: string) => {
      rawHeaders[k] = v;
    });
  }
  const ih = init?.headers;
  if (ih) {
    if (ih instanceof Headers) {
      ih.forEach((v, k) => {
        rawHeaders[k] = v;
      });
    } else if (Array.isArray(ih)) {
      for (const [k, v] of ih) rawHeaders[k] = v;
    } else {
      Object.assign(rawHeaders, ih as Record<string, string>);
    }
  }

  const bodySource = init?.body ?? (input instanceof Request ? (input as Request).body : null);
  let bodyBuf: Buffer | null = null;
  if (bodySource != null) {
    if (typeof bodySource === 'string') {
      bodyBuf = Buffer.from(bodySource, 'utf8');
    } else if (Buffer.isBuffer(bodySource)) {
      bodyBuf = bodySource as Buffer;
    } else if (bodySource instanceof Uint8Array) {
      bodyBuf = Buffer.from(bodySource);
    } else if (typeof (bodySource as any)[Symbol.asyncIterator] === 'function') {
      const chunks: Buffer[] = [];
      for await (const chunk of bodySource as AsyncIterable<Uint8Array>) {
        chunks.push(Buffer.from(chunk));
      }
      bodyBuf = Buffer.concat(chunks);
    }
    if (bodyBuf && !rawHeaders['content-length']) {
      rawHeaders['content-length'] = String(bodyBuf.length);
    }
  }

  return new Promise((resolve, reject) => {
    const req = https.request(
      {
        hostname: url.hostname,
        port: url.port ? Number(url.port) : 443,
        path: url.pathname + url.search,
        method,
        headers: rawHeaders,
      },
      (res) => {
        const responseHeaders = new Headers();
        for (const [k, v] of Object.entries(res.headers)) {
          if (v != null) {
            responseHeaders.set(k, Array.isArray(v) ? v.join(', ') : v);
          }
        }
        resolve(
          new Response(Readable.toWeb(res) as ReadableStream<Uint8Array>, {
            status: res.statusCode ?? 200,
            statusText: res.statusMessage ?? '',
            headers: responseHeaders,
          }),
        );
      },
    );

    req.on('error', reject);

    const signal = init?.signal as AbortSignal | undefined;
    if (signal?.aborted) {
      req.destroy();
      reject(new DOMException('The operation was aborted', 'AbortError'));
      return;
    }
    signal?.addEventListener('abort', () => {
      req.destroy();
      reject(new DOMException('The operation was aborted', 'AbortError'));
    });

    if (bodyBuf) req.write(bodyBuf);
    req.end();
  });
}

class OpenAIResponsesAdapter {
  private client: OpenAI;

  constructor(apiKey: string) {
    this.client = new OpenAI({ apiKey, fetch: meteredFetch as unknown as typeof fetch });
  }

  async complete(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions,
  ): Promise<AICompletionResult> {
    const { instructions, input } = toResponsesInput(messages);
    const tools = options.tools?.length ? toResponsesTools(options.tools) : [];

    const response = await (this.client.responses as any).create(
      {
        model,
        ...(instructions ? { instructions } : {}),
        input,
        tools,
        ...(options.toolChoice
          ? { tool_choice: { type: 'function', name: options.toolChoice } }
          : {}),
        ...(modelSupportsTemperature(model) ? { temperature: options.temperature ?? 0.2 } : {}),
        ...(options.maxTokens ? { max_output_tokens: options.maxTokens } : {}),
        ...openAICacheRequestOptions(options),
      },
      { signal: options.signal },
    );
    return fromResponsesOutput(response, model);
  }

  async streamComplete(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions,
    onDelta: (delta: string) => void,
  ): Promise<{ usage?: AIUsage; model: string }> {
    const { instructions, input } = toResponsesInput(messages);

    const stream = (this.client.responses as any).stream({
      model,
      ...(instructions ? { instructions } : {}),
      input,
      ...(modelSupportsTemperature(model) ? { temperature: options.temperature ?? 0.3 } : {}),
      ...(options.maxTokens ? { max_output_tokens: options.maxTokens } : {}),
      ...openAICacheRequestOptions(options),
    });

    for await (const event of stream as AsyncIterable<any>) {
      if (event.type === 'response.output_text.delta' && event.delta) {
        onDelta(event.delta as string);
      }
    }

    let usage: AIUsage | undefined;
    try {
      const finalResponse = await stream.finalResponse();
      if (finalResponse?.usage) {
        usage = usageFromOpenAIResponsesUsage(finalResponse.usage);
      }
    } catch {
      // finalResponse may throw if the stream was already consumed
    }

    return { usage, model };
  }
}

// ---------------------------------------------------------------------------
// Open model adapter (OpenAI-compatible REST API)
// ---------------------------------------------------------------------------

/**
 * The legacy `nemotron` provider slot now acts as a generic open-model path:
 * it can target NVIDIA NIM, vLLM, LM Studio, Ollama/OpenAI-compatible gateways,
 * or any other server that speaks an OpenAI-compatible API. Chat Completions is
 * the default because it is the broadest common denominator; users can opt into
 * Responses API when their gateway exposes `/v1/responses`.
 *
 * Notes on open-model quirks:
 *  - The endpoint accepts `temperature`, `top_p`, `max_tokens`, and `tools`
 *    in the standard OpenAI shape, so no schema translation is needed.
 *  - Image generation is not exposed for this text-only provider path, so
 *    `generateImage` is intentionally not implemented (the unified `AIClient`
 *    surfaces a clear error for unsupported providers).
 *  - Local deployments can use any non-empty API key if the server requires a
 *    placeholder value rather than a real credential.
 */
class NemotronAdapter {
  private client: OpenAI;
  private useResponsesApi: boolean;

  constructor(apiKey: string, baseURL: string, useResponsesApi = false) {
    this.client = new OpenAI({ apiKey, baseURL, fetch: meteredFetch as unknown as typeof fetch });
    this.useResponsesApi = useResponsesApi;
  }

  async complete(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions,
  ): Promise<AICompletionResult> {
    if (this.useResponsesApi) {
      // Same downgrade as streamComplete: gateways that only speak
      // /chat/completions must not turn an opt-in flag into a hard failure.
      // Nothing has been returned to the caller yet, so retrying is free.
      try {
        const { instructions, input } = toResponsesInput(messages);
        const tools = options.tools?.length ? toResponsesTools(options.tools) : [];

        const response = await (this.client.responses as any).create(
          {
            model,
            ...(instructions ? { instructions } : {}),
            input,
            tools,
            ...(modelSupportsTemperature(model) ? { temperature: options.temperature ?? 0.2 } : {}),
            ...(options.maxTokens ? { max_output_tokens: options.maxTokens } : {}),
          },
          { signal: options.signal },
        );
        return fromResponsesOutput(response, model);
      } catch (error) {
        if (options.signal?.aborted) throw error;
        this.useResponsesApi = false;
      }
    }

    const oaiMessages = toOpenAIMessages(messages);
    const tools = options.tools?.length ? toOpenAITools(options.tools) : undefined;

    const completion = await this.client.chat.completions.create(
      {
        model,
        messages: oaiMessages,
        tools: tools?.length ? tools : undefined,
        ...(options.toolChoice
          ? { tool_choice: { type: 'function', function: { name: options.toolChoice } } }
          : {}),
        ...(modelSupportsTemperature(model) ? { temperature: options.temperature ?? 0.2 } : {}),
        max_tokens: options.maxTokens,
      } as any,
      { signal: options.signal },
    );

    const choice = completion.choices[0];
    const msg = choice.message;
    const content = (msg.content ?? '').toString().trim();

    const tool_calls: AIToolCall[] | undefined = msg.tool_calls
      ?.filter(
        (
          tc,
        ): tc is OpenAI.Chat.Completions.ChatCompletionMessageToolCall & {
          type: 'function';
          function: { name: string; arguments: string };
        } => tc.type === 'function' && 'function' in tc,
      )
      .map((tc) => ({
        id: tc.id,
        name: tc.function.name,
        arguments: JSON.parse(tc.function.arguments || '{}') as Record<string, unknown>,
      }));

    const finishReason =
      choice.finish_reason === 'tool_calls'
        ? 'tool_calls'
        : choice.finish_reason === 'length'
          ? 'length'
          : 'stop';

    const usage = usageFromOpenAIChatUsage(completion.usage);

    const assistantMessage: AIMessage = {
      role: 'assistant',
      content,
      ...(tool_calls?.length ? { tool_calls } : {}),
    };

    return { content, finish_reason: finishReason, tool_calls, usage, model, assistantMessage };
  }

  async streamComplete(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions,
    onDelta: (delta: string) => void,
  ): Promise<{ usage?: AIUsage; model: string }> {
    if (this.useResponsesApi) {
      // Track whether anything reached the caller. The Responses API is
      // opt-in via OPEN_MODEL_RESPONSES_API_ENABLED, but "open model" covers
      // any OpenAI-compatible gateway, and most of them (NVIDIA NIM included)
      // implement only /chat/completions. Against those, the SDK's stream
      // helper fails while assembling the response — "missing content at
      // index 0" — after emitting nothing. Falling back to chat completions
      // turns a hard, silent breakage into a transparent downgrade.
      let emitted = 0;

      try {
        const { instructions, input } = toResponsesInput(messages);

        const stream = (this.client.responses as any).stream({
          model,
          ...(instructions ? { instructions } : {}),
          input,
          ...(modelSupportsTemperature(model) ? { temperature: options.temperature ?? 0.3 } : {}),
          ...(options.maxTokens ? { max_output_tokens: options.maxTokens } : {}),
        });

        for await (const event of stream as AsyncIterable<any>) {
          if (event.type === 'response.output_text.delta' && event.delta) {
            emitted += 1;
            onDelta(event.delta as string);
          }
        }

        let usage: AIUsage | undefined;
        try {
          const finalResponse = await stream.finalResponse();
          if (finalResponse?.usage) {
            usage = usageFromOpenAIResponsesUsage(finalResponse.usage);
          }
        } catch {
          // finalResponse may throw if the stream was already consumed.
        }

        return { usage, model };
      } catch (err) {
        // Only safe to retry if the caller has seen nothing yet; re-running
        // after partial output would duplicate text mid-stream.
        if (emitted > 0) throw err;

        // Latch the downgrade so every later call skips the doomed round
        // trip instead of paying for it again.
        this.useResponsesApi = false;
      }
    }

    return this.streamViaChatCompletions(model, messages, options, onDelta);
  }

  private async streamViaChatCompletions(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions,
    onDelta: (delta: string) => void,
  ): Promise<{ usage?: AIUsage; model: string }> {
    const oaiMessages = toOpenAIMessages(messages);

    const stream = (await this.client.chat.completions.create({
      model,
      messages: oaiMessages,
      ...(modelSupportsTemperature(model) ? { temperature: options.temperature ?? 0.3 } : {}),
      max_tokens: options.maxTokens,
      stream: true,
      stream_options: { include_usage: true },
    } as any)) as unknown as AsyncIterable<any>;

    let usage: AIUsage | undefined;

    for await (const part of stream) {
      const delta = part.choices?.[0]?.delta?.content ?? '';
      if (delta) {
        onDelta(delta);
      }
      if (part.usage) {
        usage = usageFromOpenAIChatUsage(part.usage);
      }
    }

    return { usage, model };
  }
}

// ---------------------------------------------------------------------------
// Gemini adapter
// ---------------------------------------------------------------------------

class GeminiAdapter {
  private client: GoogleGenAI;

  constructor(apiKey: string) {
    installGeminiUsageTransport();
    this.client = new GoogleGenAI({ apiKey });
  }

  async complete(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions,
  ): Promise<AICompletionResult> {
    const { systemInstruction, contents } = toGeminiContents(messages);
    const tools = options.tools?.length ? toGeminiTools(options.tools) : undefined;

    const response = await this.client.models.generateContent({
      model,
      contents,
      config: {
        abortSignal: options.signal,
        maxOutputTokens: options.maxTokens,
        ...(systemInstruction ? { systemInstruction } : {}),
        ...(tools?.length ? { tools } : {}),
        ...(modelSupportsTemperature(model) ? { temperature: options.temperature ?? 0.2 } : {}),
      },
    });

    const candidate = response.candidates?.[0];
    const parts = candidate?.content?.parts ?? [];

    const textContent = parts
      .filter((p) => p.text != null)
      .map((p) => p.text ?? '')
      .join('');

    const functionCalls = parts.filter((p) => p.functionCall != null);
    const tool_calls: AIToolCall[] | undefined = functionCalls.length
      ? functionCalls.map((p) => ({
          id: cuid(),
          name: p.functionCall!.name ?? '',
          arguments: (p.functionCall!.args ?? {}) as Record<string, unknown>,
        }))
      : undefined;

    const finishReason =
      candidate?.finishReason === 'MAX_TOKENS'
        ? 'length'
        : tool_calls?.length
          ? 'tool_calls'
          : 'stop';

    const usage = usageFromGeminiMetadata(response.usageMetadata);

    const assistantMessage: AIMessage = {
      role: 'assistant',
      content: textContent,
      ...(tool_calls?.length ? { tool_calls } : {}),
    };

    return {
      content: textContent,
      finish_reason: finishReason,
      tool_calls,
      usage,
      model,
      assistantMessage,
    };
  }

  async streamComplete(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions,
    onDelta: (delta: string) => void,
  ): Promise<{ usage?: AIUsage; model: string }> {
    const { systemInstruction, contents } = toGeminiContents(messages);

    const stream = await this.client.models.generateContentStream({
      model,
      contents,
      config: {
        ...(systemInstruction ? { systemInstruction } : {}),
        ...(modelSupportsTemperature(model) ? { temperature: options.temperature ?? 0.3 } : {}),
      },
    });

    let usage: AIUsage | undefined;

    for await (const chunk of stream) {
      if (chunk.usageMetadata) usage = usageFromGeminiMetadata(chunk.usageMetadata);
      const text = chunk.text ?? '';
      if (text) onDelta(text);
    }

    return { usage, model };
  }

  /**
   * Generates an image using Gemini Imagen and returns base64 image bytes.
   *
   * @param options - Unified image-generation options.
   * @returns Provider-normalized image payload and optional compatibility note.
   */
  async generateImage(options: AIImageGenerateOptions): Promise<AIImageGenerateResult> {
    const requestedFormat = options.format ?? 'png';
    const size = options.size ?? '1024x1024';
    const quality = options.quality ?? 'medium';

    const aspectRatio = size === '1024x1536' ? '2:3' : size === '1536x1024' ? '3:2' : '1:1';

    // Imagen in this SDK path supports png/jpeg output directly. WebP requests
    // are downgraded to PNG and surfaced with a note.
    const outputMimeType = requestedFormat === 'jpeg' ? 'image/jpeg' : 'image/png';

    const response = await this.client.models.generateImages({
      model: 'imagen-4.0-generate-001',
      prompt: options.prompt,
      config: {
        abortSignal: options.signal,
        numberOfImages: 1,
        aspectRatio,
        outputMimeType,
        guidanceScale: quality === 'high' ? 8 : quality === 'low' ? 5 : 6.5,
      },
    });

    usageFromGeminiMetadata((response as { usageMetadata?: unknown }).usageMetadata);
    const generated = response.generatedImages?.[0]?.image;
    const imageBase64 = generated?.imageBytes;
    if (!imageBase64) {
      throw new Error('Gemini image generation returned no image data');
    }

    const mimeType = generated?.mimeType || outputMimeType;
    const note =
      requestedFormat === 'webp'
        ? 'Gemini does not currently return WebP in this path; image was generated as PNG.'
        : undefined;

    return { imageBase64, mimeType, provider: 'gemini', note };
  }
}

// ---------------------------------------------------------------------------
// Main AIClient
// ---------------------------------------------------------------------------

export class AIClient {
  private provider: AIProvider;
  private openai?: OpenAIAdapter;
  private openaiResponses?: OpenAIResponsesAdapter;
  private anthropic?: AnthropicAdapter;
  private gemini?: GeminiAdapter;
  private nemotron?: NemotronAdapter;

  constructor(
    provider: AIProvider,
    apiKey: string,
    options: { nemotronBaseURL?: string; nemotronResponsesApiEnabled?: boolean } = {},
  ) {
    this.provider = provider;
    if (provider === 'openai') {
      // Instantiate both adapters so routing can be selected per request.
      // Current GPT-5 family models use Responses API, while legacy chat
      // models continue to use Chat Completions.
      this.openaiResponses = new OpenAIResponsesAdapter(apiKey);
      this.openai = new OpenAIAdapter(apiKey);
    } else if (provider === 'anthropic') {
      this.anthropic = new AnthropicAdapter(apiKey);
    } else if (provider === 'gemini') {
      this.gemini = new GeminiAdapter(apiKey);
    } else if (provider === 'nemotron') {
      // Default to the public NVIDIA NIM gateway for backward compatibility.
      // OPEN_MODEL_BASE_URL / NEMOTRON_BASE_URL can point at any compatible
      // gateway, and the model id comes from the chat model selector.
      const baseURL = options.nemotronBaseURL || 'https://integrate.api.nvidia.com/v1';
      this.nemotron = new NemotronAdapter(apiKey, baseURL, options.nemotronResponsesApiEnabled);
    }
  }

  private async metered<T>(model: string, run: () => Promise<T>): Promise<T> {
    const context = usageContext.getStore();
    if (!context) return run();
    const attempt = newUsageAttempt(this.provider, model);
    const [{ getAgentSettings }, , { logger }] = await (meteringDependencies ??= Promise.all([
      import('./agentSettingsStore'),
      import('./usageRecorder'),
      import('./logger'),
    ]));
    try {
      attempt.recordingEnabled = (await getAgentSettings()).usageRecordingEnabled;
    } catch (error) {
      logger.error('Usage recording decision unavailable before provider request', { error });
    }

    return usageAttempt.run(attempt, async () => {
      let result: T | undefined;
      try {
        result = await run();
        const reported = result as { usage?: AIUsage; model?: string };
        if (reported.usage) attempt.usage = reported.usage;
        if (reported.model) attempt.model = reported.model;
        return result;
      } catch (error) {
        // Some providers attach final usage to an error/abort response.
        const raw = error as { usage?: unknown; error?: { usage?: unknown } };
        const u = raw?.usage ?? raw?.error?.usage;
        if (u) {
          attempt.usage =
            this.provider === 'anthropic'
              ? usageFromAnthropicUsage(u)
              : this.provider === 'gemini'
                ? usageFromGeminiMetadata(u)
                : 'input_tokens' in (u as object)
                  ? usageFromOpenAIResponsesUsage(u)
                  : usageFromOpenAIChatUsage(u);
        }
        throw error;
      } finally {
        // Load persistence lazily: pure adapters and unscoped helpers must not
        // initialize a database simply by importing AIClient.
        if (attempt.usage) {
          attempt.usage.event_id = attempt.id;
          attempt.usage.provider = this.provider;
        }
        if (!attempt.transportObserved) await persistAttempt(attempt);
      }
    });
  }

  async complete(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions = {},
  ): Promise<AICompletionResult> {
    return this.metered(model, () => this.completeUnmetered(model, messages, options));
  }

  async streamComplete(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions = {},
    onDelta: (delta: string) => void,
  ): Promise<{ usage?: AIUsage; model: string }> {
    return this.metered(model, () =>
      this.streamCompleteUnmetered(model, messages, options, onDelta),
    );
  }

  async generateImage(options: AIImageGenerateOptions): Promise<AIImageGenerateResult> {
    return withUsagePurpose('image', () =>
      this.metered(this.provider === 'openai' ? 'gpt-image-1' : 'imagen-4.0-generate-001', () =>
        this.generateImageUnmetered(options),
      ),
    );
  }

  getProvider(): AIProvider {
    return this.provider;
  }

  private async completeUnmetered(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions = {},
  ): Promise<AICompletionResult> {
    if (this.provider === 'openai' && modelUsesOpenAIResponsesApi(model) && this.openaiResponses) {
      return this.openaiResponses.complete(model, messages, options);
    }
    if (this.provider === 'openai' && this.openai) {
      return this.openai.complete(model, messages, options);
    }
    if (this.provider === 'anthropic' && this.anthropic) {
      return this.anthropic.complete(model, messages, options);
    }
    if (this.provider === 'gemini' && this.gemini) {
      return this.gemini.complete(model, messages, options);
    }
    if (this.provider === 'nemotron' && this.nemotron) {
      return this.nemotron.complete(model, messages, options);
    }
    throw new Error(`AI provider "${this.provider}" is not configured.`);
  }

  private async streamCompleteUnmetered(
    model: string,
    messages: AIMessage[],
    options: CompletionOptions = {},
    onDelta: (delta: string) => void,
  ): Promise<{ usage?: AIUsage; model: string }> {
    if (this.provider === 'openai' && modelUsesOpenAIResponsesApi(model) && this.openaiResponses) {
      return this.openaiResponses.streamComplete(model, messages, options, onDelta);
    }
    if (this.provider === 'openai' && this.openai) {
      return this.openai.streamComplete(model, messages, options, onDelta);
    }
    if (this.provider === 'anthropic' && this.anthropic) {
      return this.anthropic.streamComplete(model, messages, options, onDelta);
    }
    if (this.provider === 'gemini' && this.gemini) {
      return this.gemini.streamComplete(model, messages, options, onDelta);
    }
    if (this.provider === 'nemotron' && this.nemotron) {
      return this.nemotron.streamComplete(model, messages, options, onDelta);
    }
    throw new Error(`AI provider "${this.provider}" is not configured.`);
  }

  /**
   * Reports whether the configured provider can generate images.
   *
   * Centralising this check means agent tool registration and system-prompt
   * builders no longer need to keep a hand-maintained allow/deny list of
   * providers — they ask the client directly. Currently OpenAI and Gemini
   * support image generation; Anthropic and the open-model path do not.
   */
  supportsImageGeneration(): boolean {
    return this.provider === 'openai' || this.provider === 'gemini';
  }

  /**
   * Generates an image with the currently configured provider.
   *
   * Supported providers are OpenAI and Gemini. Anthropic and open models do not
   * currently expose a text-to-image generation endpoint in this project.
   *
   * @param options - Unified image-generation options.
   * @returns Provider-normalized image payload.
   */
  private async generateImageUnmetered(
    options: AIImageGenerateOptions,
  ): Promise<AIImageGenerateResult> {
    if (this.provider === 'openai' && this.openai) {
      return this.openai.generateImage(options);
    }
    if (this.provider === 'gemini' && this.gemini) {
      return this.gemini.generateImage(options);
    }
    throw new Error(`Image generation is not supported for provider "${this.provider}".`);
  }
}

/**
 * Returns whether the given provider supports image generation.
 *
 * Module-level helper for callers that only have the provider id at hand
 * (e.g. system-prompt builders) and don't want to construct an `AIClient`.
 */
export function providerSupportsImageGeneration(provider: AIProvider): boolean {
  return provider === 'openai' || provider === 'gemini';
}

// ---------------------------------------------------------------------------
// Message format converters — OpenAI
// ---------------------------------------------------------------------------

function toOpenAIMessages(
  messages: AIMessage[],
): OpenAI.Chat.Completions.ChatCompletionMessageParam[] {
  const result: OpenAI.Chat.Completions.ChatCompletionMessageParam[] = [];
  for (const msg of messages) {
    if (msg.role === 'system') {
      result.push({ role: 'system', content: msg.content });
    } else if (msg.role === 'user') {
      result.push({ role: 'user', content: msg.content });
    } else if (msg.role === 'assistant') {
      if (msg.tool_calls?.length) {
        result.push({
          role: 'assistant',
          content: msg.content || null,
          tool_calls: msg.tool_calls.map((tc) => ({
            id: tc.id,
            type: 'function' as const,
            function: { name: tc.name, arguments: JSON.stringify(tc.arguments) },
          })),
        });
      } else {
        result.push({ role: 'assistant', content: msg.content });
      }
    } else if (msg.role === 'tool' && msg.tool_call_id) {
      result.push({
        role: 'tool',
        tool_call_id: msg.tool_call_id,
        content: msg.content,
      });
    }
  }
  return result;
}

function toOpenAITools(tools: AITool[]): OpenAI.Chat.Completions.ChatCompletionTool[] {
  return tools.map((t) => ({
    type: 'function' as const,
    function: {
      name: t.name,
      description: t.description,
      parameters: t.parameters as Record<string, unknown>,
    },
  }));
}

// ---------------------------------------------------------------------------
// Message format converters — Anthropic
// ---------------------------------------------------------------------------

type AnthropicMessageParam = Anthropic.MessageParam;

function appendAnthropicUserText(messages: AnthropicMessageParam[], text: string): void {
  const prev = messages[messages.length - 1];
  if (!prev || prev.role !== 'user') {
    messages.push({ role: 'user', content: text });
    return;
  }

  if (Array.isArray(prev.content)) {
    (prev.content as Anthropic.ContentBlockParam[]).push({ type: 'text', text });
    return;
  }

  prev.content = `${prev.content}\n\n${text}`;
}

function appendAnthropicToolResult(
  messages: AnthropicMessageParam[],
  toolResult: Anthropic.ToolResultBlockParam,
): void {
  const prev = messages[messages.length - 1];
  if (!prev || prev.role !== 'user') {
    messages.push({ role: 'user', content: [toolResult] });
    return;
  }

  if (Array.isArray(prev.content)) {
    (prev.content as Anthropic.ContentBlockParam[]).push(toolResult);
    return;
  }

  prev.content = [{ type: 'text', text: prev.content }, toolResult];
}

function toAnthropicMessages(messages: AIMessage[]): {
  system: string | undefined;
  messages: AnthropicMessageParam[];
} {
  let system: string | undefined;
  const result: AnthropicMessageParam[] = [];

  for (const msg of messages) {
    if (msg.role === 'system') {
      // Anthropic takes system as a top-level param; concatenate if multiple
      system = system ? `${system}\n${msg.content}` : msg.content;
      continue;
    }

    if (msg.role === 'tool' && msg.tool_call_id) {
      // Tool results must go into the user role
      const toolResult: Anthropic.ToolResultBlockParam = {
        type: 'tool_result',
        tool_use_id: msg.tool_call_id,
        content: msg.content,
      };
      appendAnthropicToolResult(result, toolResult);
      continue;
    }

    if (msg.role === 'assistant' && msg.tool_calls?.length) {
      const blocks: Anthropic.ContentBlockParam[] = [];
      if (msg.content) {
        blocks.push({ type: 'text', text: msg.content });
      }
      for (const tc of msg.tool_calls) {
        blocks.push({
          type: 'tool_use',
          id: tc.id,
          name: tc.name,
          input: tc.arguments,
        });
      }
      result.push({ role: 'assistant', content: blocks });
      continue;
    }

    if (msg.role === 'assistant') {
      result.push({ role: 'assistant', content: msg.content });
    } else {
      appendAnthropicUserText(result, msg.content);
    }
  }

  return { system, messages: result };
}

function toAnthropicTools(tools: AITool[]): Anthropic.Tool[] {
  return tools.map((t) => ({
    name: t.name,
    description: t.description,
    input_schema: t.parameters as Anthropic.Tool.InputSchema,
  }));
}

// ---------------------------------------------------------------------------
// Message format converters — Gemini
// ---------------------------------------------------------------------------

function appendGeminiUserParts(contents: Content[], parts: NonNullable<Content['parts']>): void {
  const prev = contents[contents.length - 1];
  if (prev?.role === 'user') {
    prev.parts = [...(prev.parts ?? []), ...parts];
  } else {
    contents.push({ role: 'user', parts });
  }
}

function toGeminiContents(messages: AIMessage[]): {
  systemInstruction: string | undefined;
  contents: Content[];
} {
  let systemInstruction: string | undefined;
  const contents: Content[] = [];

  for (const msg of messages) {
    if (msg.role === 'system') {
      systemInstruction = systemInstruction ? `${systemInstruction}\n${msg.content}` : msg.content;
      continue;
    }

    if (msg.role === 'tool' && msg.tool_call_id) {
      // Tool responses go as user messages with functionResponse parts
      const responsePart = {
        functionResponse: {
          name: msg.tool_name ?? 'tool',
          response: { result: msg.content },
        },
      };
      appendGeminiUserParts(contents, [responsePart]);
      continue;
    }

    if (msg.role === 'assistant' && msg.tool_calls?.length) {
      const parts = msg.tool_calls.map((tc) => ({
        functionCall: { name: tc.name, args: tc.arguments },
      }));
      if (msg.content) {
        parts.unshift({ functionCall: undefined, text: msg.content } as any);
      }
      contents.push({ role: 'model', parts });
      continue;
    }

    const role = msg.role === 'assistant' ? 'model' : 'user';
    if (role === 'user') {
      appendGeminiUserParts(contents, [{ text: msg.content }]);
    } else {
      contents.push({ role, parts: [{ text: msg.content }] });
    }
  }

  return { systemInstruction, contents };
}

function toGeminiTools(tools: AITool[]): GeminiTool[] {
  return [
    {
      functionDeclarations: tools.map((t) => ({
        name: t.name,
        description: t.description,
        parameters: t.parameters as any,
      })),
    },
  ];
}

// ---------------------------------------------------------------------------
// Shared singleton — import this instead of constructing a new AIClient
// ---------------------------------------------------------------------------

export const aiClient = new AIClient(config.aiProvider, config.aiApiKey, {
  nemotronBaseURL: config.nemotronBaseUrl,
  nemotronResponsesApiEnabled: config.nemotronResponsesApiEnabled,
});
