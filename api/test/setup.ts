import fs from 'fs';
import os from 'os';
import path from 'path';
import { afterAll } from 'vitest';

// A fresh directory for every test file/worker. Never trust inherited paths,
// credentials, or a developer's .env. Explicit disposable PostgreSQL fixtures
// use SKILLS_TEST_PG_* themselves; they never use the application DATABASE_URL.
const root = fs.mkdtempSync(path.join(os.tmpdir(), 'omnikey-api-test-'));
fs.writeFileSync(path.join(root, 'config.json'), '{}');
Object.assign(process.env, {
  NODE_ENV: 'test',
  OMNIKEY_TEST_ROOT: root,
  OMNIKEY_CONFIG_PATH: path.join(root, 'config.json'),
  SQLITE_PATH: path.join(root, 'database.sqlite'),
  OMNIKEY_USAGE_OUTBOX_DIR: path.join(root, 'usage-outbox'),
  IS_SELF_HOSTED: 'true',
  BLOCK_SAAS: 'false',
  DATABASE_URL: '',
  AI_PROVIDER: 'openai',
  OPENAI_API_KEY: 'sk-test-dummy',
  ANTHROPIC_API_KEY: '',
  GEMINI_API_KEY: '',
  NEMOTRON_API_KEY: '',
  NVIDIA_API_KEY: '',
  OPEN_MODEL_API_KEY: '',
});

afterAll(() => fs.rmSync(root, { recursive: true, force: true, maxRetries: 3 }));
