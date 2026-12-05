import { withUsageContext } from './usageContext';
import express, { NextFunction, Request, Response } from 'express';
import { Logger } from 'winston';
import zod from 'zod';
import { EnhanceCommand, OmniKeyError } from './types';
import {
  enhancePromptSystemInstruction,
  grammarPromptSystemInstruction,
  OMNIKEY_DIRECTIVE_SYSTEM_INSTRUCTION,
  OUTPUT_FORMAT_INSTRUCTION,
  TASK_OUTPUT_FORMAT_INSTRUCTION,
  taskPromptSystemInstruction,
} from './prompts';
import { config } from './config';
import { AuthLocals, authMiddleware } from './authMiddleware';
import { Subscription } from './models/subscription';
import { decompressString } from './compression';
import { SubscriptionTaskTemplate } from './models/subscriptionTaskTemplate';
import { aiClient, AIMessage, getFixedHelperModel, modelSupportsTemperature } from './ai-client';
import type { UsageMode } from './usageRecorder';
import { getAgentSettings, selectedAgentModelForProvider } from './agentSettingsStore';

function parseImprovedTextResponse(logger: Logger, response: string): string {
  const match = response.match(/<improved_text>([\s\S]*?)<\/improved_text>/);
  if (match && match[1]) {
    return match[1].trim();
  }
  logger.warn(
    'LLM response did not contain expected <improved_text> tags; returning raw response.',
  );
  return response.trim();
}

const enhanceRequestSchema = zod.object({
  text: zod.string(),
});

type OmniKeyDirective = {
  instructions: string;
  context: string;
};

const OMNIKEY_DIRECTIVE_PATTERN = /(?:^|(?<=\s))@omnikeyai\b(?!\.)\s*:?\s*/i;

function extractOmniKeyDirective(text: string): OmniKeyDirective | null {
  const match = OMNIKEY_DIRECTIVE_PATTERN.exec(text);
  if (!match) return null;

  const instructions = text.slice(match.index + match[0].length).trim();
  if (!instructions) return null;

  return {
    instructions,
    context: text.slice(0, match.index).trim(),
  };
}

/**
 * Detects @omnikeyai before any feature-specific handler runs. Directive
 * requests are handled here so enhance/grammar/custom-task flows remain their
 * normal shortcut flows.
 */
export async function omniKeyDirectiveMiddleware(
  req: Request,
  res: Response<any, AuthLocals>,
  next: NextFunction,
): Promise<void> {
  const text = typeof req.body?.text === 'string' ? req.body.text : '';
  const directive = extractOmniKeyDirective(text);

  if (!directive) {
    next();
    return;
  }

  await handleOmniKeyDirectiveRequest(req, res, directive);
}

class TaskTemplateLookupError extends Error {
  constructor(cause: unknown) {
    super('Failed to load default task instructions.');
    this.name = 'TaskTemplateLookupError';
    (this as Error & { cause?: unknown }).cause = cause;
  }
}

export async function getPromptForCommand(
  logger: Logger,
  cmd: EnhanceCommand,
  subscription: Subscription,
): Promise<string | null> {
  if (cmd === 'enhance') {
    return enhancePromptSystemInstruction;
  }

  if (cmd === 'grammar') {
    return grammarPromptSystemInstruction;
  }

  try {
    const template = await SubscriptionTaskTemplate.findOne({
      where: { subscriptionId: subscription.id, isDefault: true },
      order: [['createdAt', 'ASC']],
    });

    if (template) {
      const decompressed = decompressString(template.instructions);
      if (decompressed?.trim()) {
        return decompressed;
      }
    }
  } catch (err) {
    logger.error('Error loading subscription task template.', {
      error: err,
      subscriptionId: subscription.id,
    });
    throw new TaskTemplateLookupError(err);
  }

  return '';
}

/**
 * Snapshot of the subscription's currently-default task template, used when
 * a brand-new agent session is created so the choice becomes tied to that
 * session for its entire lifetime.
 *
 * Both `id` and `heading` may be `null` when the user has no default template
 * configured — in which case the session was started with "No instruction".
 */
export interface TaskTemplateSnapshot {
  id: string | null;
  heading: string | null;
  instructions: string;
}

