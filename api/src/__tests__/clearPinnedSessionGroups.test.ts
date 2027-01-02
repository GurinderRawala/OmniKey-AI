import { describe, expect, it, vi } from 'vitest';
const mocks = vi.hoisted(() => ({ findAll: vi.fn(), update: vi.fn() }));
vi.mock('../db', () => ({ sequelize: {} }));
vi.mock('../sqliteReliability', () => ({
  withTranscriptTransaction: (_db: unknown, work: any) => work({ LOCK: { UPDATE: 'UPDATE' } }),
}));
vi.mock('../models/agentSession', () => ({ AgentSession: { findAll: mocks.findAll } }));
import { clearPinnedSessionGroups } from '../agent/clearPinnedSessionGroups';
describe('legacy pinned session repair', () => {
  it('preserves a recoverable snapshot and is idempotent', async () => {
    const row = {
      isPinned: true,
      groupName: 'Project',
      groupDescription: 'Original',
      groupLocked: false,
      pinnedGroupSnapshot: null as string | null,
      update: mocks.update,
    };
    mocks.update.mockImplementation(async (updates) => Object.assign(row, updates));
    mocks.findAll.mockResolvedValue([row]);
    await clearPinnedSessionGroups();
    await clearPinnedSessionGroups();
    expect(mocks.update).toHaveBeenCalledTimes(1);
    expect(JSON.parse(row.pinnedGroupSnapshot!)).toMatchObject({
      groupName: 'Project',
      groupLocked: false,
    });
    expect(row).toMatchObject({ isPinned: true, groupName: null, groupLocked: true });
  });
});
