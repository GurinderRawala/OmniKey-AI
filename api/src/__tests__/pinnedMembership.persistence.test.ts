import { afterAll, describe, expect, it } from 'vitest';
import { sequelize, runSQLiteMigrations } from '../db';
import { AgentSession } from '../models/agentSession';
import { Subscription } from '../models/subscription';
import { updateSessionMetadata } from '../agent/sessionPinning';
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
    await updateSessionMetadata('legacy-pin', 'owner', { isPinned: false });
    expect(await AgentSession.findByPk('legacy-pin')).toMatchObject({
      isPinned: false,
      groupName: 'Old group',
      groupDescription: 'Old description',
      groupLocked: false,
      pinnedGroupSnapshot: null,
    });
  });
  it.each(['before-read', 'between-read-and-write'])(
    'pin wins classification %s',
    async (order) => {
      const id = `pin-race-${order}`;
      await AgentSession.create({
        id,
        subscriptionId: 'owner',
        title: 'Race',
        historyJson: '[]',
        isPinned: false,
        groupName: null,
        groupLocked: false,
      });
      const classify = () =>
        AgentSession.update(
          {
            groupName: 'Racing project',
            groupDescription: 'Description',
            groupDescriptionUpdatedAt: new Date(),
          },
          { where: { id, subscriptionId: 'owner', isPinned: false, groupLocked: false } },
        );
      if (order === 'before-read') await classify();
      const loaded = (await AgentSession.findByPk(id))!;
      if (order === 'between-read-and-write') await classify();
      const updates = {
        isPinned: true,
        groupName: null,
        groupDescription: null,
        groupDescriptionUpdatedAt: null,
        groupLocked: true,
      };
      await loaded.update(updates, { fields: Object.keys(updates) as (keyof typeof updates)[] });
      expect(await AgentSession.findByPk(id)).toMatchObject(updates);
    },
  );
  it('negative control: an unqualified instance update omits stale-null group clears', async () => {
    const id = 'pin-race-negative-control';
    await AgentSession.create({
      id,
      subscriptionId: 'owner',
      title: 'Race',
      historyJson: '[]',
      isPinned: false,
      groupName: null,
      groupLocked: false,
    });
    const loaded = (await AgentSession.findByPk(id))!;
    await AgentSession.update({ groupName: 'Racing project' }, { where: { id } });
    await loaded.update({ isPinned: true, groupName: null, groupLocked: true });
    expect((await AgentSession.findByPk(id))!.groupName).toBe('Racing project');
  });
  it.each([false, true])(
    'pin/reload/repeated-pin/unpin restores group and lock=%s',
    async (locked) => {
      const id = `restore-${locked}`;
      const stamp = new Date('2026-12-01T00:00:00Z');
      await AgentSession.create({
        id,
        subscriptionId: 'owner',
        title: 'Restore',
        groupName: 'Saved group',
        groupDescription: 'Saved description',
        groupDescriptionUpdatedAt: stamp,
        groupLocked: locked,
      });
      await updateSessionMetadata(id, 'owner', { isPinned: true });
      const pinned = await AgentSession.findByPk(id);
      expect(pinned).toMatchObject({
        isPinned: true,
        groupName: null,
        groupDescription: null,
        groupLocked: true,
      });
      const snapshot = pinned!.pinnedGroupSnapshot;
      await updateSessionMetadata(id, 'owner', { isPinned: true });
      await clearPinnedSessionGroups();
      expect((await AgentSession.findByPk(id))!.pinnedGroupSnapshot).toBe(snapshot);
      expect(await updateSessionMetadata(id, 'other-owner', { isPinned: false })).toBeNull();
      await updateSessionMetadata(id, 'owner', { isPinned: false, title: 'Still preserved' });
      expect(await AgentSession.findByPk(id)).toMatchObject({
        isPinned: false,
        title: 'Still preserved',
        groupName: 'Saved group',
        groupDescription: 'Saved description',
        groupDescriptionUpdatedAt: stamp,
        groupLocked: locked,
        pinnedGroupSnapshot: null,
      });
      await updateSessionMetadata(id, 'owner', { isPinned: false });
      expect((await AgentSession.findByPk(id))!.groupName).toBe('Saved group');
    },
  );
  it('ungrouped pins restore unlocked empty state while irrecoverable old pins remain explicit', async () => {
    await AgentSession.create({
      id: 'empty-pin',
      subscriptionId: 'owner',
      title: 'Empty',
      groupLocked: false,
    });
    await updateSessionMetadata('empty-pin', 'owner', { isPinned: true });
    await updateSessionMetadata('empty-pin', 'owner', { isPinned: false });
    expect(await AgentSession.findByPk('empty-pin')).toMatchObject({
      isPinned: false,
      groupName: null,
      groupLocked: false,
    });
    await AgentSession.create({
      id: 'lost-pin',
      subscriptionId: 'owner',
      title: 'Lost',
      isPinned: true,
      groupLocked: true,
    });
    await updateSessionMetadata('lost-pin', 'owner', { isPinned: false });
    expect(await AgentSession.findByPk('lost-pin')).toMatchObject({
      isPinned: false,
      groupName: null,
      groupLocked: true,
    });
  });
  it('rolls back corrupt snapshots without losing the pin', async () => {
    await AgentSession.create({
      id: 'corrupt',
      subscriptionId: 'owner',
      title: 'Corrupt',
      isPinned: true,
      groupLocked: true,
      pinnedGroupSnapshot: 'not-json',
    });
    await expect(updateSessionMetadata('corrupt', 'owner', { isPinned: false })).rejects.toThrow();
    expect(await AgentSession.findByPk('corrupt')).toMatchObject({
      isPinned: true,
      pinnedGroupSnapshot: 'not-json',
    });
  });
  it('serializes concurrent repeated pins without overwriting the original membership', async () => {
    await AgentSession.create({
      id: 'concurrent',
      subscriptionId: 'owner',
      title: 'Concurrent',
      groupName: 'Saved',
      groupLocked: true,
    });
    await Promise.all([
      updateSessionMetadata('concurrent', 'owner', { isPinned: true }),
      updateSessionMetadata('concurrent', 'owner', { isPinned: true }),
    ]);
    await updateSessionMetadata('concurrent', 'owner', { isPinned: false });
    expect(await AgentSession.findByPk('concurrent')).toMatchObject({
      isPinned: false,
      groupName: 'Saved',
      groupLocked: true,
    });
  });
  it('adds snapshot column idempotently on an existing SQLite table without changing rows', async () => {
    await sequelize.getQueryInterface().removeColumn('agent_sessions', 'pinned_group_snapshot');
    for (const table of [
      'subscription_task_templates',
      'subscription_usages',
      'agent_settings',
      'agent_transcript_messages',
    ])
      await sequelize.query(`CREATE TABLE IF NOT EXISTS ${table} (id TEXT PRIMARY KEY)`);
    const log = { info: () => {}, error: () => {}, warn: () => {} } as any;
    await runSQLiteMigrations(log);
    await runSQLiteMigrations(log);
    const columns = await sequelize.getQueryInterface().describeTable('agent_sessions');
    expect(columns.pinned_group_snapshot).toBeDefined();
    expect(await AgentSession.findByPk('normal')).toMatchObject({
      title: 'Normal',
      groupName: 'Project',
      pinnedGroupSnapshot: null,
    });
  });
});
