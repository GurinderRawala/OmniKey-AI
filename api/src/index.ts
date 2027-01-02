import express from 'express';
import { createRuntimeRouter } from './runtimeRoutes';
import { canonicalDomainRedirect } from './canonicalDomain';
import { windowsUpdates, WIN_VERSION } from './windowsUpdates';
import { countCompletedDownload } from './downloadCounting';
import cors from 'cors';
import compression from 'compression';
import path from 'path';
import fs from 'fs';
import zlib from 'zlib';
import { createSubscriptionRouter } from './subscriptionRoutes';
import { createFeatureRouter } from './featureRoutes';
import { initDatabase } from './db';
import { logger } from './logger';
import { taskInstructionRouter } from './taskInstructionRoutes';
import { scheduledJobRouter } from './scheduledJobRoutes';
import { mcpServerRouter } from './mcpServerRoutes';
import { aiProviderRouter } from './aiProviderRoutes';
import { appSettingsRouter } from './appSettingsRoutes';
import { createUsageRouter } from './usageRoutes';
import { spawnWorker, type ManagedWorker } from './workers/spawn';
import { setScheduledJobWorker } from './workers/scheduledJobWorkerClient';
import { config } from './config';
import { attachAgentWebSocketServer, createAgentRouter } from './agent/agentServer';
import { waitForAgentCheckpoints } from './agent/agentServer/shutdown';
import './models/appDownload';
// Importing models ensures they are registered with Sequelize before initDatabase().
import './models/agentSession';
import './models/agentTranscriptMessage';
import './models/agentSessionDiff';
import './models/scheduledJob';
import './models/mcpServer';
import './models/subscriptionTaskTemplate';
import './models/subscriptionUsage';
import './models/agentSettings';
import './models/skill';
import { createSkillRouter } from './skillRoutes';
import { incrementDownloadCount, getDownloadCounts } from './bucket-adapter';

const app = express();
const PORT = Number(config.port);

app.set('trust proxy', 1);
app.use(canonicalDomainRedirect);
app.use(cors());
app.use(compression({ threshold: 1_024 }) as unknown as express.RequestHandler);
// Skills authenticates before parsing and owns its JSON limit/error envelope,
// so it is mounted ahead of the global parser.
app.use('/api/skills', createSkillRouter());
app.use('/api/runtime', createRuntimeRouter());
app.use(express.json());

// Static website pages
app.get(['/agent', '/agent/', '/agent.html'], (req, res) => {
  if (req.path !== '/agent') {
    res.redirect(301, '/agent');
    return;
  }
  res.sendFile(path.join(process.cwd(), 'public', 'agent.html'));
});

app.get(['/docs', '/docs/'], (req, res) => {
  if (req.path.endsWith('/')) {
    res.redirect(301, '/docs');
    return;
  }

  res.sendFile(path.join(process.cwd(), 'public', 'docs.html'));
});

app.get(['/changelog', '/changelog/'], (req, res) => {
  if (req.path.endsWith('/')) {
    res.redirect(301, '/changelog');
    return;
  }

  res.sendFile(path.join(process.cwd(), 'public', 'changelog.html'));
});

app.get(['/blog', '/blog/'], (req, res) => {
  if (req.path.endsWith('/')) {
    res.redirect(301, '/blog');
    return;
  }

  res.sendFile(path.join(process.cwd(), 'public', 'blog.html'));
});

app.get('/blog/:slug', (req, res, next) => {
  if (!/^[a-z0-9-]+$/.test(req.params.slug)) {
    next();
    return;
  }

  const articlePath = path.join(process.cwd(), 'public', 'blog', `${req.params.slug}.html`);
  if (!fs.existsSync(articlePath)) {
    next();
    return;
  }

  res.sendFile(articlePath);
});

app.get(['/index.html', '/docs.html', '/changelog.html', '/blog.html'], (req, res) => {
  if (req.path === '/docs.html') {
    res.redirect(301, '/docs');
    return;
  }
  if (req.path === '/changelog.html') {
    res.redirect(301, '/changelog');
    return;
  }

  res.redirect(301, req.path === '/blog.html' ? '/blog' : '/');
});

app.use(express.static(path.join(process.cwd(), 'public')));

app.use('/api/subscription', createSubscriptionRouter(logger));

app.use('/api/feature', createFeatureRouter());

app.use('/api/instructions', taskInstructionRouter());

app.use('/api/scheduled-jobs', scheduledJobRouter());

app.use('/api/mcp-servers', mcpServerRouter());

app.use('/api/providers', aiProviderRouter());

app.use('/api/app-settings', appSettingsRouter());

app.use('/api/usage', createUsageRouter());

app.use('/api/agent', createAgentRouter());

