import { AgentSession } from '../models/agentSession';

// Idempotent startup repair: pinning explicitly removes membership, including legacy pins.
export async function clearPinnedSessionGroups(): Promise<void> {
  await AgentSession.update(
    { groupName: null, groupDescription: null, groupDescriptionUpdatedAt: null, groupLocked: true },
    { where: { isPinned: true } },
  );
}
