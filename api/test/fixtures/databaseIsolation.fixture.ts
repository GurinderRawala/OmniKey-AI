import { afterAll, expect, it } from 'vitest';
import { config } from '../../src/config';
import { sequelize } from '../../src/db';
import { AgentSession } from '../../src/models/agentSession';
import '../../src/models/subscription';

afterAll(() => sequelize.close());

it('runs destructive schema setup only in the worker database', async () => {
  expect(config.isSelfHosted).toBe(true);
  expect(config.databaseUrl).toBe('');
  expect(config.aiApiKey).toBe('sk-test-dummy');
  expect(process.env.OMNIKEY_DOTENV_SENTINEL).toBeUndefined();
  expect(process.env.OMNIKEY_LOCAL_CONFIG_SENTINEL).toBeUndefined();
  expect(config.sqlitePath).not.toBe(process.env.OMNIKEY_ISOLATION_SENTINEL);
  await sequelize.sync({ force: true });
  expect(await AgentSession.count()).toBe(0);
  await sequelize.sync({ force: true });
});
