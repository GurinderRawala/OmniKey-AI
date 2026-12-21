import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Logger } from 'winston';
import { decompressString } from '../compression';

const mocks = vi.hoisted(() => ({
  subscriptionFindAll: vi.fn(),
  taskTemplateFindAll: vi.fn(),
  taskTemplateCreate: vi.fn(),
  taskTemplateUpdate: vi.fn(),
  mcpServerFindAll: vi.fn(),
  mcpServerCreate: vi.fn(),
}));

vi.mock('../models/subscription', () => ({
  Subscription: {
    findAll: mocks.subscriptionFindAll,
  },
}));

vi.mock('../models/subscriptionTaskTemplate', () => ({
  SubscriptionTaskTemplate: {
    findAll: mocks.taskTemplateFindAll,
    create: mocks.taskTemplateCreate,
    update: mocks.taskTemplateUpdate,
  },
}));

vi.mock('../models/mcpServer', () => ({
  MCPServer: {
    findAll: mocks.mcpServerFindAll,
    create: mocks.mcpServerCreate,
  },
}));

import {
  DEFAULT_CODING_AGENT_HEADING,
  DEFAULT_CODING_AGENT_INSTRUCTIONS_UPDATED_AT,
  resetDefaultSelfHostedSeedStateForTests,
  seedDefaultSelfHostedAgentAssets,
  seedDefaultSelfHostedAgentAssetsForSubscription,
} from '../agent/defaultSelfHostedSeeds';

function makeLogger(): Logger {
  return {
    info: vi.fn(),
    error: vi.fn(),
  } as unknown as Logger;
}

beforeEach(() => {
  mocks.subscriptionFindAll.mockReset();
  mocks.taskTemplateFindAll.mockReset();
  mocks.taskTemplateCreate.mockReset();
  mocks.taskTemplateUpdate.mockReset();
  mocks.mcpServerFindAll.mockReset();
  mocks.mcpServerCreate.mockReset();
  resetDefaultSelfHostedSeedStateForTests();
});

describe('seedDefaultSelfHostedAgentAssets', () => {
  it('creates the coding-agent instructions and bundled MCPs for subscriptions missing them', async () => {
    const logger = makeLogger();
    mocks.subscriptionFindAll.mockResolvedValue([{ id: 'sub-1' }]);
    mocks.taskTemplateFindAll.mockResolvedValue([]);
    mocks.mcpServerFindAll.mockResolvedValue([]);

    await seedDefaultSelfHostedAgentAssets(logger);

    expect(mocks.taskTemplateCreate).toHaveBeenCalledWith({
      id: 'default-coding-agent-sub-1',
      subscriptionId: 'sub-1',
      heading: DEFAULT_CODING_AGENT_HEADING,
      instructions: expect.stringMatching(/^gz1:/),
      isDefault: false,
      isBuiltIn: true,
    });
    expect(mocks.taskTemplateCreate).toHaveBeenCalledWith({
      id: 'default-multi-agent-sub-1',
      subscriptionId: 'sub-1',
      heading: 'Multi-Agent',
      instructions: expect.stringMatching(/^gz1:/),
      isDefault: false,
      isBuiltIn: true,
    });

    const createdInstructions = decompressString(
      mocks.taskTemplateCreate.mock.calls[0][0].instructions,
    );
    const multi = decompressString(mocks.taskTemplateCreate.mock.calls[1][0].instructions);
    expect(multi).toContain('Claude Code');
    expect(multi).toContain('claude -p --session-id "$sid" --output-format json');
    expect(multi).toContain('claude -p --resume "$sid"');
    expect(multi).toContain('Start-Process -FilePath $cli -WorkingDirectory $trees[$id]');
    expect(multi).toContain('--tools "Read,Grep,Glob"');
    expect(multi).toContain('If the required limits cannot be enforced, do the work yourself.');
    expect(multi).toContain('registry.json');
    expect(multi).toContain('handoffs/<id>.md');
    expect(multi).toContain('work sequentially');
    expect(multi).toContain('separate clean Git worktree');
    for (const prompt of [multi, createdInstructions]) {
      expect(prompt).toContain('shell_script');
      expect(prompt).toContain('@notify');
    }
    expect(createdInstructions).toContain('You are a senior coding agent.');
    expect(createdInstructions).toContain('Stop when the task is done.');
    expect(createdInstructions).toContain('AGENTS.override.md');
    expect(createdInstructions).toContain('AGENTS.md');
    expect(createdInstructions).toContain('project_doc_fallback_filenames');
    expect(createdInstructions).toContain('CLAUDE.md');
    expect(createdInstructions).toContain('.claude/CLAUDE.md');
    expect(createdInstructions).toContain('CLAUDE.local.md');
    expect(createdInstructions).toContain('.claude/rules/');
    expect(createdInstructions).toContain('.agents/skills/**/SKILL.md');
    expect(createdInstructions).toContain('.codex/skills/**/SKILL.md');
    expect(createdInstructions).toContain('.claude/skills/**/SKILL.md');

    expect(mocks.mcpServerCreate).toHaveBeenCalledTimes(3);
    expect(mocks.mcpServerCreate).toHaveBeenCalledWith(
      expect.objectContaining({
        subscriptionId: 'sub-1',
        name: 'filesystem',
        command: 'npx',
        args: expect.arrayContaining(['@modelcontextprotocol/server-filesystem@2026.7.10']),
        isEnabled: true,
      }),
    );
    expect(mocks.mcpServerCreate).toHaveBeenCalledWith(
      expect.objectContaining({
        subscriptionId: 'sub-1',
        name: 'playwright',
        command: 'npx',
        args: ['-y', '@playwright/mcp@0.0.78'],
        isEnabled: true,
      }),
    );
    expect(mocks.mcpServerCreate).toHaveBeenCalledWith(
      expect.objectContaining({
        subscriptionId: 'sub-1',
        name: 'git',
        command: 'uvx',
        args: ['mcp-server-git==2026.7.10'],
        isEnabled: true,
      }),
    );
  });

  it('continues seeding later subscriptions after one subscription fails', async () => {
    const logger = makeLogger();
    mocks.subscriptionFindAll.mockResolvedValue([{ id: 'sub-fail' }, { id: 'sub-ok' }]);
    mocks.taskTemplateFindAll
      .mockRejectedValueOnce(new Error('database busy'))
      .mockResolvedValueOnce([]);
    mocks.mcpServerFindAll.mockResolvedValueOnce([]);

    await seedDefaultSelfHostedAgentAssets(logger);

    expect(logger.error).toHaveBeenCalledWith(
      'Default self-hosted agent asset seed failed for subscription; continuing',
      expect.objectContaining({ subscriptionId: 'sub-fail' }),
    );
    expect(mocks.taskTemplateCreate).toHaveBeenCalledWith(
      expect.objectContaining({ subscriptionId: 'sub-ok' }),
    );
    expect(mocks.mcpServerCreate).toHaveBeenCalledTimes(3);
  });
});

