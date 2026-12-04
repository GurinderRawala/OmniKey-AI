import express from 'express';
import zod from 'zod';
import fs from 'fs';
import path from 'path';
import os from 'os';
import { spawn } from 'child_process';
import { authMiddleware } from './authMiddleware';
import { config } from './config';
import { logger } from './logger';
import { getLocalConfigPath } from './localConfigFile';
import {
  agentModelOptionsForProvider,
  getAgentSettings,
  modelFieldForProvider,
  selectedAgentModelForProvider,
  updateAgentSettings,
  writeLocalConfigFile,
} from './agentSettingsStore';

/**
 * Settings endpoint for managing AI provider API keys stored in
 * `~/.omnikey/config.json`. Provider credentials and endpoint options are
 * config-file backed and require a daemon restart; selected agent models are
 * DB-backed through `agent_settings` and take effect on the next turn.
 */

export type AIProviderType = 'openai' | 'anthropic' | 'gemini' | 'nemotron';

const providerEnum = zod.enum(['openai', 'anthropic', 'gemini', 'nemotron']);

const putSchema = zod.object({
  apiKey: zod.string().min(1).max(4096),
  baseUrl: zod
    .string()
    .max(1000)
    .url({ message: 'baseUrl must be a valid URL.' })
    .nullable()
    .optional(),
  responsesApiEnabled: zod.boolean().optional(),
});

/** Mapping from provider → env var that holds its API key. */
const PROVIDER_ENV_KEY: Record<AIProviderType, string> = {
  openai: 'OPENAI_API_KEY',
  anthropic: 'ANTHROPIC_API_KEY',
  gemini: 'GEMINI_API_KEY',
  nemotron: 'OPEN_MODEL_API_KEY',
};

/** Legacy aliases that should be cleared whenever the canonical env is rewritten. */
const PROVIDER_LEGACY_ALIASES: Partial<Record<AIProviderType, string[]>> = {
  nemotron: ['NEMOTRON_API_KEY', 'NVIDIA_API_KEY'],
};

const OPEN_MODEL_BASE_URL_KEYS = ['OPEN_MODEL_BASE_URL', 'NEMOTRON_BASE_URL'] as const;
const OPEN_MODEL_RESPONSES_API_KEYS = [
  'OPEN_MODEL_RESPONSES_API_ENABLED',
  'NEMOTRON_RESPONSES_API_ENABLED',
] as const;

function readConfigFile(): Record<string, any> {
  const configPath = getLocalConfigPath();
  try {
    if (fs.existsSync(configPath)) {
      const raw = fs.readFileSync(configPath, 'utf-8');
      const parsed = JSON.parse(raw);
      if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
        return parsed;
      }
    }
  } catch (err) {
    logger.warn('Could not read ~/.omnikey/config.json — treating as empty.', {
      error: err,
      configPath,
    });
  }
  return {};
}

/** Mask an API key so a small prefix/suffix is visible (e.g. `sk-…AB12`). */
function maskApiKey(key: string | undefined | null): string {
  if (!key) return '';
  if (key.length <= 8) return '••••••••';
  return `${key.slice(0, 3)}••••••••${key.slice(-4)}`;
}

/** Reads any provider key (canonical or legacy alias) out of the config object. */
function readProviderKey(cfg: Record<string, any>, provider: AIProviderType): string | undefined {
  const canonical = cfg[PROVIDER_ENV_KEY[provider]];
  if (canonical && typeof canonical === 'string' && canonical.length > 0) return canonical;
  for (const alias of PROVIDER_LEGACY_ALIASES[provider] ?? []) {
    const v = cfg[alias];
    if (v && typeof v === 'string' && v.length > 0) return v;
  }
  return undefined;
}

function readFirstString(cfg: Record<string, any>, keys: readonly string[]): string | null {
  for (const key of keys) {
    const value = cfg[key];
    if (typeof value === 'string' && value.trim()) return value.trim();
  }
  return null;
}

function readBooleanConfig(value: unknown, defaultValue: boolean): boolean {
  if (value === undefined || value === null) return defaultValue;
  if (typeof value === 'boolean') return value;
  const normalized = String(value).trim().toLowerCase();
  return normalized === 'true' || normalized === '1';
}

function readOpenModelResponsesApiEnabled(cfg: Record<string, any>): boolean {
  for (const key of OPEN_MODEL_RESPONSES_API_KEYS) {
    if (cfg[key] !== undefined && cfg[key] !== null) {
      return readBooleanConfig(cfg[key], config.nemotronResponsesApiEnabled);
    }
  }
  return config.nemotronResponsesApiEnabled;
}

function describeProvider(
  provider: AIProviderType,
  cfg: Record<string, any>,
  settings: Awaited<ReturnType<typeof getAgentSettings>>,
) {
  const key = readProviderKey(cfg, provider);
  const modelOptions = agentModelOptionsForProvider(provider);
  return {
    provider,
    isConfigured: Boolean(key),
    apiKeyMasked: maskApiKey(key),
    baseUrl: provider === 'nemotron' ? readFirstString(cfg, OPEN_MODEL_BASE_URL_KEYS) : null,
    responsesApiEnabled: provider === 'nemotron' ? readOpenModelResponsesApiEnabled(cfg) : null,
    supportsResponsesApiToggle: provider === 'nemotron',
    model: selectedAgentModelForProvider(settings, provider),
    modelOptions,
    supportsModelSelection: modelOptions.length > 0,
    supportsCustomModel: true,
  };
}

