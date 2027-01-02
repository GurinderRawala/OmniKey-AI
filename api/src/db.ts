import { Sequelize } from 'sequelize';
import { config } from './config';
import { assertTestDatabase } from './testSafety';
import { Logger } from 'winston';
import { configureSQLiteReliability, enableSQLiteWAL } from './sqliteReliability';

// Check before constructing Sequelize, even when a test mocks config.
assertTestDatabase(config);

let sequelize!: Sequelize;
if (config.isSelfHosted) {
  // Use SQLite for self-hosted users
  const dbPath = config.sqlitePath || 'omnikey-selfhosted.sqlite';
  sequelize = new Sequelize({
    dialect: 'sqlite',
    storage: dbPath,
    logging: config.dbLogging ? console.log : false,
  });
} else if (config.blockSaas) {
  sequelize = new Sequelize({
    dialect: 'sqlite',
    storage: ':memory:',
    logging: false,
  });
} else if (config.databaseUrl) {
  // Use Postgres for cloud/hosted
  sequelize = new Sequelize(config.databaseUrl, {
    dialect: 'postgres',
    logging: config.dbLogging ? console.log : false,
  });
}

if (sequelize) configureSQLiteReliability(sequelize);
export { sequelize };

// ---------------------------------------------------------------------------
// SQLite column migrations
//
// SQLite supports ALTER TABLE … ADD COLUMN safely — it never recreates the
// table, so existing rows are preserved and simply receive the column's
// DEFAULT value. Add every column that was introduced after the initial
// table creation here. The helper checks PRAGMA table_info first so running
// this on a fresh DB (where sync() already created every column) is a no-op.
// ---------------------------------------------------------------------------

interface ColumnMigration {
  table: string;
  column: string;
  definition: string; // SQL fragment after the column name, e.g. "INTEGER NOT NULL DEFAULT 0"
}

