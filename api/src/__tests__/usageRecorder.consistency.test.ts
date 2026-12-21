import { afterAll, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { mkdtemp, readdir, rm, writeFile } from 'node:fs/promises';
import { homedir } from 'node:os';
import { join } from 'node:path';
import { randomUUID } from 'node:crypto';
import winston from 'winston';
const settings = vi.hoisted(() => ({ enabled: true }));
vi.mock('../agentSettingsStore', () => ({
  getAgentSettings: async () => ({ usageRecordingEnabled: settings.enabled }),
}));
import { sequelize, runSQLiteMigrations } from '../db';
import { Subscription } from '../models/subscription';
import { AgentSession } from '../models/agentSession';
import { SubscriptionUsage } from '../models/subscriptionUsage';
import '../models/agentSettings';
import '../models/subscriptionTaskTemplate';
import '../models/scheduledJob';
import '../models/mcpServer';
import '../models/agentTranscriptMessage';
import {
  deliverUsageEvent,
  persistUsageEvent,
  replayUsageEvents,
  recordTokenUsage,
  type UsageEvent,
} from '../usageRecorder';
const log = winston.createLogger({ silent: true });
let directory: string;
let subscription: Subscription;
let session: AgentSession;
const event = (overrides: Partial<UsageEvent> = {}): UsageEvent => ({
  id: randomUUID(),
  subscriptionId: subscription.id,
  sessionId: session.id,
  model: 'test',
  provider: 'gemini',
  mode: 'agent',
  createdAt: new Date().toISOString(),
  usage: {
    prompt_tokens: 100,
    completion_tokens: 70,
    reasoning_tokens: 50,
    total_tokens: 170,
    cached_tokens: 60,
  },
  ...overrides,
});
beforeAll(async () => {
  directory = await mkdtemp(join(process.env.OMNIKEY_TEST_ROOT!, 'usage-'));
  process.env.OMNIKEY_USAGE_OUTBOX_DIR = directory;
});
beforeEach(async () => {
  vi.restoreAllMocks();
  settings.enabled = true;
  await sequelize.sync({ force: true });
  subscription = await Subscription.create({
    licenseKey: randomUUID(),
    email: 'usage@example.com',
    totalTokensUsed: 0,
  });
  session = await AgentSession.create({ subscriptionId: subscription.id });
});
afterAll(async () => {
  await sequelize.close();
  await rm(directory, { recursive: true, force: true });
  delete process.env.OMNIKEY_USAGE_OUTBOX_DIR;
});

describe('transactional usage events', () => {
  it('rejects the real journal path before any test delivery or replay', async () => {
    const persist = vi.spyOn(SubscriptionUsage, 'findByPk');
    process.env.OMNIKEY_USAGE_OUTBOX_DIR = join(homedir(), '.omnikey', 'usage-outbox');
    try {
      await expect(deliverUsageEvent(log, event())).rejects.toThrow('Unsafe test usage journal');
      await expect(replayUsageEvents(log)).rejects.toThrow('Unsafe test usage journal');
      expect(persist).not.toHaveBeenCalled();
    } finally {
      process.env.OMNIKEY_USAGE_OUTBOX_DIR = directory;
    }
  });

  it('retains malformed records while continuing to deliver valid events', async () => {
    const malformed = join(directory, 'broken.json');
    const pending = event();
    await writeFile(malformed, '{invalid JSON');
    await writeFile(join(directory, `${pending.id}.json`), JSON.stringify(pending));
    try {
      await replayUsageEvents(log);
      await replayUsageEvents(log);
      expect(await SubscriptionUsage.count()).toBe(1);
      expect((await subscription.reload()).totalTokensUsed).toBe(170);
      expect(await readdir(directory)).toContain('broken.json');
      expect(await readdir(directory)).not.toContain(`${pending.id}.json`);
    } finally {
      await rm(malformed);
    }
  });

  it('backs off failed replay without losing events or logging SQL, then recovers exactly once', async () => {
    const pending = event();
    await writeFile(join(directory, `${pending.id}.json`), JSON.stringify(pending));
    const now = vi.spyOn(Date, 'now').mockReturnValue(1_000_000);
    const failure = vi
      .spyOn(SubscriptionUsage, 'findByPk')
      .mockRejectedValue(new Error('SQL with private bind values'));
    const errors = vi.spyOn(log, 'error');
    await replayUsageEvents(log);
    await replayUsageEvents(log);
    expect(failure).toHaveBeenCalledTimes(1);
    expect(errors).toHaveBeenCalledTimes(1);
    expect(JSON.stringify(errors.mock.calls)).not.toContain('private bind values');
    expect(await readdir(directory)).toContain(`${pending.id}.json`);
    now.mockReturnValue(1_060_000);
    await replayUsageEvents(log);
    expect(failure).toHaveBeenCalledTimes(2);
    failure.mockRestore();
    now.mockReturnValue(1_180_000);
    await replayUsageEvents(log);
    await replayUsageEvents(log);
    expect(await SubscriptionUsage.count()).toBe(1);
    expect((await subscription.reload()).totalTokensUsed).toBe(170);
    expect(await readdir(directory)).not.toContain(`${pending.id}.json`);
  });

  it('upgrades legacy usage columns without changing existing rows', async () => {
    const old = event();
    await persistUsageEvent(old);
    await sequelize.query('ALTER TABLE subscription_usages DROP COLUMN reasoning_tokens');
    await sequelize.query('ALTER TABLE subscription_usages DROP COLUMN usage_available');
    await runSQLiteMigrations(log);
    expect(await SubscriptionUsage.findByPk(old.id)).toMatchObject({
      totalTokens: 170,
      reasoningTokens: 0,
      usageAvailable: true,
    });
    expect((await subscription.reload()).totalTokensUsed).toBe(170);
  });
  it('records duplicate and concurrent deliveries once, including both counters', async () => {
    const first = event();
    await Promise.all(Array.from({ length: 12 }, () => persistUsageEvent(first)));
    const second = event();
    await Promise.all([persistUsageEvent(second), persistUsageEvent(event())]);
    expect(await SubscriptionUsage.count()).toBe(3);
    expect((await subscription.reload()).totalTokensUsed).toBe(510);
    expect(await session.reload()).toMatchObject({
      promptTokensUsed: 300,
      completionTokensUsed: 210,
      totalTokensUsed: 510,
    });
    expect(await SubscriptionUsage.findByPk(first.id)).toMatchObject({
      reasoningTokens: 50,
      cachedPromptTokens: 60,
      usageAvailable: true,
    });
  });
  it('rolls back rows and subscription increments if a session increment fails, then replays durably', async () => {
    const first = event();
    const original = AgentSession.increment.bind(AgentSession);
    vi.spyOn(AgentSession, 'increment').mockRejectedValueOnce(
      new Error('injected session write failure'),
    );
    await deliverUsageEvent(log, first);
    expect(await SubscriptionUsage.count()).toBe(0);
    expect((await subscription.reload()).totalTokensUsed).toBe(0);
    expect((await session.reload()).totalTokensUsed).toBe(0);
    expect(await readdir(directory)).toContain(`${first.id}.json`);
    vi.mocked(AgentSession.increment).mockImplementation(original);
    await replayUsageEvents(log);
    await persistUsageEvent(first);
    expect(await SubscriptionUsage.count()).toBe(1);
    expect((await subscription.reload()).totalTokensUsed).toBe(170);
    expect((await session.reload()).totalTokensUsed).toBe(170);
    expect(await readdir(directory)).not.toContain(`${first.id}.json`);
  });
  it('rolls back the usage row when the subscription update fails', async () => {
    vi.spyOn(Subscription, 'increment').mockRejectedValueOnce(
      new Error('injected subscription failure'),
    );
    await expect(persistUsageEvent(event())).rejects.toThrow('injected subscription failure');
    expect(await SubscriptionUsage.count()).toBe(0);
    expect((await session.reload()).totalTokensUsed).toBe(0);
  });
  it('replays subscription usage after an ephemeral helper session is deleted', async () => {
    const pending = event({ mode: 'grouping' });
    await session.destroy();
    await persistUsageEvent(pending);
    await persistUsageEvent(pending);
    expect(await SubscriptionUsage.count()).toBe(1);
    expect((await subscription.reload()).totalTokensUsed).toBe(170);
  });
  it('pauses durable replay while recording is disabled', async () => {
    const pending = event();
    await writeFile(join(directory, `${pending.id}.json`), JSON.stringify(pending));
    settings.enabled = false;
    await replayUsageEvents(log);
    expect(await SubscriptionUsage.count()).toBe(0);
    expect(await readdir(directory)).toContain(`${pending.id}.json`);
    settings.enabled = true;
    await replayUsageEvents(log);
    expect(await SubscriptionUsage.count()).toBe(1);
  });

  it('preserves provider success and falls back to the atomic ledger when journal storage fails', async () => {
    const invalid = join(directory, 'not-a-directory');
    await writeFile(invalid, 'file');
    process.env.OMNIKEY_USAGE_OUTBOX_DIR = invalid;
    try {
      await expect(deliverUsageEvent(log, event())).resolves.toBeUndefined();
      expect(await SubscriptionUsage.count()).toBe(1);
    } finally {
      process.env.OMNIKEY_USAGE_OUTBOX_DIR = directory;
      await rm(invalid);
    }
  });

  it('rejects cross-owner session attribution without touching either counter', async () => {
    const foreign = await Subscription.create({
      licenseKey: randomUUID(),
      email: 'foreign@example.com',
      totalTokensUsed: 0,
    });
    await expect(persistUsageEvent(event({ subscriptionId: foreign.id }))).rejects.toThrow(
      'another subscription',
    );
    expect(await SubscriptionUsage.count()).toBe(0);
    expect((await subscription.reload()).totalTokensUsed).toBe(0);
    expect((await foreign.reload()).totalTokensUsed).toBe(0);
  });
  it('distinguishes unavailable usage from a confirmed zero and skips legacy delivery of metered usage', async () => {
    await persistUsageEvent(event({ usage: undefined }));
    await persistUsageEvent(
      event({ usage: { prompt_tokens: 0, completion_tokens: 0, total_tokens: 0 } }),
    );
    await recordTokenUsage(
      log,
      subscription,
      { event_id: 'already-metered', total_tokens: 170 },
      'test',
      'agent',
      session.id,
    );
    expect(await SubscriptionUsage.count({ where: { usageAvailable: false } })).toBe(1);
    expect(await SubscriptionUsage.count({ where: { usageAvailable: true } })).toBe(1);
    expect((await subscription.reload()).totalTokensUsed).toBe(0);
  });
});
