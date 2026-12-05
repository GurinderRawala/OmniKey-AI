import type { Logger } from 'winston';
import { randomUUID } from 'node:crypto';
import { mkdir, rename, unlink, readdir, readFile, open } from 'node:fs/promises';
import { homedir } from 'node:os';
import { join } from 'node:path';
import { Transaction } from 'sequelize';
import { config } from './config';
import { sequelize } from './db';
import { Subscription } from './models/subscription';
import { SubscriptionUsage } from './models/subscriptionUsage';
import { AgentSession } from './models/agentSession';
import { getAgentSettings } from './agentSettingsStore';

export type TokenUsagePayload = {
  event_id?: string;
  provider?: string;
  reasoning_tokens?: number;
  prompt_tokens?: number;
  completion_tokens?: number;
  total_tokens?: number;
  cached_tokens?: number;
  cache_write_tokens?: number;
};

export type UsageMode =
  | 'agent'
  | 'scheduled-agent'
  | 'enhance'
  | 'grammar'
  | 'custom-task'
  | 'memory'
  | 'grouping'
  | 'classification'
  | 'authentication'
  | 'image';

export interface UsageEvent {
  id: string;
  subscriptionId: string;
  sessionId?: string;
  model: string;
  provider: string;
  mode: UsageMode;
  usage?: TokenUsagePayload;
  createdAt: string;
}

// Local durable retry journal, never telemetry. No prompts, keys, or tool output.
const journalDirectory = () =>
  process.env.OMNIKEY_USAGE_OUTBOX_DIR || join(homedir(), '.omnikey', 'usage-outbox');
const inFlight = new Map<string, Promise<void>>();
let sqliteQueue: Promise<unknown> = Promise.resolve();
let retryTimer: ReturnType<typeof setInterval> | undefined;
let replaying = false;
export function startUsageReplay(log: Logger): void {
  if (retryTimer) return;
  retryTimer = setInterval(() => {
    if (replaying) return;
    replaying = true;
    void replayUsageEvents(log)
      .catch((error) => log.error('Usage replay unavailable', { error }))
      .finally(() => {
        replaying = false;
      });
  }, 30_000);
  retryTimer.unref();
}

export async function persistUsageEvent(event: UsageEvent): Promise<void> {
  const write = async () => {
    await sequelize.transaction({ type: Transaction.TYPES.IMMEDIATE }, async (transaction) => {
      // The primary key is the durable provider-attempt identity. A row and both
      // counters commit together, so a journal replay is a no-op after commit.
      const existing = await SubscriptionUsage.findByPk(event.id, { transaction });
      if (existing) return;
      // Lock any live parent row. Deleted helper sessions have no remaining
      // counter to update, but must not prevent subscription-ledger recovery.
      if (event.sessionId) {
        const session = await AgentSession.findOne({
          where: { id: event.sessionId },
          transaction,
          ...(sequelize.getDialect() === 'postgres' ? { lock: transaction.LOCK.UPDATE } : {}),
        });
        if (session && session.subscriptionId !== event.subscriptionId)
          throw new Error('Usage session belongs to another subscription');
      }
      const u = event.usage;
      const total = u?.total_tokens ?? (u?.prompt_tokens ?? 0) + (u?.completion_tokens ?? 0);
      await SubscriptionUsage.create(
        {
          id: event.id,
          subscriptionId: event.subscriptionId,
          sessionId: event.sessionId ?? null,
          model: event.model,
          provider: event.provider,
          mode: event.mode,
          promptTokens: u?.prompt_tokens ?? 0,
          completionTokens: u?.completion_tokens ?? 0,
          totalTokens: total,
          reasoningTokens: u?.reasoning_tokens ?? 0,
          cachedPromptTokens: u?.cached_tokens ?? 0,
          cacheWritePromptTokens: u?.cache_write_tokens ?? 0,
          usageAvailable: u !== undefined,
          createdAt: new Date(event.createdAt),
        },
        { transaction },
      );
      if (!u) return; // Unavailable is not a confirmed zero-token response.
      await Subscription.increment('totalTokensUsed', {
        by: total,
        where: { id: event.subscriptionId },
        transaction,
      });
      if (event.sessionId) {
        await AgentSession.increment(
          {
            promptTokensUsed: u.prompt_tokens ?? 0,
            completionTokensUsed: u.completion_tokens ?? 0,
            totalTokensUsed: total,
          },
          { where: { id: event.sessionId, subscriptionId: event.subscriptionId }, transaction },
        );
      }
    });
  };
  // SQLite uses one connection for in-memory DBs and one writer per file. Postgres
  // uses the unique primary key to arbitrate concurrent duplicate deliveries.
  if (sequelize.getDialect() === 'sqlite') {
    const pending = sqliteQueue.then(write, write);
    sqliteQueue = pending.catch(() => undefined);
    return pending;
  }
  try {
    await write();
  } catch (error) {
    // A concurrent transaction may have won the unique-key race. Only accept a
    // duplicate after its complete transaction is visible; all other errors retry.
    if (
      (error as Error).name !== 'SequelizeUniqueConstraintError' ||
      !(await SubscriptionUsage.findByPk(event.id))
    )
      throw error;
  }
}

