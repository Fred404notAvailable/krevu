import { execFileSync } from 'node:child_process';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { defineConfig } from '@playwright/test';

/**
 * The key end-to-end tests against the real backend: the C# API (which starts the
 * Python worker: the LangGraph engine, the real agents on the scripted model, the
 * Developer and QA in the Docker sandbox) and the web app built with VITE_API=real.
 * Needs Docker: without it every test skips (KREVU_E2E_DOCKER=0). A fresh data folder and a
 * small fixed vault (worker/tests/make_vault.py) per run; nothing is written to
 * %LOCALAPPDATA%\Krevu and the real vault is not read.
 *
 *   npx playwright test -c playwright.real.config.ts
 */
// No test may reach the real model: the API and the worker started below never see a key.
delete process.env.KREVU_DEEPSEEK_API_KEY;

const WEB = 4181;
const API = 5318;
process.env.KREVU_E2E_DATA ??= path.join(os.tmpdir(), `krevu-e2e-${process.pid}-${Date.now()}`);
const VAULT = path.join(process.env.KREVU_E2E_DATA, 'vault');
// The teardown stops unfinished runs through the API before it removes their sandboxes.
process.env.KREVU_E2E_API = `http://127.0.0.1:${API}`;
if (!process.env.KREVU_E2E_VAULT_READY) {
  execFileSync(path.resolve('../worker/.venv/Scripts/python.exe'), [path.resolve('../worker/tests/make_vault.py'), VAULT]);
  process.env.KREVU_E2E_VAULT_READY = '1';
}
// Test 15 (Phase 5): the auth task writes a shell command built from input, which the real Semgrep scan
// finds (critical); the security fix round writes the clean file back. Built from the demo story, so the
// product's own default demo stays clean.
const STORY = JSON.parse(readFileSync(path.resolve('../contracts/demo-story.json'), 'utf8')) as { files: Record<string, string> };
const AUTH = STORY.files['src/auth.ts'];
const INJECTED = `${AUTH}
import { exec } from 'node:child_process';

/** Writes a line to the audit log. */
export function audit(user: string) {
  exec(\`echo \${user} >> audit.log\`);
}
`;
const write = (p: string, content: string) => ({ tool_calls: [{ name: 'fs_write', arguments: { path: p, content } }] });
const done = (summary: string) => ({ tool_calls: [{ name: 'finish', arguments: { summary } }] });
const MODEL_SCRIPT = path.join(process.env.KREVU_E2E_DATA, 'model-script.json');
mkdirSync(process.env.KREVU_E2E_DATA, { recursive: true });
writeFileSync(MODEL_SCRIPT, JSON.stringify({
  'developer/task:auth': [write('src/auth.ts', INJECTED), done('Token signing, requireAuth and an audit log written.')],
  'developer/secfix': [write('src/auth.ts', AUTH), done('The audit log no longer runs a shell command.')],
}));

// The graph engine's Developer and QA run in Docker (docs/sandbox.md): without it every test here skips, and says so.
if (process.env.KREVU_E2E_DOCKER === undefined) {
  try {
    execFileSync('docker', ['version', '--format', '{{.Server.Version}}'], { stdio: 'ignore', timeout: 20_000 });
    process.env.KREVU_E2E_DOCKER = '1';
  } catch {
    process.env.KREVU_E2E_DOCKER = '0';
  }
}

export default defineConfig({
  testDir: 'e2e-real',
  // Playwright kills the API at the end, before it can remove its sandboxes: the teardown does it.
  globalTeardown: './e2e-real/teardown.ts',
  timeout: 90_000,
  expect: { timeout: 15_000 },
  fullyParallel: false,
  workers: 1,
  reporter: [['list'], ['json', { outputFile: 'test-results/e2e-real-results.json' }]],
  outputDir: 'test-results/real',
  use: {
    baseURL: `http://localhost:${WEB}`,
    channel: 'chrome',
    viewport: { width: 1440, height: 900 },
    trace: 'retain-on-failure',
  },
  webServer: [
    {
      command: 'dotnet run --project ../api/Krevu.Api',
      url: `http://127.0.0.1:${API}/health`,
      reuseExistingServer: false,
      timeout: 120_000,
      env: {
        KREVU_API_PORT: String(API),
        KREVU_DATA_DIR: process.env.KREVU_E2E_DATA,
        KREVU_ALLOWED_ORIGINS: `http://localhost:${WEB},http://127.0.0.1:${WEB}`,
        // The worker plays the mock's script at this fraction of its pace.
        KREVU_WORKER_SPEED: '0.3',
        KREVU_WORKER_ENGINE: 'graph',
        KREVU_MODEL: 'scripted',
        KREVU_MODEL_SCRIPT: MODEL_SCRIPT,
        KREVU_VAULT_DIR: VAULT,
        // Secrets in memory: the tests never touch Windows Credential Manager.
        Krevu__SecretStore: 'memory',
      },
    },
    {
      command: `npx vite build --outDir dist-real && npx vite preview --outDir dist-real --port ${WEB} --strictPort`,
      url: `http://localhost:${WEB}/login`,
      reuseExistingServer: false,
      timeout: 120_000,
      env: { VITE_API: 'real', KREVU_API_URL: `http://127.0.0.1:${API}` },
    },
  ],
});