const COLUMN_MIGRATIONS: ColumnMigration[] = [
  { table: 'agent_sessions', column: 'pinned_group_snapshot', definition: 'TEXT' },
  {
    table: 'subscription_task_templates',
    column: 'is_built_in',
    definition: 'BOOLEAN NOT NULL DEFAULT 0',
  },
  {
    table: 'subscription_usages',
    column: 'usage_available',
    definition: 'BOOLEAN NOT NULL DEFAULT 1',
  },
  {
    table: 'subscription_usages',
    column: 'reasoning_tokens',
    definition: 'INTEGER NOT NULL DEFAULT 0',
  },
  // DB-backed runtime/Agent Access settings. Older self-hosted databases may
  // have an agent_settings table created before some or all of these fields.
  {
    table: 'agent_settings',
    column: 'terminal_access',
    definition: "VARCHAR(255) NOT NULL DEFAULT 'full'",
  },
  {
    table: 'agent_settings',
    column: 'web_search_enabled',
    definition: 'TINYINT(1) NOT NULL DEFAULT 1',
  },
  {
    table: 'agent_settings',
    column: 'usage_recording_enabled',
    definition: 'TINYINT(1) NOT NULL DEFAULT 1',
  },
  {
    table: 'agent_settings',
    column: 'browser_access_enabled',
    definition: 'TINYINT(1) NOT NULL DEFAULT 0',
  },
  { table: 'agent_settings', column: 'openai_model', definition: 'VARCHAR(255)' },
  { table: 'agent_settings', column: 'anthropic_model', definition: 'VARCHAR(255)' },
  { table: 'agent_settings', column: 'gemini_model', definition: 'VARCHAR(255)' },
  { table: 'agent_settings', column: 'nemotron_model', definition: 'VARCHAR(255)' },
  { table: 'agent_settings', column: 'grammar_enhancement_model', definition: 'VARCHAR(255)' },
  { table: 'agent_settings', column: 'grammar_enhancement_provider', definition: 'VARCHAR(32)' },
  { table: 'agent_settings', column: 'browser_access_method', definition: 'VARCHAR(32)' },
  { table: 'agent_settings', column: 'browser_debug_port', definition: 'INTEGER' },
  { table: 'agent_settings', column: 'browser_debug_browser_name', definition: 'VARCHAR(255)' },
  { table: 'agent_settings', column: 'browser_debug_executable', definition: 'VARCHAR(2000)' },
  { table: 'agent_settings', column: 'browser_debug_user_data_dir', definition: 'VARCHAR(2000)' },
  { table: 'agent_settings', column: 'browser_javascript_event_browsers', definition: 'JSON' },
  // Session diff view toggle. Existing rows keep the historical behavior (on).
  {
    table: 'agent_settings',
    column: 'diff_view_enabled',
    definition: 'TINYINT(1) NOT NULL DEFAULT 1',
  },
  // Added: context-window tracking (prompt token count of last API call)
  {
    table: 'agent_sessions',
    column: 'last_prompt_tokens',
    definition: 'INTEGER NOT NULL DEFAULT 0',
  },
  {
    table: 'agent_sessions',
    column: 'transcript_revision',
    definition: 'VARCHAR(64)',
  },
  {
    table: 'agent_transcript_messages',
    column: 'source_revision',
    definition: 'VARCHAR(64)',
  },
  // Added: project grouping
  {
    table: 'agent_sessions',
    column: 'is_pinned',
    definition: 'TINYINT(1) NOT NULL DEFAULT 0',
  },
  { table: 'agent_sessions', column: 'group_name', definition: 'VARCHAR(255)' },
  { table: 'agent_sessions', column: 'group_description', definition: 'TEXT' },
  // Added: tracks when the cron last rewrote a group's description, so the
  // <project_context> block can surface staleness to the agent.
  {
    table: 'agent_sessions',
    column: 'group_description_updated_at',
    definition: 'DATETIME',
  },
  // Added: per-session summary used to assemble <project_context> at runtime.
  // The 1-2 sentence summary describes what the user worked on in THIS
  // session; the agent server prepends the most recent N (currently 5)
  // summaries from the same group as recent-activity context. This replaces
  // the previous behaviour where the group's single rolling description got
  // rewritten by every new session's LLM enrichment, wiping out accumulated
  // context from older sessions.
  { table: 'agent_sessions', column: 'session_summary', definition: 'TEXT' },
  // Added: active-session memory used by the agent hot path to avoid replaying
  // old raw history on every model call. history_json remains the full transcript
  // for UI/audit; these fields describe the compact prefix sent back to the model.
  { table: 'agent_sessions', column: 'session_memory', definition: 'TEXT' },
  { table: 'agent_sessions', column: 'last_context_window_size', definition: 'INTEGER' },
  {
    table: 'agent_sessions',
    column: 'session_memory_history_length',
    definition: 'INTEGER NOT NULL DEFAULT 0',
  },
  {
    table: 'agent_sessions',
    column: 'session_memory_updated_at',
    definition: 'DATETIME',
  },
  // Added: locks a session to a user-chosen group so it is never
  // (re)classified or moved between groups by the grouping cron.
  {
    table: 'agent_sessions',
    column: 'group_locked',
    definition: 'TINYINT(1) NOT NULL DEFAULT 0',
  },
  // Added: snapshots the task-instruction template (id + heading) that was
  // the subscription's default at the moment the session was created. Both
  // stay null when the user had no default template configured. These
  // columns are the source of truth for the "locked task instruction" chip
  // in the desktop clients — the label must not change if the user later
  // renames or replaces their default template in a different chat.
  {
    table: 'agent_sessions',
    column: 'task_instruction_id',
    definition: 'VARCHAR(255)',
  },
  {
    table: 'agent_sessions',
    column: 'task_instruction_heading',
    definition: 'VARCHAR(255)',
  },
  // Added: detailed usage dashboard metadata.
  {
    table: 'subscription_usages',
    column: 'provider',
    definition: "VARCHAR(255) NOT NULL DEFAULT 'unknown'",
  },
  {
    table: 'subscription_usages',
    column: 'mode',
    definition: "VARCHAR(255) NOT NULL DEFAULT 'unknown'",
  },
  {
    table: 'subscription_usages',
    column: 'session_id',
    definition: 'VARCHAR(255)',
  },
  {
    table: 'subscription_usages',
    column: 'cached_prompt_tokens',
    definition: 'INTEGER NOT NULL DEFAULT 0',
  },
  {
    table: 'subscription_usages',
    column: 'cache_write_prompt_tokens',
    definition: 'INTEGER NOT NULL DEFAULT 0',
  },
];