/**
 * Load the subscription's current default task template AND its identifying
 * metadata in a single query so callers can persist the id + heading
 * alongside the resolved instructions text.
 *
 * Returns `null` when no default template is configured. Failures are logged
 * and treated as "no template" so a transient DB blip never blocks a new
 * agent session from starting.
 */
export async function getDefaultTaskTemplateSnapshot(
  logger: Logger,
  subscription: Subscription,
): Promise<TaskTemplateSnapshot | null> {
  try {
    const template = await SubscriptionTaskTemplate.findOne({
      where: { subscriptionId: subscription.id, isDefault: true },
      order: [['createdAt', 'ASC']],
    });

    if (!template) return null;

    const decompressed = decompressString(template.instructions);
    if (!decompressed) return null;

    return {
      id: template.id,
      heading: template.heading ?? null,
      instructions: decompressed,
    };
  } catch (err) {
    logger.error('Error loading default task template snapshot; treating as "no template".', {
      error: err,
      subscriptionId: subscription.id,
    });
    return null;
  }
}

type CompletionUsage = {
  prompt_tokens?: number;
  completion_tokens?: number;
  total_tokens?: number;
};

async function getModelForCommand(cmd: EnhanceCommand): Promise<string> {
  const settings = await getAgentSettings();

  // Prompt enhancement and grammar default to a latency/cost-sensitive helper,
  // but users can opt into any model supported by their active provider.
  if (cmd === 'enhance' || cmd === 'grammar') {
    return settings.grammarEnhancementProvider === config.aiProvider &&
      settings.grammarEnhancementModel
      ? settings.grammarEnhancementModel
      : getFixedHelperModel(config.aiProvider);
  }

  // 'task' is the custom-task command and should follow the same DB-backed
  // provider model selected for OmniAgent turns.
  return selectedAgentModelForProvider(settings, config.aiProvider);
}

function usageModeForCommand(cmd: EnhanceCommand): UsageMode {
  return cmd === 'task' ? 'custom-task' : cmd;
}

export function createOmniKeyDirectiveMessages(directive: OmniKeyDirective): AIMessage[] {
  return [
    {
      role: 'system',
      content: [OMNIKEY_DIRECTIVE_SYSTEM_INSTRUCTION, TASK_OUTPUT_FORMAT_INSTRUCTION].join('\n'),
    },
    {
      role: 'user',
      content: `<omnikeyai_directive>\n${directive.instructions}\n</omnikeyai_directive>\n<context>\n${directive.context}\n</context>`,
    },
  ];
}

export function createMessagesParams(
  cmd: EnhanceCommand,
  input: string,
  prompt: string,
): AIMessage[] {
  if (cmd === 'task') {
    return [
      {
        role: 'system',
        content: [taskPromptSystemInstruction, TASK_OUTPUT_FORMAT_INSTRUCTION].join('\n'),
      },
      {
        role: 'user',
        content: `<user_configured_instructions>
# User-Configured Task Instructions
${prompt}
</user_configured_instructions>
<current_input>
# Current user input for this execution
${input}
</current_input>`,
      },
    ];
  }

  return [
    { role: 'system', content: [prompt, OUTPUT_FORMAT_INSTRUCTION].join('\n') },
    { role: 'user', content: input },
  ];
}

export async function runEnhancementModel(
  logger: Logger,
  text: string,
  cmd: EnhanceCommand,
  subscription: Subscription,
  onDelta?: (delta: string) => void,
): Promise<{ rawResponse: string; usage?: CompletionUsage; model: string } | OmniKeyError | null> {
  return withUsageContext({ subscriptionId: subscription.id, mode: usageModeForCommand(cmd) }, () =>
    runEnhancementModelInternal(logger, text, cmd, subscription, onDelta),
  );
}

