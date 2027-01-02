import { describe, expect, it, vi } from 'vitest';
const update = vi.hoisted(() => vi.fn(async () => [1]));
vi.mock('../models/agentSession', () => ({ AgentSession: { update } }));
import { clearPinnedSessionGroups } from '../agent/clearPinnedSessionGroups';
describe('legacy pinned session repair', () => {
  it('idempotently removes membership only from pinned rows and preserves pin/title/order', async () => {
    await clearPinnedSessionGroups();
    await clearPinnedSessionGroups();
    expect(update).toHaveBeenCalledTimes(2);
    expect(update).toHaveBeenLastCalledWith(
      {
        groupName: null,
        groupDescription: null,
        groupDescriptionUpdatedAt: null,
        groupLocked: true,
      },
      { where: { isPinned: true } },
    );
  });
});