export async function runSQLiteMigrations(logger: Logger): Promise<void> {
  const addedAgentSettingsColumns = new Set<string>();
  const transaction = await sequelize.transaction();
  try {
    for (const { table, column, definition } of COLUMN_MIGRATIONS) {
      const rows = (
        await sequelize.query(`PRAGMA table_info(${table})`, { transaction })
      )[0] as Array<{
        name: string;
      }>;
      const exists = rows.some((r) => r.name === column);
      if (!exists) {
        await sequelize.query(`ALTER TABLE ${table} ADD COLUMN ${column} ${definition}`, {
          transaction,
        });
        if (table === 'agent_settings') addedAgentSettingsColumns.add(column);
        logger.info(`SQLite migration: added column ${table}.${column}`);
      }
    }

    // ADD COLUMN applies the SQL default to every pre-existing row. Replace
    // those mechanical defaults with the user's legacy config/env values in
    // the same transaction that introduces the DB-backed fields.
    if (addedAgentSettingsColumns.has('terminal_access')) {
      await sequelize.query('UPDATE agent_settings SET terminal_access = ? WHERE id = ?', {
        replacements: [config.terminalAccess, 'default'],
        transaction,
      });
    }
    if (addedAgentSettingsColumns.has('web_search_enabled')) {
      await sequelize.query('UPDATE agent_settings SET web_search_enabled = ? WHERE id = ?', {
        replacements: [config.webSearchEnabled ? 1 : 0, 'default'],
        transaction,
      });
    }
    if (addedAgentSettingsColumns.has('usage_recording_enabled')) {
      await sequelize.query('UPDATE agent_settings SET usage_recording_enabled = ? WHERE id = ?', {
        replacements: [config.usageRecordingEnabled ? 1 : 0, 'default'],
        transaction,
      });
    }
    if (addedAgentSettingsColumns.has('browser_access_enabled')) {
      const enabled = config.browserAccessEnabled || Boolean(config.browserDebugExecutable);
      await sequelize.query('UPDATE agent_settings SET browser_access_enabled = ? WHERE id = ?', {
        replacements: [enabled ? 1 : 0, 'default'],
        transaction,
      });
    }
    if (addedAgentSettingsColumns.has('browser_access_method') && config.browserDebugExecutable) {
      await sequelize.query(
        `UPDATE agent_settings SET browser_access_method = 'debug-profile' WHERE id = ?`,
        { replacements: ['default'], transaction },
      );
    }
    const legacyBrowserColumns: Array<[string, unknown]> = [
      ['browser_debug_port', config.browserDebugPort],
      ['browser_debug_browser_name', config.browserDebugBrowserName],
      ['browser_debug_executable', config.browserDebugExecutable],
      ['browser_debug_user_data_dir', config.browserDebugUserDataDir],
    ];
    for (const [column, value] of legacyBrowserColumns) {
      if (addedAgentSettingsColumns.has(column) && value !== undefined) {
        await sequelize.query(`UPDATE agent_settings SET ${column} = ? WHERE id = ?`, {
          replacements: [value, 'default'],
          transaction,
        });
      }
    }
    await transaction.commit();
  } catch (error) {
    await transaction.rollback();
    throw error;
  }

  // mcp_servers was originally created with UNIQUE on both subscription_id and
  // name as column-level constraints (SQLite auto-indexes). These can't be
  // dropped with DROP INDEX — the only fix is to recreate the table with the
  // correct schema (composite unique on subscription_id+name only).
  await migrateMcpServersTableIfNeeded(logger);
}

