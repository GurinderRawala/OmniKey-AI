import path from 'path';
import fs from 'fs';
import { execSync, execFileSync } from 'child_process';
import { loadInquirer } from './loadInquirer';
import { loadLaunchAgent } from './launchAgent';
import {
  isWindows,
  getHomeDir,
  getConfigDir,
  getConfigPath,
  readConfig,
  writeConfig,
  initLogFiles,
} from './utils';

/**
 * Start the Omnikey API backend as a daemon on the specified port.
 * On macOS: creates and registers a launchd agent for persistence.
 * On Windows: installs an NSSM Windows service for boot-time persistence.
 * @param port The port to run the backend on
 */
export async function startDaemon(port: number = 7071, nonInteractive = false) {
  const backendPath = path.resolve(__dirname, '../backend-dist/index.js');

  const configDir = getConfigDir();
  const configPath = getConfigPath();
  const configVars = readConfig();
  configVars.OMNIKEY_PORT = port;
  configVars.TERMINAL_PLATFORM = isWindows ? 'windows' : 'macos';

  try {
    writeConfig(configVars);
  } catch (e) {
    console.error('Failed to write updated config.json:', e);
  }

  const nodePath = process.execPath;
  const logPath = path.join(configDir, 'daemon.log');
  const errorLogPath = path.join(configDir, 'daemon-error.log');

  if (isWindows) {
    await startDaemonWindows(
      {
        configDir,
        runtimeEnv: buildDaemonRuntimeEnv({ configDir, configPath, port, platform: 'windows' }),
        nodePath,
        backendPath,
        logPath,
        errorLogPath,
      },
      nonInteractive,
    );
  } else {
    await startDaemonMacOS({
      configDir,
      runtimeEnv: buildDaemonRuntimeEnv({ configDir, configPath, port, platform: 'macos' }),
      nodePath,
      backendPath,
      logPath,
      errorLogPath,
    });
  }
}

interface DaemonOptions {
  configDir: string;
  runtimeEnv: Record<string, string>;
  nodePath: string;
  backendPath: string;
  logPath: string;
  errorLogPath: string;
}

export function escapePlistXml(value: unknown): string {
  return String(value)
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&apos;');
}

function userHomeFromConfigDir(configDir: string): string {
  return configDir.replace(/[/\\]\.omnikey$/, '');
}

export function buildDaemonRuntimeEnv(params: {
  configDir: string;
  configPath: string;
  port: number;
  platform: 'macos' | 'windows';
}): Record<string, string> {
  const home = userHomeFromConfigDir(params.configDir);
  const userProfile = process.env.USERPROFILE || home;
  const homeEnv = params.platform === 'windows' ? userProfile : process.env.HOME || home;
  return {
    OMNIKEY_CONFIG_PATH: params.configPath,
    OMNIKEY_PORT: String(params.port),
    TERMINAL_PLATFORM: params.platform,
    HOME: homeEnv,
    USERPROFILE: userProfile,
    ...(process.env.PATH ? { PATH: process.env.PATH } : {}),
  };
}

export function buildLaunchAgentPlist(params: {
  label: string;
  nodePath: string;
  backendPath: string;
  env: Record<string, string>;
  logPath: string;
  errorLogPath: string;
  workingDirectory: string;
}): string {
  const envVars = Object.entries(params.env)
    .map(([k, v]) => `<key>${escapePlistXml(k)}</key><string>${escapePlistXml(v)}</string>`)
    .join('\n    ');

  return `<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key>
  <string>${escapePlistXml(params.label)}</string>
  <key>ProgramArguments</key>
  <array>
    <string>${escapePlistXml(params.nodePath)}</string>
    <string>${escapePlistXml(params.backendPath)}</string>
  </array>
  <key>EnvironmentVariables</key>
  <dict>
    ${envVars}
  </dict>
  <key>RunAtLoad</key>
  <true/>
  <key>KeepAlive</key>
  <true/>
  <key>StandardOutPath</key>
  <string>${escapePlistXml(params.logPath)}</string>
  <key>StandardErrorPath</key>
  <string>${escapePlistXml(params.errorLogPath)}</string>
  <key>WorkingDirectory</key>
  <string>${escapePlistXml(params.workingDirectory)}</string>
</dict>
</plist>
`;
}

function resolveNssm(): string | null {
  const machineLink = process.env.ProgramFiles
    ? path.join(process.env.ProgramFiles, 'WinGet', 'Links', 'nssm.exe')
    : null;
  const candidates: string[] = [];
  try {
    candidates.push(
      ...execSync('where nssm', { stdio: 'pipe' })
        .toString()
        .split(/\r?\n/)
        .map((candidate) => candidate.trim())
        .filter(Boolean),
    );
  } catch {
    // Fall through to the machine-scope WinGet link.
  }
  if (machineLink) candidates.push(machineLink);

  const programFiles = [process.env.ProgramFiles, process.env['ProgramFiles(x86)']]
    .filter((dir): dir is string => Boolean(dir))
    .map((dir) => path.resolve(dir).toLowerCase());
  return (
    candidates.find((candidate) => {
      const resolved = path.resolve(candidate).toLowerCase();
      return (
        fs.existsSync(candidate) &&
        programFiles.some((root) => resolved.startsWith(root + path.sep))
      );
    }) ?? null
  );
}

