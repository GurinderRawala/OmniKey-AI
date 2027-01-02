import { AgentSession, type AgentSessionAttributes } from '../models/agentSession';
import { sequelize } from '../db';
import { withTranscriptTransaction } from '../sqliteReliability';

export class InvalidPinnedSnapshotError extends Error {
  constructor() {
    super('Saved pinned membership is invalid; no session state was changed.');
  }
}

// Pinning removes sidebar membership. Only expose the saved display name to the composer.
export function pinnedProjectName(session: AgentSession): string | null {
  if (!session.isPinned || !session.pinnedGroupSnapshot) return null;
  try {
    return pinMembershipChanges(session, false).groupName ?? null;
  } catch (error) {
    if (error instanceof InvalidPinnedSnapshotError) return null;
    throw error;
  }
}

type Metadata = { title?: string; isPinned?: boolean };
export function pinMembershipChanges(
  session: AgentSession,
  pinned: boolean,
): Partial<AgentSessionAttributes> {
  if (pinned) {
    // Repeated pins must never overwrite the original snapshot with cleared fields.
    const snapshot =
      session.isPinned && session.pinnedGroupSnapshot != null
        ? session.pinnedGroupSnapshot
        : JSON.stringify({
            groupName: session.groupName ?? null,
            groupDescription: session.groupDescription ?? null,
            groupDescriptionUpdatedAt: session.groupDescriptionUpdatedAt ?? null,
            groupLocked: session.groupLocked ?? false,
          });
    return {
      isPinned: true,
      pinnedGroupSnapshot: snapshot,
      groupName: null,
      groupDescription: null,
      groupDescriptionUpdatedAt: null,
      groupLocked: true,
    };
  }
  if (!session.isPinned) return { isPinned: false };
  // Old releases erased memberships. Do not guess a group or auto-classify them.
  if (session.pinnedGroupSnapshot == null) return { isPinned: false, pinnedGroupSnapshot: null };
  let saved;
  try {
    saved = JSON.parse(session.pinnedGroupSnapshot);
  } catch {
    throw new InvalidPinnedSnapshotError();
  }
  if (
    !saved ||
    typeof saved !== 'object' ||
    Array.isArray(saved) ||
    !(saved.groupName === null || typeof saved.groupName === 'string') ||
    !(saved.groupDescription === null || typeof saved.groupDescription === 'string') ||
    typeof saved.groupLocked !== 'boolean' ||
    !(
      saved.groupDescriptionUpdatedAt === null ||
      (typeof saved.groupDescriptionUpdatedAt === 'string' &&
        Number.isFinite(Date.parse(saved.groupDescriptionUpdatedAt)))
    )
  )
    throw new InvalidPinnedSnapshotError();
  return {
    isPinned: false,
    pinnedGroupSnapshot: null,
    groupName: saved.groupName,
    groupDescription: saved.groupDescription,
    groupDescriptionUpdatedAt:
      saved.groupDescriptionUpdatedAt === null ? null : new Date(saved.groupDescriptionUpdatedAt),
    groupLocked: saved.groupLocked,
  };
}

export async function updateSessionMetadata(
  sessionId: string,
  subscriptionId: string,
  metadata: Metadata,
): Promise<AgentSession | null> {
  // SQLite takes its writer lock before reading; Postgres locks this owned row.
  // This serializes pin/unpin and classification without stale snapshot capture.
  return withTranscriptTransaction(sequelize, async (transaction) => {
    const session = await AgentSession.findOne({
      where: { id: sessionId, subscriptionId },
      transaction,
      lock: transaction.LOCK.UPDATE,
    });
    if (!session) return null;
    const updates: Partial<AgentSessionAttributes> = { ...metadata };
    if (metadata.isPinned !== undefined)
      Object.assign(updates, pinMembershipChanges(session, metadata.isPinned));
    await session.update(updates, {
      fields: Object.keys(updates) as (keyof AgentSessionAttributes)[],
      transaction,
    });
    return session;
  });
}