async function runEnhancementModelInternal(
  logger: Logger,
  text: string,
  cmd: EnhanceCommand,
  subscription: Subscription,
  onDelta?: (delta: string) => void,
): Promise<{ rawResponse: string; usage?: CompletionUsage; model: string } | OmniKeyError | null> {
  const trimmed = text.trim();

  const prompt = await getPromptForCommand(logger, cmd, subscription);

  if (!prompt) {
    logger.error(`No system prompt found for command: ${cmd}`);
    return new OmniKeyError(
      `No system prompt found for command: ${cmd}`,
      404,
      'DEFAULT_TASK_INSTRUCTIONS_REQUIRED',
    );
  }

  const model = await getModelForCommand(cmd);
  const messages = createMessagesParams(cmd, trimmed, prompt);

  let rawResponse = '';

  // Smart-tier models (used by the custom-task command) include OpenAI's
  // GPT-5 family, which rejects any non-default `temperature`. Even on
  // providers where the smart model still accepts it (Gemini, Anthropic),
  // omitting `temperature` keeps the request shape uniform across providers
  // and lets each model use its own tuned default. The fast-tier models used
  // by `enhance` and `grammar` keep the previous 0.3 default.
  const completionOptions =
    cmd === 'task' || !modelSupportsTemperature(model) ? {} : { temperature: 0.3 };
  const result = await aiClient.streamComplete(model, messages, completionOptions, (delta) => {
    rawResponse += delta;
    if (onDelta) onDelta(delta);
  });

  return { rawResponse, usage: result.usage, model };
}

export async function enhanceText(
  logger: Logger,
  text: string,
  cmd: EnhanceCommand,
  subscription: Subscription,
): Promise<string | OmniKeyError> {
  const trimmed = text.trim();

  try {
    const result = await runEnhancementModel(logger, trimmed, cmd, subscription);

    if (!result || result instanceof OmniKeyError) {
      return result instanceof OmniKeyError ? result : new OmniKeyError('Unknown error', 500);
    }

    const { rawResponse } = result;

    const enhanced = rawResponse.trim();

    if (!enhanced) {
      logger.warn('LLM returned empty content; falling back to original text.');
      return trimmed;
    }

    logger.info(`LLM response received for command "${cmd}", length: ${enhanced.length}`);

    return parseImprovedTextResponse(logger, enhanced);
  } catch (err) {
    logger.error(
      `Error calling enhancement model: ${err instanceof Error ? err.message : String(err)}`,
    );
    if (err instanceof TaskTemplateLookupError) throw err;
    return trimmed;
  }
}

export async function runOmniKeyDirectiveModel(
  logger: Logger,
  directive: OmniKeyDirective,
  subscription: Subscription,
  onDelta?: (delta: string) => void,
): Promise<{ rawResponse: string; usage?: CompletionUsage; model: string } | null> {
  return withUsageContext({ subscriptionId: subscription.id, mode: 'custom-task' }, () =>
    runOmniKeyDirectiveModelInternal(logger, directive, subscription, onDelta),
  );
}

async function runOmniKeyDirectiveModelInternal(
  logger: Logger,
  directive: OmniKeyDirective,
  subscription: Subscription,
  onDelta?: (delta: string) => void,
): Promise<{ rawResponse: string; usage?: CompletionUsage; model: string } | null> {
  const model = await getModelForCommand('task');
  const messages = createOmniKeyDirectiveMessages(directive);

  let rawResponse = '';
  const result = await aiClient.streamComplete(model, messages, {}, (delta) => {
    rawResponse += delta;
    if (onDelta) onDelta(delta);
  });

  return { rawResponse, usage: result.usage, model };
}

async function handleOmniKeyDirectiveRequest(
  req: Request,
  res: Response<any, AuthLocals>,
  directive: OmniKeyDirective,
): Promise<void> {
  const { logger, subscription } = res.locals;
  const wantsStream = req.header('x-omnikey-stream') === 'true';

  if (wantsStream) {
    await streamOmniKeyDirectiveResponse(res, directive);
    return;
  }

  try {
    const result = await runOmniKeyDirectiveModel(logger, directive, subscription);
    if (!result) {
      res.status(500).json({ error: 'Unknown error' });
      return;
    }

    const enhanced = result.rawResponse.trim();

    if (!enhanced) {
      logger.warn('LLM returned empty content for @omnikeyai directive.');
      res.json({ result: '' });
      return;
    }

    logger.info(`LLM response received for @omnikeyai directive, length: ${enhanced.length}`);
    res.json({ result: parseImprovedTextResponse(logger, enhanced) });
  } catch (err) {
    logger.error(
      `Error calling OpenAI for @omnikeyai directive: ${err instanceof Error ? err.message : String(err)}`,
    );
    res.status(500).json({ error: 'Internal server error.' });
  }
}

