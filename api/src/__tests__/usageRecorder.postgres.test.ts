import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest';
import { randomUUID } from 'node:crypto';
import { Sequelize } from 'sequelize';
vi.mock('../db', () => {
  const socket = process.env.SKILLS_TEST_PG_SOCKET;
  const url = process.env.SKILLS_TEST_PG_URL;
  const schema = `usage_test_${process.pid}_${Date.now()}`;
  const hooks = {
    afterConnect: async (connection: unknown) => {
      await (connection as { query: (s: string) => Promise<unknown> }).query(
        `SET search_path TO "${schema}"`,
      );
    },
  };
  const sequelize = socket
    ? new Sequelize('postgres', process.env.USER ?? 'postgres', '', {
        dialect: 'postgres',
        host: socket,
        port: 55439,
        logging: false,
        hooks,
      })
    : url
      ? new Sequelize(url, { logging: false, hooks })
      : new Sequelize({ dialect: 'sqlite', storage: ':memory:', logging: false });
  return { sequelize, usageTestSchema: schema };
});
vi.mock('../agentSettingsStore', () => ({
  getAgentSettings: async () => ({ usageRecordingEnabled: true }),
}));
import { sequelize } from '../db';
import { Subscription } from '../models/subscription';
import { AgentSession } from '../models/agentSession';
import { SubscriptionUsage } from '../models/subscriptionUsage';
import { persistUsageEvent, type UsageEvent } from '../usageRecorder';
const enabled = !!(process.env.SKILLS_TEST_PG_SOCKET || process.env.SKILLS_TEST_PG_URL);
describe.skipIf(!enabled)('usage PostgreSQL transactions (disposable target only)', () => {
  let schema: string;
  beforeAll(async () => {
    schema = ((await import('../db')) as unknown as { usageTestSchema: string }).usageTestSchema;
    await sequelize.createSchema(schema, {});
    await sequelize.sync();
  });
  afterAll(async () => {
    await sequelize.dropSchema(schema, {});
    await sequelize.close();
  });
  it('handles duplicate identities and distinct concurrent increments atomically', async () => {
    const subscription = await Subscription.create({
      licenseKey: randomUUID(),
      email: 'pg@example.com',
      totalTokensUsed: 0,
    });
    const session = await AgentSession.create({ subscriptionId: subscription.id });
    const event: UsageEvent = {
      id: randomUUID(),
      subscriptionId: subscription.id,
      sessionId: session.id,
      model: 'test',
      provider: 'openai',
      mode: 'agent',
      createdAt: new Date().toISOString(),
      usage: { prompt_tokens: 100, completion_tokens: 20, total_tokens: 120 },
    };
    await Promise.all(Array.from({ length: 8 }, () => persistUsageEvent(event)));
    await Promise.all(
      Array.from({ length: 8 }, () => persistUsageEvent({ ...event, id: randomUUID() })),
    );
    expect(await SubscriptionUsage.count()).toBe(9);
    expect(Number((await subscription.reload()).totalTokensUsed)).toBe(1080);
    expect(Number((await session.reload()).totalTokensUsed)).toBe(1080);
    const fail = vi
      .spyOn(AgentSession, 'increment')
      .mockRejectedValueOnce(new Error('partial write'));
    await expect(persistUsageEvent({ ...event, id: randomUUID() })).rejects.toThrow(
      'partial write',
    );
    fail.mockRestore();
    expect(await SubscriptionUsage.count()).toBe(9);
    expect(Number((await subscription.reload()).totalTokensUsed)).toBe(1080);
  });
});