app.get('/macos/download', (req, res) => {
  const dmgPath = path.join(process.cwd(), 'macOS', 'OmniKeyAI.dmg');

  if (!fs.existsSync(dmgPath)) {
    res.status(404).send('File not found.');
    return;
  }

  let fileSize = 0;
  try {
    fileSize = fs.statSync(dmgPath).size;
  } catch {}

  res.set({
    'Content-Type': 'application/octet-stream',
    'Content-Disposition': 'attachment; filename="OmniKeyAI.dmg"',
    ...(fileSize ? { 'Content-Length': String(fileSize) } : {}),
  });

  const cancelCount = countCompletedDownload(req, res, () => incrementDownloadCount('macos'));

  const fileStream = fs.createReadStream(dmgPath);

  fileStream.on('error', (err) => {
    cancelCount();
    logger.error('Failed to send OmniKeyAI.dmg for download.', { error: err });
    if (!res.headersSent) {
      res.status(500).send('Unable to download file.');
    }
  });

  fileStream.pipe(res);
});

// Sparkle appcast feed for macOS updates.
// This feed uses the existing /macos/download endpoint as the
// enclosure URL so both manual downloads and Sparkle updates
// share the same DMG file.
app.get('/macos/appcast', (req, res) => {
  const dmgPath = path.join(process.cwd(), 'macOS', 'OmniKeyAI.dmg');

  let length = 0;
  try {
    const stats = fs.statSync(dmgPath);
    length = stats.size;
  } catch (error) {
    logger.error('Failed to stat OmniKeyAI.dmg for appcast.', { error });
  }

  const baseUrl = `https://${req.get('host')}`;
  const downloadUrl = `${baseUrl}/macos/download`;
  const appcastUrl = `${baseUrl}/macos/appcast`;

  // These should match the values embedded into the macOS app
  // Info.plist in macOS/build_release_dmg.sh.
  const bundleVersion = '96';
  const shortVersion = '1.9.34';

  const xml = `<?xml version="1.0" encoding="utf-8"?>
<rss version="2.0"
     xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle"
     xmlns:dc="http://purl.org/dc/elements/1.1/">
  <channel>
    <title>OmniKeyAI Updates</title>
    <link>${appcastUrl}</link>
    <description>OmniKeyAI macOS updates</description>
    <language>en</language>
    <item>
      <title>Version ${shortVersion}</title>
      <sparkle:minimumSystemVersion>15.0</sparkle:minimumSystemVersion>
      <enclosure
        url="${downloadUrl}"
        sparkle:version="${bundleVersion}"
        sparkle:shortVersionString="${shortVersion}"
        length="${length}"
        type="application/octet-stream" />
    </item>
  </channel>
</rss>`;

  res.set('Content-Type', 'application/xml; charset=utf-8');
  res.send(xml);
});

// ── Windows distribution endpoints ───────────────────────────────────────────
// These should match the values in windows/OmniKey.Windows.csproj
// <Version> and windows/build_release_zip.ps1 $APP_VERSION.
// GitHub hosts Setup. Count eligible redirect requests, not update-feed traffic.
app.get('/windows/installer', (req, res, next) => {
  countCompletedDownload(req, res, () => incrementDownloadCount('windows'), 302);
  next();
});
app.use('/windows', windowsUpdates);
const WIN_ZIP_FILENAME = 'OmniKeyAI-windows-win-x64.zip';
const WIN_ZIP_PATH = path.join(process.cwd(), 'windows', WIN_ZIP_FILENAME);

// Serves the pre-built ZIP produced by windows/build_release_zip.ps1.
// Streams through gzip to reduce response size on Cloud Run.
app.get('/windows/download', (req, res) => {
  if (!fs.existsSync(WIN_ZIP_PATH)) {
    res.status(404).send('File not found.');
    return;
  }

  res.set({
    'Content-Type': 'application/zip',
    'Content-Disposition': `attachment; filename="${WIN_ZIP_FILENAME}"`,
    'Content-Encoding': 'gzip',
  });

  const cancelCount = countCompletedDownload(req, res, () => incrementDownloadCount('windows'));

  const fileStream = fs.createReadStream(WIN_ZIP_PATH);
  const gzip = zlib.createGzip();

  fileStream.on('error', (err) => {
    cancelCount();
    logger.error('Failed to send Windows ZIP for download.', { error: err });
    if (!res.headersSent) {
      res.status(500).send('Unable to download file.');
    }
  });

  gzip.on('error', (err) => {
    res.destroy(err);
    logger.error('Failed to compress Windows ZIP for download.', { error: err });
  });
  fileStream.pipe(gzip).pipe(res);
});

// JSON update-check endpoint consumed by UpdateChecker.cs on the Windows client.
// Returns the latest version + download URL so the client can decide whether
// to prompt the user for an update.
app.get('/windows/update', (req, res) => {
  const baseUrl = `https://${req.get('host')}`;

  let fileSize = 0;
  try {
    fileSize = fs.statSync(WIN_ZIP_PATH).size;
  } catch (error) {
    logger.error('Failed to stat Windows ZIP for update endpoint.', { error });
  }

  res.json({
    version: WIN_VERSION,
    downloadUrl: `${baseUrl}/windows/download`,
    installerUrl: 'https://getomnikey.com/windows/installer',
    fileSize,
    releaseNotes: [
      `What's new in ${WIN_VERSION}`,
      ``,
      'Download the signed installer at https://getomnikey.com/windows/installer to enable managed updates.',
      'Save drafts, finish work and exit the portable app from the tray before running Setup. Replace old shortcuts.',
      'Reopening the app restores your existing window. Show More reveals earlier progress and script entries.',
      'Pinned chats keep their project label with CLI/API 1.8.38. Updates can stage local npm updates.',
      'Open Updates in the installed app to enable automatic Windows updates.',
      'The desktop updater leaves your backend running.',
    ].join('\n'),
  });
});

