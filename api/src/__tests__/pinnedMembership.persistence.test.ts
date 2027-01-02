import { afterAll, describe, expect, it } from 'vitest';
import { sequelize } from '../db';
import { AgentSession } from '../models/agentSession';
import { Subscription } from '../models/subscription';
import { clearPinnedSessionGroups } from '../agent/clearPinnedSessionGroups';
afterAll(() => sequelize.close());
describe('pinned membership SQLite persistence', () => {
  it('repairs legacy pins durably without modifying unrelated session data', async () => {
    await Subscription.sync({ force: true });
    await Subscription.create({
      id: 'owner',
      licenseKey: 'test-only',
      email: 'test@example.invalid',
    });
    await AgentSession.sync({ force: true });
    const common = { subscriptionId: 'owner', historyJson: '[]', platform: 'windows', turns: 2 };
    await AgentSession.create({
      ...common,
      id: 'legacy-pin',
      title: 'Keep title',
      isPinned: true,
      groupName: 'Old group',
      groupDescription: 'Old description',
      groupLocked: false,
    });
    await AgentSession.create({
      ...common,
      id: 'normal',
      title: 'Normal',
      isPinned: false,
      groupName: 'Project',
      groupLocked: false,
    });
    await clearPinnedSessionGroups();
    await clearPinnedSessionGroups();
    const reloaded = await AgentSession.findByPk('legacy-pin');
    expect(reloaded).toMatchObject({
      title: 'Keep title',
      isPinned: true,
      groupName: null,
      groupDescription: null,
      groupDescriptionUpdatedAt: null,
      groupLocked: true,
    });
    expect((await AgentSession.findByPk('normal'))?.groupName).toBe('Project');
    await reloaded!.update({ isPinned: false });
    expect(await AgentSession.findByPk('legacy-pin')).toMatchObject({
      isPinned: false,
      groupName: null,
      groupLocked: true,
    });
    const [count] = await AgentSession.update(
      { groupName: 'Racing group' },
      { where: { id: 'legacy-pin', isPinned: false, groupLocked: false } },
    );
    expect(count).toBe(0);
  });
});