async function migrateMcpServersTableIfNeeded(logger: Logger): Promise<void> {
  // Check if the old schema is still in place by inspecting the CREATE TABLE sql.
  const rows = (
    await sequelize.query(`SELECT sql FROM sqlite_master WHERE type='table' AND name='mcp_servers'`)
  )[0] as Array<{ sql: string }>;

  if (!rows.length) return; // table doesn't exist yet — sync() will create it correctly

  const createSql = rows[0].sql;
  // Old schema has UNIQUE on subscription_id at the column level.
  // New schema only has the composite index mcp_servers_subscription_id_name.
  const needsMigration = /`subscription_id`[^,]*UNIQUE/i.test(createSql);
  if (!needsMigration) return;

  logger.info('SQLite migration: recreating mcp_servers table to remove stale UNIQUE constraints');

  await sequelize.query('PRAGMA foreign_keys = OFF');
  try {
    await sequelize.query('BEGIN TRANSACTION');

    await sequelize.query(`
      CREATE TABLE \`mcp_servers_new\` (
        \`id\` VARCHAR(255) NOT NULL PRIMARY KEY,
        \`subscription_id\` VARCHAR(255) NOT NULL REFERENCES \`subscriptions\` (\`id\`) ON DELETE CASCADE ON UPDATE CASCADE,
        \`name\` VARCHAR(100) NOT NULL,
        \`description\` VARCHAR(500),
        \`transport\` VARCHAR(16) NOT NULL DEFAULT 'stdio',
        \`command\` VARCHAR(500),
        \`args\` JSON NOT NULL DEFAULT '[]',
        \`env\` JSON NOT NULL DEFAULT '{}',
        \`url\` VARCHAR(1000),
        \`headers\` JSON NOT NULL DEFAULT '{}',
        \`is_enabled\` TINYINT(1) NOT NULL DEFAULT 1,
        \`last_connected_at\` DATETIME,
        \`last_error\` TEXT,
        \`createdAt\` DATETIME NOT NULL,
        \`updatedAt\` DATETIME NOT NULL
      )
    `);

    await sequelize.query(`
      INSERT INTO \`mcp_servers_new\`
        SELECT id, subscription_id, name, description, transport, command, args, env,
               url, headers, is_enabled, last_connected_at, last_error, createdAt, updatedAt
        FROM \`mcp_servers\`
    `);

    await sequelize.query('DROP TABLE `mcp_servers`');
    await sequelize.query('ALTER TABLE `mcp_servers_new` RENAME TO `mcp_servers`');

    await sequelize.query(`
      CREATE UNIQUE INDEX IF NOT EXISTS \`mcp_servers_subscription_id_name\`
        ON \`mcp_servers\` (\`subscription_id\`, \`name\`)
    `);

    await sequelize.query('COMMIT');
    logger.info('SQLite migration: mcp_servers table recreated successfully');
  } catch (err) {
    await sequelize.query('ROLLBACK');
    throw err;
  } finally {
    await sequelize.query('PRAGMA foreign_keys = ON');
  }
}

export async function initDatabase(logger: Logger): Promise<void> {
  try {
    await sequelize.authenticate();
    await enableSQLiteWAL(sequelize);
    // Use `alter: true` only for Postgres, not for SQLite.
    // On SQLite, sync() creates any missing tables from scratch (safe for new
    // installs) and then runSQLiteMigrations() adds any columns that were
    // introduced after the table was first created (safe for upgrades).
    if (sequelize.getDialect() === 'sqlite') {
      await sequelize.sync();
      await runSQLiteMigrations(logger);
      if (config.isSelfHosted) {
        try {
          const { seedDefaultSelfHostedAgentAssets } =
            await import('./agent/defaultSelfHostedSeeds');
          await seedDefaultSelfHostedAgentAssets(logger);
        } catch (err) {
          logger.error('Default self-hosted agent asset seed failed; continuing startup', {
            error: err,
          });
        }
      }
      logger.info('Database connection established and models synchronized (SQLite).');
    } else {
      await sequelize.sync({ alter: true });
      logger.info('Database connection established and models synchronized (alter: true).');
    }

    const { clearPinnedSessionGroups } = await import('./agent/clearPinnedSessionGroups');
    await clearPinnedSessionGroups();

    const usageRecorder = await import('./usageRecorder');
    try {
      await usageRecorder.replayUsageEvents(logger);
    } catch (error) {
      logger.error('Initial usage replay failed; periodic recovery remains enabled', { error });
    }
    usageRecorder.startUsageReplay(logger);

    // One-shot backfill for `task_instruction_id` + `task_instruction_heading`
    // on sessions created before those columns existed. Skips itself on
    // subsequent boots via a marker row in `system_meta`. Lazy-imported to
    // sidestep a circular dep with the AgentSession model, which itself
    // imports the `sequelize` instance from this file.
    try {
      const { backfillSessionTaskInstructions } = await import('./agent/backfillTaskInstructions');
      await backfillSessionTaskInstructions(logger);
    } catch (err) {
      logger.error('Backfill for session task instructions failed; continuing startup', {
        error: err,
      });
    }
  } catch (err) {
    logger.error('Unable to connect to the database:', err);
    throw err;
  }
}
