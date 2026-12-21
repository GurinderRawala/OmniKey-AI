import { afterAll, expect, it } from 'vitest';
import winston from 'winston';
import { sequelize, runSQLiteMigrations } from '../db';
import { Subscription } from '../models/subscription';
import { SubscriptionTaskTemplate } from '../models/subscriptionTaskTemplate';
import '../models/agentSettings';
import '../models/agentSession';
import '../models/agentTranscriptMessage';
import '../models/subscriptionUsage';
import '../models/scheduledJob';
import '../models/mcpServer';
import {
  resetDefaultSelfHostedSeedStateForTests,
  seedDefaultSelfHostedAgentAssetsForSubscription,
} from '../agent/defaultSelfHostedSeeds';

afterAll(async () => {
  await sequelize.close();
});

it('upgrades SQLite twice without replacing a customized default or duplicating shipped templates', async () => {
  const logger = winston.createLogger({ silent: true });
  await sequelize.sync({ force: true });
  const { id } = await Subscription.create({
    licenseKey: 'test',
    email: 'templates@example.com',
    totalTokensUsed: 0,
  });
  const personal = await SubscriptionTaskTemplate.create({
    id: `default-coding-agent-${id}`,
    subscriptionId: id,
    heading: 'Coding Agent',
    instructions: 'My own version',
    isDefault: true,
  });
  await sequelize.query('ALTER TABLE subscription_task_templates DROP COLUMN is_built_in');

  for (let boot = 0; boot < 2; boot++) {
    await runSQLiteMigrations(logger);
    resetDefaultSelfHostedSeedStateForTests();
    await seedDefaultSelfHostedAgentAssetsForSubscription(id, logger);
    const rows = await SubscriptionTaskTemplate.findAll({ where: { subscriptionId: id } });
    expect(rows).toHaveLength(3);
    expect(rows.filter((row) => row.isDefault).map((row) => row.id)).toEqual([personal.id]);
    expect(rows.find((row) => row.id === personal.id)).toMatchObject({
      instructions: 'My own version',
      isBuiltIn: false,
    });
    expect(
      rows
        .filter((row) => row.isBuiltIn)
        .map((row) => row.heading)
        .sort(),
    ).toEqual(['Coding Agent', 'Multi-Agent']);
  }
});
