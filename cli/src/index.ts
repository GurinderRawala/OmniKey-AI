#!/usr/bin/env node
import { Command } from 'commander';
import { onboard } from './onboard';
import { renderWelcomeCta } from './engagement';

import { startDaemon } from './daemon';
import { killDaemon } from './killDaemon';
import { removeConfigAndDb } from './removeConfig';
import { statusCmd } from './status';
import { showLogs } from './showLogs';
import { showConfig } from './showConfig';
import { setConfig } from './setConfig';
import { grantBrowserAccess, reopenBrowserDebugProfile } from './grantBrowserAccess';
import { scheduleAdd, scheduleList, scheduleRemove, scheduleRunNow } from './scheduleJob';
import { mcpAdd, mcpList, mcpRemove, mcpToggle, mcpUpdate } from './mcpServer';
import { createProcessDeps, registerSkillsCommand, SkillsExit } from './skills';
import {
  startTelegramDaemon,
  stopTelegramDaemon,
  restartTelegramDaemon,
  statusTelegramDaemon,
  logsTelegramDaemon,
  uninstallTelegramDaemon,
} from './telegramDaemon';

const program = new Command().allowExcessArguments();
const { version: cliVersion } = require('../package.json') as { version: string };

program
  .name('omnikey')
  .description('Omnikey CLI for onboarding and configuration')
  .version(cliVersion, '-v, --version', 'output the current version');

program
  .command('onboard')
  .description('Onboard and configure your AI provider')
  .action(async () => {
    await onboard();
    const cta = renderWelcomeCta();
    if (cta) console.log(cta);
  });

program
  .command('daemon')
  .description('Start the Omnikey API backend as a daemon on a specified port')
  .option('--port <port>', 'Port to run the backend on', '7071')
  .option('--non-interactive', 'Install Windows service dependencies without prompting')
  .option('--telegram', 'Also install and start the Telegram bot daemon')
  .action(async (options) => {
    const port = Number(options.port) || 7071;
    await startDaemon(port, options.nonInteractive);
    if (options.telegram) {
      await startTelegramDaemon();
    }
  });

program
  .command('kill-daemon')
  .description('Kill the Omnikey API backend daemon running on a specified port')
  .action(() => {
    killDaemon();
  });

program
  .command('remove-config')
  .description('Remove the omnikey config. Pass --db to also remove the SQLite database.')
  .option('--db', 'Also remove the SQLite database')
  .action((options) => {
    removeConfigAndDb(!!options.db);
  });

// Add status command
program
  .command('status')
  .description('Show status of Omnikey daemon (lsof on configured port)')
  .action(statusCmd);

// Add logs command
program
  .command('logs')
  .description('Show logs of the running Omnikey daemon')
  .option('--lines <lines>', 'Number of log lines to show', '50')
  .option('--errors', 'Show only error logs')
  .action((options) => {
    const lines = Number(options.lines) || 50;
    const errorsOnly = !!options.errors;
    showLogs(lines, errorsOnly);
  });

program
  .command('config')
  .description('Show the current Omnikey configuration (API keys are masked)')
  .action(() => {
    showConfig();
  });

program
  .command('set <key> <value>')
  .description('Set a single configuration key (e.g. omnikey set OMNIKEY_PORT 8080)')
  .action((key: string, value: string) => {
    setConfig(key, value);
  });

program
  .command('restart-daemon')
  .description('Restart the Omnikey API backend daemon')
  .option('--port <port>', 'Port to run the backend on', '7071')
  .option('--telegram', 'Also restart the Telegram bot daemon')
  .action(async (options) => {
    killDaemon();
    const port = Number(options.port) || 7071;
    await startDaemon(port);
    if (options.telegram) {
      await restartTelegramDaemon();
    }
  });