async function streamOmniKeyDirectiveResponse(
  res: Response<any, AuthLocals>,
  directive: OmniKeyDirective,
): Promise<void> {
  const { logger, subscription } = res.locals;
  let headersSent = false;

  const ensureHeadersSent = () => {
    if (!headersSent) {
      res.setHeader('Content-Type', 'text/plain; charset=utf-8');
      res.setHeader('Cache-Control', 'no-cache');

      (res as any).flushHeaders?.();
      headersSent = true;
    }
  };

  try {
    await runOmniKeyDirectiveModel(logger, directive, subscription, (delta) => {
      if (!delta) return;
      ensureHeadersSent();
      res.write(delta);
    });

    if (!headersSent) ensureHeadersSent();
    res.end();
  } catch (err) {
    logger.error('Error streaming @omnikeyai directive response.', { error: err });
    try {
      if (!headersSent) {
        res.status(500).json({ error: 'Internal server error.' });
      } else {
        res.end();
      }
    } catch {
      // ignore secondary errors when ending stream
    }
  }
}

async function streamEnhanceResponse(
  res: Response<any, AuthLocals>,
  text: string,
  cmd: EnhanceCommand,
): Promise<void> {
  const { logger, subscription } = res.locals;
  const trimmed = text.trim();

  let headersSent = false;

  const ensureHeadersSent = () => {
    if (!headersSent) {
      res.setHeader('Content-Type', 'text/plain; charset=utf-8');
      res.setHeader('Cache-Control', 'no-cache');

      (res as any).flushHeaders?.();
      headersSent = true;
    }
  };

  try {
    const result = await runEnhancementModel(logger, trimmed, cmd, subscription, (delta) => {
      if (!delta) return;
      ensureHeadersSent();
      res.write(delta);
    });

    if (result instanceof OmniKeyError) {
      logger.error('Error during streaming enhancement model execution.', {
        error: result,
        command: cmd,
      });

      if (!headersSent) {
        res.status(result.statusCode ?? 500).json({ error: result.message, code: result.code });
      } else {
        try {
          res.end();
        } catch {
          // ignore secondary errors when ending stream
        }
      }
      return;
    }

    if (!result) {
      // Fall back to returning the original text once.
      ensureHeadersSent();
      res.write(trimmed);
      res.end();
      return;
    }

    if (!headersSent) {
      ensureHeadersSent();
    }

    res.end();
  } catch (err) {
    logger.error('Error streaming enhance response.', {
      error: err,
      command: cmd,
    });

    try {
      if (!headersSent) {
        res.status(500).json({ error: 'Internal server error.' });
      } else {
        res.end();
      }
    } catch {
      // ignore secondary errors when ending stream
    }
  }
}

function makeEnhanceHandler(cmd: EnhanceCommand) {
  return async (req: Request, res: Response<any, AuthLocals>) => {
    const { logger, subscription } = res.locals;
    try {
      const body = enhanceRequestSchema.parse(req.body);
      const wantsStream = req.header('x-omnikey-stream') === 'true';

      if (wantsStream) {
        await streamEnhanceResponse(res, body.text, cmd);
        return;
      }

      const result = await enhanceText(logger, body.text, cmd, subscription);

      if (result instanceof OmniKeyError) {
        logger.error('Error during enhanceText execution.', {
          error: result,
          command: cmd,
        });
        return res
          .status(result.statusCode ?? 500)
          .json({ error: result.message, code: result.code });
      }

      return res.json({ result });
    } catch (err) {
      logger.error('Error processing enhance request.', { error: err });
      res.status(500).json({ error: 'Internal server error.' });
    }
  };
}

export function createFeatureRouter(): express.Router {
  const router = express.Router();

  // Authentication and directive detection run consistently before every
  // keyboard-shortcut feature route.
  router.use(authMiddleware, omniKeyDirectiveMiddleware);

  router.post('/enhance', makeEnhanceHandler('enhance'));

  router.post('/grammar', makeEnhanceHandler('grammar'));

  router.post('/custom-task', makeEnhanceHandler('task'));

  return router;
}
