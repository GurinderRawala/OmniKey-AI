import { DataTypes, Model, Optional } from 'sequelize';
import cuid from 'cuid';
import { sequelize } from '../db';
import { Subscription } from './subscription';

export interface AgentSessionAttributes {
  id: string;
  subscriptionId: string;
  title: string;
  isPinned: boolean;
  platform?: string | null;
  historyJson: string;
  transcriptRevision?: string | null;
  turns: number;
  promptTokensUsed: number;
  completionTokensUsed: number;
  totalTokensUsed: number;
  lastPromptTokens: number;
  lastContextWindowSize?: number | null;
  pinnedGroupSnapshot?: string | null;
  groupName?: string | null;
  groupDescription?: string | null;
  groupDescriptionUpdatedAt?: Date | null;
  sessionSummary?: string | null;
  sessionMemory?: string | null;
  sessionMemoryHistoryLength: number;
  sessionMemoryUpdatedAt?: Date | null;
  // True when the user explicitly chose this session's group at the start of
  // the session. Locked sessions are never (re)classified and are never moved
  // between groups by the grouping cron — we only ever attach them to the
  // chosen group. See sessionGrouping and agentServer.getOrCreateSession.
  groupLocked?: boolean;
  // Snapshot of the task-instruction template that was default when this
  // session was first created. Persisted once at session-create time and
  // never changed thereafter so the UI can display the locked task
  // instructions bound to this session even when the subscription's default
  // template is later renamed, replaced, or cleared. Both are nullable when
  // the session was started with "No instruction" configured.
  taskInstructionId?: string | null;
  taskInstructionHeading?: string | null;
  lastActiveAt: Date;
  createdAt?: Date;
  updatedAt?: Date;
}

interface AgentSessionCreationAttributes extends Optional<
  AgentSessionAttributes,
  | 'id'
  | 'title'
  | 'isPinned'
  | 'platform'
  | 'historyJson'
  | 'transcriptRevision'
  | 'turns'
  | 'promptTokensUsed'
  | 'completionTokensUsed'
  | 'totalTokensUsed'
  | 'lastPromptTokens'
  | 'pinnedGroupSnapshot'
  | 'groupName'
  | 'groupDescription'
  | 'groupDescriptionUpdatedAt'
  | 'sessionSummary'
  | 'sessionMemory'
  | 'sessionMemoryHistoryLength'
  | 'sessionMemoryUpdatedAt'
  | 'groupLocked'
  | 'taskInstructionId'
  | 'taskInstructionHeading'
  | 'lastActiveAt'
  | 'createdAt'
  | 'updatedAt'
> {}

export class AgentSession
  extends Model<AgentSessionAttributes, AgentSessionCreationAttributes>
  implements AgentSessionAttributes
{
  public id!: string;
  public subscriptionId!: string;
  public title!: string;
  public isPinned!: boolean;
  public platform?: string | null;
  public historyJson!: string;
  public transcriptRevision?: string | null;
  public turns!: number;
  public promptTokensUsed!: number;
  public completionTokensUsed!: number;
  public totalTokensUsed!: number;
  public lastPromptTokens!: number;
  public lastContextWindowSize?: number | null;
  public pinnedGroupSnapshot?: string | null;
  public groupName?: string | null;
  public groupDescription?: string | null;
  public groupDescriptionUpdatedAt?: Date | null;
  public sessionSummary?: string | null;
  public sessionMemory?: string | null;
  public sessionMemoryHistoryLength!: number;
  public sessionMemoryUpdatedAt?: Date | null;
  public groupLocked?: boolean;
  public taskInstructionId?: string | null;
  public taskInstructionHeading?: string | null;
  public lastActiveAt!: Date;
  public readonly createdAt!: Date;
  public readonly updatedAt!: Date;
}

AgentSession.init(
  {
    id: {
      type: DataTypes.STRING,
      primaryKey: true,
      allowNull: false,
      defaultValue: () => cuid(),
    },
    subscriptionId: {
      type: DataTypes.STRING,
      allowNull: false,
      field: 'subscription_id',
      references: {
        model: Subscription,
        key: 'id',
      },
      onUpdate: 'CASCADE',
      onDelete: 'CASCADE',
    },
    title: {
      type: DataTypes.STRING,
      allowNull: false,
      defaultValue: 'New Session',
    },
    isPinned: {
      type: DataTypes.BOOLEAN,
      allowNull: false,
      defaultValue: false,
      field: 'is_pinned',
    },
    platform: {
      type: DataTypes.STRING,
      allowNull: true,
    },
    historyJson: {
      type: DataTypes.TEXT,
      allowNull: false,
      defaultValue: '[]',
      field: 'history_json',
    },
    transcriptRevision: {
      type: DataTypes.STRING(64),
      allowNull: true,
      field: 'transcript_revision',
    },
    turns: {
      type: DataTypes.INTEGER,
      allowNull: false,
      defaultValue: 0,
    },
    promptTokensUsed: {
      type: DataTypes.BIGINT,
      allowNull: false,
      defaultValue: 0,
      field: 'prompt_tokens_used',
    },
    completionTokensUsed: {
      type: DataTypes.BIGINT,
      allowNull: false,
      defaultValue: 0,
      field: 'completion_tokens_used',
    },
    totalTokensUsed: {
      type: DataTypes.BIGINT,
      allowNull: false,
      defaultValue: 0,
      field: 'total_tokens_used',
    },
    lastPromptTokens: {
      type: DataTypes.INTEGER,
      allowNull: false,
      defaultValue: 0,
      field: 'last_prompt_tokens',
    },
    lastContextWindowSize: {
      type: DataTypes.INTEGER,
      allowNull: true,
      field: 'last_context_window_size',
    },
    pinnedGroupSnapshot: { type: DataTypes.TEXT, allowNull: true, field: 'pinned_group_snapshot' },
    groupName: {
      type: DataTypes.STRING,
      allowNull: true,
      field: 'group_name',
    },
    groupDescription: {
      type: DataTypes.TEXT,
      allowNull: true,
      field: 'group_description',
    },
    groupDescriptionUpdatedAt: {
      type: DataTypes.DATE,
      allowNull: true,
      field: 'group_description_updated_at',
    },
    sessionSummary: {
      type: DataTypes.TEXT,
      allowNull: true,
      field: 'session_summary',
    },
    sessionMemory: {
      type: DataTypes.TEXT,
      allowNull: true,
      field: 'session_memory',
    },
    sessionMemoryHistoryLength: {
      type: DataTypes.INTEGER,
      allowNull: false,
      defaultValue: 0,
      field: 'session_memory_history_length',
    },
    sessionMemoryUpdatedAt: {
      type: DataTypes.DATE,
      allowNull: true,
      field: 'session_memory_updated_at',
    },
    groupLocked: {
      type: DataTypes.BOOLEAN,
      allowNull: false,
      defaultValue: false,
      field: 'group_locked',
    },
    taskInstructionId: {
      type: DataTypes.STRING,
      allowNull: true,
      field: 'task_instruction_id',
    },
    taskInstructionHeading: {
      type: DataTypes.STRING,
      allowNull: true,
      field: 'task_instruction_heading',
    },
    lastActiveAt: {
      type: DataTypes.DATE,
      allowNull: false,
      defaultValue: DataTypes.NOW,
      field: 'last_active_at',
    },
  },
  {
    sequelize,
    tableName: 'agent_sessions',
    indexes: [{ fields: ['subscription_id'] }],
  },
);