program
  .command('grant-browser-access')
  .description(
    'Set up authenticated browser tab access for web fetch. ' +
      'Detects installed browsers, selects a profile, and configures a remote debugging port (CDP). ' +
      'On macOS you can also choose AppleScript mode instead.',
  )
  .option('--method <method>', 'Access method: debug-profile or javascript-events')
  .option('--browser <browser>', 'Browser for debug-profile mode')
  .option('--profile <profile>', 'OmniKey debug profile name', 'default')
  .option('--browsers <browsers>', 'Comma-separated browsers for JavaScript Events mode')
  .option('--non-interactive', 'Require all setup choices as command options')
  .action(async (options) => {
    try {
      await grantBrowserAccess({
        method: options.method,
        browser: options.browser,
        profile: options.profile,
        browsers:
          typeof options.browsers === 'string'
            ? options.browsers
                .split(',')
                .map((value: string) => value.trim())
                .filter(Boolean)
            : undefined,
        nonInteractive: Boolean(options.nonInteractive),
      });
    } catch (error) {
      console.error(error instanceof Error ? error.message : String(error));
      process.exitCode = 1;
    }
  });

program
  .command('browser open')
  .description('Reopen the browser with the Omnikey debug profile')
  .action(async () => {
    await reopenBrowserDebugProfile();
  });

const scheduleCmd = program.command('schedule').description('Manage scheduled prompt jobs');

scheduleCmd
  .command('add')
  .description('Add a new scheduled job')
  .action(async () => {
    await scheduleAdd();
  });

scheduleCmd
  .command('list')
  .description('List all scheduled jobs')
  .action(async () => {
    await scheduleList();
  });

scheduleCmd
  .command('remove')
  .description('Remove a scheduled job')
  .action(async () => {
    await scheduleRemove();
  });

scheduleCmd
  .command('run-now <id>')
  .description('Immediately run a scheduled job by ID')
  .action(async (id: string) => {
    await scheduleRunNow(id);
  });

const mcpCmd = program
  .command('mcp')
  .description('Manage MCP (Model Context Protocol) servers available to the agent');

mcpCmd
  .command('add')
  .description('Install a new MCP server')
  .action(async () => {
    await mcpAdd();
  });

mcpCmd
  .command('list')
  .description('List installed MCP servers')
  .action(async () => {
    await mcpList();
  });

mcpCmd
  .command('remove')
  .description('Remove an installed MCP server')
  .action(async () => {
    await mcpRemove();
  });

mcpCmd
  .command('toggle <id>')
  .description('Toggle an MCP server enabled/disabled by ID')
  .action(async (id: string) => {
    await mcpToggle(id);
  });

mcpCmd
  .command('update <id>')
  .description('Update an existing MCP server by ID')
  .action(async (id: string) => {
    await mcpUpdate(id);
  });

const telegramDaemonCmd = program
  .command('telegram')
  .description(
    'Manage the Telegram bot daemon (launchd on macOS, NSSM on Windows). ' +
      'Run `omnikey telegram start` to install and start.',
  );

telegramDaemonCmd
  .command('start')
  .description('Install and start the Telegram bot daemon (survives reboots, auto-restarts)')
  .action(async () => {
    await startTelegramDaemon();
  });

telegramDaemonCmd
  .command('stop')
  .description('Stop the Telegram bot daemon')
  .action(() => {
    stopTelegramDaemon();
  });

telegramDaemonCmd
  .command('restart')
  .description('Restart the Telegram bot daemon')
  .action(async () => {
    await restartTelegramDaemon();
  });

telegramDaemonCmd
  .command('status')
  .description('Show the current status of the Telegram bot daemon')
  .action(() => {
    statusTelegramDaemon();
  });

telegramDaemonCmd
  .command('logs')
  .description('Tail the Telegram bot daemon logs')
  .action(() => {
    logsTelegramDaemon();
  });

telegramDaemonCmd
  .command('uninstall')
  .description('Stop and remove the Telegram bot daemon')
  .action(() => {
    uninstallTelegramDaemon();
  });

registerSkillsCommand(program, createProcessDeps());

program.parseAsync(process.argv).catch((err: unknown) => {
  // Skills usage/help exits are signalled by exception; everything else keeps
  // the previous unhandled-rejection behavior.
  if (err instanceof SkillsExit) {
    process.exitCode = err.exitCode;
    return;
  }
  throw err;
});
