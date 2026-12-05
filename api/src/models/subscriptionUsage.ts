import { DataTypes, Model, Optional } from 'sequelize';
import cuid from 'cuid';
import { sequelize } from '../db';
import { Subscription } from './subscription';

interface SubscriptionUsageAttributes {
  id: string;
  subscriptionId: string;
  model: string;
  provider: string;
  mode: string;
  sessionId?: string | null;
  promptTokens: number;
  completionTokens: number;
  totalTokens: number;
  usageAvailable: boolean;
  reasoningTokens: number;
  cachedPromptTokens: number;
  cacheWritePromptTokens: number;
  createdAt?: Date;
  updatedAt?: Date;
}

interface SubscriptionUsageCreationAttributes extends Optional<
  SubscriptionUsageAttributes,
  | 'id'
  | 'promptTokens'
  | 'completionTokens'
  | 'totalTokens'
  | 'usageAvailable'
  | 'reasoningTokens'
  | 'cachedPromptTokens'
  | 'cacheWritePromptTokens'
  | 'createdAt'
  | 'updatedAt'
  | 'provider'
  | 'mode'
  | 'sessionId'
> {}

export class SubscriptionUsage
  extends Model<SubscriptionUsageAttributes, SubscriptionUsageCreationAttributes>
  implements SubscriptionUsageAttributes
{
  public id!: string;
  public subscriptionId!: string;
  public model!: string;
  public provider!: string;
  public mode!: string;
  public sessionId?: string | null;
  public promptTokens!: number;
  public completionTokens!: number;
  public totalTokens!: number;
  public usageAvailable!: boolean;
  public reasoningTokens!: number;
  public cachedPromptTokens!: number;
  public cacheWritePromptTokens!: number;
  public readonly createdAt!: Date;
  public readonly updatedAt!: Date;
}

SubscriptionUsage.init(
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
    model: {
      type: DataTypes.STRING,
      allowNull: false,
    },
    provider: {
      type: DataTypes.STRING,
      allowNull: false,
      defaultValue: 'unknown',
    },
    mode: {
      type: DataTypes.STRING,
      allowNull: false,
      defaultValue: 'unknown',
    },
    sessionId: {
      type: DataTypes.STRING,
      allowNull: true,
      field: 'session_id',
    },
    promptTokens: {
      type: DataTypes.INTEGER,
      allowNull: false,
      defaultValue: 0,
      field: 'prompt_tokens',
    },
    completionTokens: {
      type: DataTypes.INTEGER,
      allowNull: false,
      defaultValue: 0,
      field: 'completion_tokens',
    },
    totalTokens: {
      type: DataTypes.INTEGER,
      allowNull: false,
      defaultValue: 0,
      field: 'total_tokens',
    },
    usageAvailable: {
      type: DataTypes.BOOLEAN,
      allowNull: false,
      defaultValue: true,
      field: 'usage_available',
    },
    reasoningTokens: {
      type: DataTypes.INTEGER,
      allowNull: false,
      defaultValue: 0,
      field: 'reasoning_tokens',
    },
    cachedPromptTokens: {
      type: DataTypes.INTEGER,
      allowNull: false,
      defaultValue: 0,
      field: 'cached_prompt_tokens',
    },
    cacheWritePromptTokens: {
      type: DataTypes.INTEGER,
      allowNull: false,
      defaultValue: 0,
      field: 'cache_write_prompt_tokens',
    },
  },
  {
    sequelize,
    tableName: 'subscription_usages',
    modelName: 'SubscriptionUsage',
  },
);

// Optionally set up an association for convenience.
Subscription.hasMany(SubscriptionUsage, {
  foreignKey: 'subscriptionId',
  sourceKey: 'id',
  as: 'usages',
});

SubscriptionUsage.belongsTo(Subscription, {
  foreignKey: 'subscriptionId',
  targetKey: 'id',
  as: 'subscription',
});