async function startDaemonWindows(opts: DaemonOptions, nonInteractive: boolean) {
  const { configDir, runtimeEnv, nodePath, backendPath, logPath, errorLogPath } = opts;
  const serviceName = 'OmnikeyDaemon';

  let nssmPath = resolveNssm();
  if (!nssmPath) {
    const { install } = nonInteractive
      ? { install: true }
      : await (
          await loadInquirer()
        ).prompt<{ install: boolean }>([
          {
            type: 'confirm',
            name: 'install',
            message: 'NSSM is required but not found. Install it now via winget?',
            default: true,
          },
        ]);

    if (!install) {
      console.log(
        'Aborted. Install NSSM manually and re-run in an elevated (Administrator) terminal.',
      );
      return;
    }

    console.log('Installing NSSM via winget...');
    try {
      execSync(
        `winget install --id NSSM.NSSM --exact --scope machine --force --accept-package-agreements --accept-source-agreements${nonInteractive ? ' --disable-interactivity' : ''}`,
        {
          stdio: 'inherit',
        },
      );
    } catch (e) {
      console.error('winget install failed:', (e as any)?.message ?? e);
      console.log(
        'In an elevated terminal, remove a conflicting user-scoped NSSM installation if necessary, then run: winget install --id NSSM.NSSM --exact --scope machine',
      );
      return;
    }

    // Newly installed winget packages expose their command through Links,
    // which may not be on the current elevated process's PATH yet.
    nssmPath = resolveNssm();
    if (!nssmPath) {
      console.log('NSSM installed successfully.');
      console.log('Please open a new elevated (Administrator) terminal and re-run this command.');
      return;
    }
  }

  initLogFiles(logPath, errorLogPath);

  // Remove any existing service (stop first, then remove)
  try {
    execFileSync(nssmPath, ['stop', serviceName], { stdio: 'pipe' });
  } catch {
    /* not running */
  }
  try {
    execFileSync(nssmPath, ['remove', serviceName, 'confirm'], { stdio: 'pipe' });
  } catch {
    /* didn't exist */
  }

  try {
    // Install: nssm install <name> <application> [args...]
    execFileSync(nssmPath, ['install', serviceName, nodePath, backendPath], { stdio: 'pipe' });

    execFileSync(nssmPath, ['set', serviceName, 'AppDirectory', configDir], { stdio: 'pipe' });

    // Pass all env vars in a single call (replaces the entire AppEnvironmentExtra key)
    const envEntries = Object.entries(runtimeEnv).map(([k, v]) => `${k}=${v}`);
    execFileSync(nssmPath, ['set', serviceName, 'AppEnvironmentExtra', ...envEntries], {
      stdio: 'pipe',
    });

    execFileSync(nssmPath, ['set', serviceName, 'AppStdout', logPath], { stdio: 'pipe' });
    execFileSync(nssmPath, ['set', serviceName, 'AppStderr', errorLogPath], { stdio: 'pipe' });
    execFileSync(nssmPath, ['set', serviceName, 'AppRotateFiles', '1'], { stdio: 'pipe' });

    // Restart automatically after a 3-second delay on any exit
    execFileSync(nssmPath, ['set', serviceName, 'AppExit', 'Default', 'Restart'], {
      stdio: 'pipe',
    });
    execFileSync(nssmPath, ['set', serviceName, 'AppRestartDelay', '3000'], { stdio: 'pipe' });

    // Start automatically at boot (no login required)
    execFileSync(nssmPath, ['set', serviceName, 'Start', 'SERVICE_AUTO_START'], { stdio: 'pipe' });

    execFileSync(nssmPath, ['set', serviceName, 'DisplayName', 'Omnikey API Backend'], {
      stdio: 'pipe',
    });
    execFileSync(nssmPath, ['set', serviceName, 'Description', 'Omnikey API Backend Daemon'], {
      stdio: 'pipe',
    });

    execFileSync(nssmPath, ['start', serviceName], { stdio: 'pipe' });

    console.log(`NSSM service installed and started: ${serviceName}`);
    console.log('Omnikey daemon runs on boot, without login, and auto-restarts on crash.');
    console.log(`Logs: ${logPath}`);
    console.log(`      ${errorLogPath}`);
  } catch (e: any) {
    const msg: string = e?.stderr?.toString() || e?.message || String(e);
    if (msg.toLowerCase().includes('access') || msg.toLowerCase().includes('privilege')) {
      console.error('Failed to install NSSM service: administrator privileges are required.');
      console.error('Re-run this command in an elevated (Administrator) terminal.');
    } else {
      console.error('Failed to install NSSM service:', msg);
    }
  }
}

async function startDaemonMacOS(opts: DaemonOptions) {
  const { configDir, runtimeEnv, nodePath, backendPath, logPath, errorLogPath } = opts;
  const homeDir = getHomeDir();

  const plistName = 'com.omnikey.daemon.plist';
  const plistPath = path.join(homeDir, 'Library', 'LaunchAgents', plistName);
  const plistContent = buildLaunchAgentPlist({
    label: 'com.omnikey.daemon',
    nodePath,
    backendPath,
    env: runtimeEnv,
    logPath,
    errorLogPath,
    workingDirectory: configDir,
  });
  try {
    const launchAgentsDir = path.join(homeDir, 'Library', 'LaunchAgents');
    fs.mkdirSync(launchAgentsDir, { recursive: true });
    fs.writeFileSync(plistPath, plistContent, 'utf-8');
    initLogFiles(logPath, errorLogPath);
    try {
      execFileSync('/bin/launchctl', ['unload', plistPath], { stdio: 'pipe' });
    } catch {
      /* not loaded */
    }
    await loadLaunchAgent(plistPath);
    console.log(`Launch agent created and loaded: ${plistPath}`);
    console.log('Omnikey daemon will auto-restart and persist across reboots.');
    // launchd starts the process via RunAtLoad — no manual spawn needed here.
    // Spawning a second process would race to bind the same port, causing the
    // loser to crash and launchd's KeepAlive to restart it in a ~10s loop.
  } catch (e) {
    console.error('Failed to create or load launch agent:', e);
    process.exitCode = 1;
  }
}