function readActiveProvider(cfg: Record<string, any>): AIProviderType {
  const raw = cfg.AI_PROVIDER;
  if (raw === 'open_model' || raw === 'open-model' || raw === 'openmodel') {
    return 'nemotron';
  }
  if (raw === 'openai' || raw === 'anthropic' || raw === 'gemini' || raw === 'nemotron') {
    return raw;
  }
  // Fall back to the provider currently bound to the running process (config.ts
  // already auto-detects from the first configured key in env).
  return config.aiProvider;
}

/**
 * Triggers a daemon restart by spawning a detached `omnikey restart-daemon`
 * process. Using spawn with detached:true + unref() instead of a shell script
 * avoids PATH lookup failures when the daemon runs under launchd/NSSM (which
 * provide a minimal environment). We resolve the CLI path relative to
 * __dirname so it works regardless of PATH.
 *
 * The API server lives in cli/backend-dist/ and the omnikey CLI lives in
 * cli/dist/, so path.resolve(__dirname, '../dist/index.js') is always valid.
 */
function scheduleDaemonRestart(reason: string): void {
  if (
    process.platform === 'win32' &&
    process.env.OMNIKEY_CONFIG_PATH &&
    process.env.TERMINAL_PLATFORM === 'windows'
  ) {
    // NSSM already supervises this process. Reinstalling the running service
    // from its own child can terminate that child before it restarts anything.
    setTimeout(() => process.emit('SIGTERM'), 500);
    return;
  }

  setTimeout(() => {
    const port = config.port;
    const logFile = path.join(process.env.HOME || os.homedir(), '.omnikey', 'restart-daemon.log');
    const omnikeyCli = path.resolve(__dirname, '../dist/index.js');

    logger.info(`Spawning detached \`omnikey restart-daemon --port ${port}\` (${reason})`);

    try {
      fs.mkdirSync(path.dirname(logFile), { recursive: true });
      const out = fs.openSync(logFile, 'a');
      const child = spawn(
        process.execPath,
        [omnikeyCli, 'restart-daemon', '--port', String(port)],
        { detached: true, stdio: ['ignore', out, out] },
      );
      child.unref();
      fs.closeSync(out);
    } catch (err) {
      logger.error('Failed to spawn restart-daemon process.', { error: err });
    }
  }, 500);
}