app.get('/downloads/stats', async (_req, res) => {
  try {
    const counts = await getDownloadCounts();
    res.json(counts);
  } catch (err) {
    logger.error('Failed to retrieve download stats.', { error: err });
    res.status(500).json({ error: 'Unable to retrieve download stats.' });
  }
});

app.get('/health', (_req, res) => {
  res.json({ status: 'ok' });
});

app.get('/install.sh', (_req, res) => {
  const scriptPath = path.join(process.cwd(), 'install.sh');
  if (!fs.existsSync(scriptPath)) {
    res.status(404).send('Not found.');
    return;
  }
  res.set('Content-Type', 'text/plain; charset=utf-8');
  res.sendFile(scriptPath);
});

app.get('/install.ps1', (_req, res) => {
  const scriptPath = path.join(process.cwd(), 'install.ps1');
  if (!fs.existsSync(scriptPath)) {
    res.status(404).send('Not found.');
    return;
  }
  res.set('Content-Type', 'text/plain; charset=utf-8');
  res.sendFile(scriptPath);
});

app.get('*', (req, res) => {
  if (req.accepts('html')) {
    res.status(404).sendFile(path.join(process.cwd(), 'public', '404.html'));
    return;
  }

  res.status(404).json({ error: 'Not found.' });
});

let server: import('http').Server | null = null;
let agentSockets: import('ws').WebSocketServer | null = null;
const backgroundWorkers: ManagedWorker[] = [];

async function start() {
  try {
    await initDatabase(logger);

    server = app.listen(PORT, () => {
      logger.info(`Enhancer API listening on http://localhost:${PORT}`, {
        isSelfHosted: config.isSelfHosted,
        aiProvider: config.aiProvider,
      });
    });

    // Attach the WebSocket-based agent server to the existing HTTP
    // server at /ws/omni-agent. This bi-directional stream is used
    // by clients when running @omniAgent sessions.
    if (server) {
      agentSockets = attachAgentWebSocketServer(server as import('http').Server);
    }

    if (config.isSelfHosted) {
      // Run the schedulers in dedicated child processes so their DB
      // polling / cron ticks never block the HTTP event loop.
      const scheduledJobWorker = spawnWorker('scheduledJobWorker');
      backgroundWorkers.push(scheduledJobWorker);
      backgroundWorkers.push(spawnWorker('groupingWorker'));
      // Expose the worker handle so HTTP routes (e.g. POST /:id/run-now)
      // can dispatch immediate executions into the worker process instead
      // of running them in-process and blocking the event loop.
      setScheduledJobWorker(scheduledJobWorker);
    }
  } catch (err) {
    logger.error('Failed to start server due to DB error.', { error: err });
    process.exit(1);
  }
}

start();

async function stopBackgroundWorkers(): Promise<void> {
  if (!backgroundWorkers.length) return;
  logger.info('Stopping background workers...', { count: backgroundWorkers.length });
  setScheduledJobWorker(null);
  await Promise.allSettled(backgroundWorkers.map((w) => w.stop()));
}

let shuttingDown = false;
function gracefulShutdown(signal: NodeJS.Signals) {
  if (shuttingDown) return;
  shuttingDown = true;
  logger.info(`Received ${signal}. Starting graceful shutdown...`);

  // HTTP close waits for active sockets, including long-lived chat clients.
  // Bound shutdown so a restart cannot leave the old daemon holding its port.
  const deadline = setTimeout(() => {
    logger.error('Daemon shutdown deadline exceeded; exiting.');
    process.exit(1);
  }, 10_000);
  const workersStopped = stopBackgroundWorkers();
  for (const client of agentSockets?.clients ?? []) client.close(1001, 'Daemon restarting');
  const socketDeadline = setTimeout(() => {
    for (const client of agentSockets?.clients ?? []) client.terminate();
  }, 1_000);
  agentSockets?.close();

  const finish = (code: number) => {
    void Promise.all([workersStopped, waitForAgentCheckpoints()]).finally(() => {
      clearTimeout(deadline);
      clearTimeout(socketDeadline);
      process.exit(code);
    });
  };

  if (!server) {
    logger.info('Server was not started or already closed. Exiting process.');
    finish(0);
    return;
  }

  server.close((err) => {
    if (err) {
      logger.error('Error during HTTP server shutdown.', { error: err });
      finish(1);
      return;
    }

    logger.info('HTTP server closed. Exiting process.');
    finish(0);
  });
}

process.on('SIGINT', () => gracefulShutdown('SIGINT'));
process.on('SIGTERM', () => gracefulShutdown('SIGTERM'));