describe('seedDefaultSelfHostedAgentAssetsForSubscription', () => {
  it('does not overwrite existing templates or MCP server configs', async () => {
    const logger = makeLogger();
    mocks.taskTemplateFindAll.mockResolvedValue([
      {
        id: 'default-coding-agent-sub-2',
        instructions: 'custom text',
        heading: ' coding agent ',
        updatedAt: new Date(DEFAULT_CODING_AGENT_INSTRUCTIONS_UPDATED_AT.getTime() + 1_000),
      },
    ]);
    mocks.mcpServerFindAll.mockResolvedValue([{ name: 'Filesystem' }, { name: 'GIT' }]);

    await seedDefaultSelfHostedAgentAssetsForSubscription('sub-2', logger);

    expect(mocks.taskTemplateCreate).toHaveBeenCalledWith(
      expect.objectContaining({
        id: 'builtin-coding-agent-sub-2',
        isBuiltIn: true,
        isDefault: false,
      }),
    );
    expect(mocks.taskTemplateUpdate).not.toHaveBeenCalled();
    expect(mocks.mcpServerCreate).toHaveBeenCalledTimes(1);
    expect(mocks.mcpServerCreate).toHaveBeenCalledWith(
      expect.objectContaining({
        subscriptionId: 'sub-2',
        name: 'playwright',
      }),
    );
  });

  it('re-seeds coding-agent instructions whose last update predates this seed revision', async () => {
    const logger = makeLogger();
    const oldUpdatedAt = new Date(DEFAULT_CODING_AGENT_INSTRUCTIONS_UPDATED_AT.getTime() - 1_000);
    mocks.taskTemplateFindAll.mockResolvedValue([
      { id: 'default-coding-agent-sub-old', heading: 'Coding Agent', updatedAt: oldUpdatedAt },
    ]);
    mocks.taskTemplateUpdate.mockResolvedValue([1]);
    mocks.mcpServerFindAll.mockResolvedValue([
      { name: 'filesystem' },
      { name: 'playwright' },
      { name: 'git' },
    ]);

    await seedDefaultSelfHostedAgentAssetsForSubscription('sub-old', logger);

    expect(mocks.taskTemplateCreate).toHaveBeenCalledTimes(1);
    expect(mocks.taskTemplateUpdate).toHaveBeenCalledWith(
      { isBuiltIn: true, instructions: expect.stringMatching(/^gz1:/) },
      {
        where: {
          id: 'default-coding-agent-sub-old',
          subscriptionId: 'sub-old',
          updatedAt: oldUpdatedAt,
        },
      },
    );
    const updatedInstructions = decompressString(
      mocks.taskTemplateUpdate.mock.calls[0][0].instructions,
    );
    expect(updatedInstructions).toContain('Repository instructions and skills');
    expect(logger.info).toHaveBeenCalledWith(
      'Seeded default self-hosted agent assets.',
      expect.objectContaining({ taskTemplateCreated: true, taskTemplateUpdated: true }),
    );
  });

  it.each([
    [
      'edited',
      [{ id: 'default-coding-agent-race', isBuiltIn: false }],
      'builtin-coding-agent-race',
    ],
    ['deleted', [], 'default-coding-agent-race'],
    ['upgraded', [{ id: 'default-coding-agent-race', isBuiltIn: true }], null],
  ] as const)(
    'rechecks a legacy row concurrently %s during upgrade',
    async (_, rows, expectedId) => {
      const multi = { id: 'default-multi-agent-race', isBuiltIn: true, instructions: 'custom' };
      mocks.taskTemplateFindAll
        .mockResolvedValueOnce([
          { id: 'default-coding-agent-race', heading: 'Coding Agent', updatedAt: new Date(0) },
          multi,
        ])
        .mockResolvedValueOnce([...rows, multi]);
      mocks.taskTemplateUpdate.mockResolvedValueOnce([0]);
      mocks.mcpServerFindAll.mockResolvedValue([]);

      await seedDefaultSelfHostedAgentAssetsForSubscription('race', makeLogger());

      expect(mocks.taskTemplateUpdate).toHaveBeenCalledTimes(1);
      if (expectedId) {
        expect(mocks.taskTemplateCreate).toHaveBeenCalledTimes(1);
        expect(mocks.taskTemplateCreate).toHaveBeenCalledWith(
          expect.objectContaining({ id: expectedId, isBuiltIn: true, isDefault: false }),
        );
      } else {
        expect(mocks.taskTemplateCreate).not.toHaveBeenCalled();
      }
    },
  );

  it('keeps a renamed legacy row personal once an alternate exists', async () => {
    mocks.taskTemplateFindAll.mockResolvedValue([
      {
        id: 'default-coding-agent-sub',
        heading: 'Coding Agent',
        updatedAt: new Date(0),
        isBuiltIn: false,
      },
      { id: 'builtin-coding-agent-sub', isBuiltIn: true },
      { id: 'default-multi-agent-sub', isBuiltIn: true, instructions: 'custom' },
    ]);
    mocks.mcpServerFindAll.mockResolvedValue([]);
    await seedDefaultSelfHostedAgentAssetsForSubscription('sub', makeLogger());
    expect(mocks.taskTemplateUpdate).not.toHaveBeenCalled();
    expect(mocks.taskTemplateCreate).not.toHaveBeenCalled();
  });

  it('leaves both built-ins and same-name personal templates alone on restart', async () => {
    mocks.taskTemplateFindAll.mockResolvedValue([
      { id: 'personal', heading: 'Coding Agent', updatedAt: new Date(0) },
      { id: 'default-coding-agent-sub', heading: 'Coding Agent', isBuiltIn: true },
      {
        id: 'default-multi-agent-sub',
        heading: 'Multi-Agent',
        isBuiltIn: true,
        instructions: 'Custom worker workflow',
      },
    ]);
    mocks.mcpServerFindAll.mockResolvedValue([]);
    await seedDefaultSelfHostedAgentAssetsForSubscription('sub', makeLogger());
    expect(mocks.taskTemplateCreate).not.toHaveBeenCalled();
    expect(mocks.taskTemplateUpdate).not.toHaveBeenCalled();
  });

  it('coalesces concurrent seed attempts for the same subscription', async () => {
    const logger = makeLogger();
    mocks.taskTemplateFindAll.mockResolvedValue([]);
    mocks.mcpServerFindAll.mockResolvedValue([]);

    await Promise.all([
      seedDefaultSelfHostedAgentAssetsForSubscription('sub-3', logger),
      seedDefaultSelfHostedAgentAssetsForSubscription('sub-3', logger),
    ]);

    expect(mocks.taskTemplateCreate).toHaveBeenCalledTimes(2);
    expect(mocks.mcpServerCreate).toHaveBeenCalledTimes(3);
  });

  it('treats duplicate seeded assets from concurrent processes as already created', async () => {
    const logger = makeLogger();
    const duplicate = Object.assign(new Error('duplicate'), {
      name: 'SequelizeUniqueConstraintError',
    });
    mocks.taskTemplateFindAll.mockResolvedValue([]);
    mocks.taskTemplateCreate.mockRejectedValueOnce(duplicate).mockRejectedValueOnce(duplicate);
    mocks.mcpServerFindAll.mockResolvedValue([]);
    mocks.mcpServerCreate
      .mockResolvedValueOnce({})
      .mockRejectedValueOnce(duplicate)
      .mockResolvedValueOnce({});

    await seedDefaultSelfHostedAgentAssetsForSubscription('sub-4', logger);

    expect(mocks.taskTemplateCreate).toHaveBeenCalledTimes(2);
    expect(mocks.mcpServerCreate).toHaveBeenCalledTimes(3);
    expect(logger.info).toHaveBeenCalledWith(
      'Seeded default self-hosted agent assets.',
      expect.objectContaining({
        subscriptionId: 'sub-4',
        taskTemplateCreated: false,
        mcpServersCreated: ['filesystem', 'git'],
      }),
    );
  });
});
