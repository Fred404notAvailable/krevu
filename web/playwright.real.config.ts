import { execFileSync } from 'node:child_process';
import os from 'node:os';
import path from 'node:path';
import { defineConfig } from '@playwright/test';

/**
 * The key end-to-end tests against the real backend: the C# API (which starts the
 * Python worker: the LangGraph engine, the real Prompt Optimizer and Architect on the
 * scripted model) and the web app built with VITE_API=real. A fresh data folder and a
 * small fixed vault (worker/tests/make_vault.py) per run; nothing is written to
 * %LOCALAPPDATA%\Krevu and the real vault is not read.
 *
 *   npx playwright test -c playwright.real.config.ts
 */
const WEB = 4181;
const API = 5318;
process.env.KREVU_E2E_DATA ??= path.join(os.tmpdir(), `krevu-e2e-${process.pid}-${Date.now()}`);
const VAULT = path.join(process.env.KREVU_E2E_DATA, 'vault');
if (!process.env.KREVU_E2E_VAULT_READY) {
  execFileSync(path.resolve('../worker/.venv/Scripts/python.exe'), [path.resolve('../worker/tests/make_vault.py'), VAULT]);
  process.env.KREVU_E2E_VAULT_READY = '1';
}

export default defineConfig({
  testDir: 'e2e-real',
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