export function aiProviderRouter(): express.Router {
  const router = express.Router();

  /** GET /api/providers — list which providers have a key in config.json. */
  router.get('/', authMiddleware, async (_req, res) => {
    const { logger: reqLogger } = res.locals;
    try {
      const [cfg, settings] = await Promise.all([readConfigFile(), getAgentSettings()]);
      const providers: AIProviderType[] = ['openai', 'anthropic', 'gemini', 'nemotron'];
      const active = readActiveProvider(cfg);
      res.json({
        providers: providers.map((p) => describeProvider(p, cfg, settings)),
        activeProvider: active,
        activeModel: selectedAgentModelForProvider(settings, active),
        modelOptions: agentModelOptionsForProvider(active),
        supportsCustomModel: true,
        // The in-process provider may differ from cfg.AI_PROVIDER if the user
        // changed config.json out of band — surface both so the UI can warn.
        runtimeProvider: config.aiProvider,
      });
    } catch (err) {
      reqLogger.error('Error reading provider config.', { error: err });
      res.status(500).json({ error: 'Failed to read provider config.' });
    }
  });

  /** PUT /api/providers/:provider — store/update API key for that provider. */
  router.put('/:provider', authMiddleware, async (req, res) => {
    const { logger: reqLogger } = res.locals;
    const providerParam = providerEnum.safeParse(req.params.provider);
    if (!providerParam.success) {
      return res.status(400).json({ error: 'Unknown provider.' });
    }
    const provider = providerParam.data;

    try {
      const parsed = putSchema.parse(req.body);
      const cfg = readConfigFile();

      // Always clear legacy aliases so the canonical env wins on next boot.
      for (const alias of PROVIDER_LEGACY_ALIASES[provider] ?? []) {
        delete cfg[alias];
      }
      cfg[PROVIDER_ENV_KEY[provider]] = parsed.apiKey;

      if (provider === 'nemotron') {
        if (parsed.baseUrl) {
          cfg.OPEN_MODEL_BASE_URL = parsed.baseUrl;
          delete cfg.NEMOTRON_BASE_URL;
        } else if (parsed.baseUrl === null) {
          for (const key of OPEN_MODEL_BASE_URL_KEYS) delete cfg[key];
        }
        if (parsed.responsesApiEnabled !== undefined) {
          cfg.OPEN_MODEL_RESPONSES_API_ENABLED = String(parsed.responsesApiEnabled);
          delete cfg.NEMOTRON_RESPONSES_API_ENABLED;
        }
      }

      writeLocalConfigFile(cfg);

      // If the user updated the currently-active provider's key, the running
      // process is now using a stale key — schedule a restart so it picks
      // the new one up. We only restart when AI_PROVIDER is *explicitly*
      // pinned in config.json, because the auto-detected fallback may differ
      // from what the user is configuring and we don't want to bounce the
      // server on first-time key save.
      const explicitActive = typeof cfg.AI_PROVIDER === 'string' ? readActiveProvider(cfg) : null;
      let restartScheduled = false;
      if (explicitActive === provider) {
        scheduleDaemonRestart(`updated active provider key (${provider})`);
        restartScheduled = true;
      }

      res.json({
        ...describeProvider(provider, cfg, await getAgentSettings()),
        restartScheduled,
      });
    } catch (err: any) {
      if (err instanceof zod.ZodError) {
        return res.status(400).json({ error: 'Invalid provider data.' });
      }
      reqLogger.error('Error storing provider key.');
      res.status(500).json({ error: 'Failed to store provider key.' });
    }
  });

  /** DELETE /api/providers/:provider — remove the saved key. */
  router.delete('/:provider', authMiddleware, async (req, res) => {
    const { logger: reqLogger } = res.locals;
    const providerParam = providerEnum.safeParse(req.params.provider);
    if (!providerParam.success) {
      return res.status(400).json({ error: 'Unknown provider.' });
    }
    const provider = providerParam.data;

    try {
      const cfg = readConfigFile();
      const active = readActiveProvider(cfg);
      if (active === provider) {
        return res.status(409).json({
          error:
            'Cannot remove the active provider. Activate a different provider first, then remove this one.',
        });
      }

      delete cfg[PROVIDER_ENV_KEY[provider]];
      for (const alias of PROVIDER_LEGACY_ALIASES[provider] ?? []) {
        delete cfg[alias];
      }
      if (provider === 'nemotron') {
        for (const key of OPEN_MODEL_BASE_URL_KEYS) delete cfg[key];
        for (const key of OPEN_MODEL_RESPONSES_API_KEYS) delete cfg[key];
      }
      writeLocalConfigFile(cfg);

      res.status(204).send();
    } catch (err) {
      reqLogger.error('Error removing provider key.', { error: err });
      res.status(500).json({ error: 'Failed to remove provider key.' });
    }
  });

  /** PATCH /api/providers/:provider/model — update the agent model for a provider. */
  router.patch('/:provider/model', authMiddleware, async (req, res) => {
    const { logger: reqLogger } = res.locals;
    const providerParam = providerEnum.safeParse(req.params.provider);
    if (!providerParam.success) {
      return res.status(400).json({ error: 'Unknown provider.' });
    }
    const provider = providerParam.data;

    const model = req.body?.model;
    if (!model || typeof model !== 'string' || model.trim().length === 0 || model.length > 200) {
      return res.status(400).json({ error: 'Invalid model name.' });
    }
    const normalizedModel = model.trim();
    if (/[\u0000-\u001f\u007f\s]/.test(normalizedModel)) {
      return res.status(400).json({
        error: 'Model names cannot contain whitespace or control characters.',
        modelOptions: agentModelOptionsForProvider(provider),
        supportsCustomModel: true,
      });
    }

    try {
      const cfg = readConfigFile();
      const field = modelFieldForProvider(provider);
      const settings = await updateAgentSettings({ [field]: normalizedModel });

      res.json({
        ...describeProvider(provider, cfg, settings),
        activeModel: selectedAgentModelForProvider(settings, readActiveProvider(cfg)),
        restartScheduled: false,
        message: 'Model updated.',
      });
    } catch (err) {
      reqLogger.error('Error updating provider model.', { error: err });
      res.status(500).json({ error: 'Failed to update model.' });
    }
  });

  /** POST /api/providers/:provider/activate — switch AI_PROVIDER + restart. */
  router.post('/:provider/activate', authMiddleware, async (req, res) => {
    const { logger: reqLogger } = res.locals;
    const providerParam = providerEnum.safeParse(req.params.provider);
    if (!providerParam.success) {
      return res.status(400).json({ error: 'Unknown provider.' });
    }
    const provider = providerParam.data;

    try {
      const cfg = readConfigFile();
      const key = readProviderKey(cfg, provider);
      if (!key) {
        return res.status(400).json({
          error: `No API key saved for provider "${provider}". Save a key first, then activate.`,
        });
      }

      cfg.AI_PROVIDER = provider;
      writeLocalConfigFile(cfg);

      res.json({
        provider,
        activeProvider: provider,
        restartScheduled: true,
        message: 'Provider activated. Server will restart shortly to apply the change.',
      });

      scheduleDaemonRestart(`activated provider ${provider}`);
    } catch (err) {
      reqLogger.error('Error activating provider.', { error: err });
      res.status(500).json({ error: 'Failed to activate provider.' });
    }
  });

  return router;
}