export async function deliverUsageEvent(log: Logger, event: UsageEvent): Promise<void> {
  const pending = inFlight.get(event.id);
  if (pending) return pending;
  if (!/^[a-zA-Z0-9_-]{1,128}$/.test(event.id)) throw new Error('Invalid usage event identity');
  const delivery = (async () => {
    const dir = journalDirectory();
    await mkdir(dir, { recursive: true, mode: 0o700 });
    const path = join(dir, `${event.id}.json`);
    const temporary = `${path}.${randomUUID()}.tmp`;
    const handle = await open(temporary, 'wx', 0o600);
    try {
      await handle.writeFile(JSON.stringify(event));
      await handle.sync();
    } finally {
      await handle.close();
    }
    await rename(temporary, path);
    // fsync the containing directory on Unix so the rename survives a crash.
    if (process.platform !== 'win32') {
      const directory = await open(dir, 'r');
      try {
        await directory.sync();
      } finally {
        await directory.close();
      }
    }
    try {
      await persistUsageEvent(event);
      await unlink(path).catch((error) => {
        if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
      });
    } catch (error) {
      log.error('Usage event remains in durable retry journal', { eventId: event.id, error });
      // The durable journal owns recovery; do not turn accounting failure into
      // an SDK retry of an already-billable provider request.
    }
  })();
  inFlight.set(event.id, delivery);
  try {
    await delivery;
  } catch (error) {
    log.error('Usage journal write failed; provider outcome preserved', {
      eventId: event.id,
      error,
    });
    // Journal storage itself failed. Try the atomic ledger directly before
    // reporting unrecoverable accounting loss; never retry the provider call.
    try {
      await persistUsageEvent(event);
    } catch (databaseError) {
      log.error('Usage event could not be persisted', { eventId: event.id, error: databaseError });
    }
  } finally {
    inFlight.delete(event.id);
  }
}

export async function replayUsageEvents(log: Logger): Promise<void> {
  if (!(await getAgentSettings()).usageRecordingEnabled) return;
  const dir = journalDirectory();
  let files: string[];
  try {
    files = await readdir(dir);
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code === 'ENOENT') return;
    throw error;
  }
  for (const file of files.filter((name) => name.endsWith('.json'))) {
    const path = join(dir, file);
    try {
      const event = JSON.parse(await readFile(path, 'utf8')) as UsageEvent;
      if (file !== `${event.id}.json`) throw new Error('Invalid usage journal identity');
      await persistUsageEvent(event);
      await unlink(path).catch((error) => {
        if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
      });
    } catch (error) {
      log.error('Usage journal replay failed; event retained', { file, error });
    }
  }
}

export async function recordTokenUsage(
  log: Logger,
  subscription: Subscription,
  usage: TokenUsagePayload | undefined,
  model: string,
  mode: UsageMode,
  sessionId?: string,
): Promise<void> {
  // Centrally metered calls carry an identity; legacy callbacks must not record
  // them a second time. Unscoped callers retain their existing explicit API.
  if (usage?.event_id || !subscription.id) return;
  if (!(await getAgentSettings()).usageRecordingEnabled) return;
  await deliverUsageEvent(log, {
    id: randomUUID(),
    subscriptionId: subscription.id,
    sessionId,
    model,
    provider: usage?.provider ?? config.aiProvider,
    mode,
    usage,
    createdAt: new Date().toISOString(),
  });
}
