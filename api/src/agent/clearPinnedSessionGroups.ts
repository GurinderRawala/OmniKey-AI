import { AgentSession } from '../models/agentSession';
import { sequelize } from '../db';
import { withTranscriptTransaction } from '../sqliteReliability';
import { pinMembershipChanges } from './sessionPinning';

// Repair legacy grouped pins without losing their recoverable prior membership.
export async function clearPinnedSessionGroups(): Promise<void> {
  await withTranscriptTransaction(sequelize, async (transaction) => {
    const sessions = await AgentSession.findAll({
      where: { isPinned: true },
      transaction,
      lock: transaction.LOCK.UPDATE,
    });
    for (const session of sessions) {
      if (
        !session.groupName &&
        !session.groupDescription &&
        !session.groupDescriptionUpdatedAt &&
        session.groupLocked
      )
        continue;
      const updates = pinMembershipChanges(session, true);
      await session.update(updates, {
        fields: Object.keys(updates) as (keyof typeof updates)[],
        transaction,
      });
    }
  });
}
