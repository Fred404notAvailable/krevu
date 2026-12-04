/**
 * The in-memory mock backend. Only src/main.tsx and tests import this file;
 * screens use the interfaces through useApi().
 */

import { buildTrace } from '../../features/runs/trace';
import type { Api, RunsApi } from '../interfaces.ts';
import { createMockAuth } from './mockAuth.ts';
import { createMockChats } from './mockChats.ts';
import { createMockProjects } from './mockProjects.ts';
import { MockRunEngine } from './mockRunEngine.ts';
import { createMockSettings } from './mockSettings.ts';
import { localStore, type KeyValueStore } from './storage.ts';
import { seedDemoData } from './demoData.ts';

export interface MockApiOptions {
  store?: KeyValueStore;
  authDelayMs?: number;
  dockerDelayMs?: number;
  /** Multiplies every simulated step duration. Defaults to the `dev.speed` value in storage, or 1. */
  speed?: () => number;
  schedule?: (fn: () => void, ms: number) => unknown;
  cancel?: (h: unknown) => void;
  now?: () => number;
}

export interface MockApi extends Api {
  engine: MockRunEngine;
}

export function createMockApi(opts: MockApiOptions = {}): MockApi {
  const store = opts.store ?? localStore();
  const now = opts.now ?? (() => Date.now());
  const projects = createMockProjects(store);
  // The engine and the chats need each other: chats show a run's status, runs post crew messages.
  let engine: MockRunEngine | null = null;
  const chats = createMockChats(store, { run: (id) => engine?.summary(id), project: (id) => projects.get(id), now });
  const settings = createMockSettings(store, {
    dockerDelayMs: opts.dockerDelayMs,
    onReset: () => seedDemoData({ engine: engine as MockRunEngine, chats, projects, settings, now }),
  });
  engine = new MockRunEngine({
    store,
    settings: () => settings.get(),
    baseFile: (projectId, path) => projects.baseFile(projectId, path),
    say: (chatId, text, at) => chats.appendAt(chatId, { role: 'crew', text }, at),
    now,
    speed: opts.speed ?? (() => store.get<number>('dev.speed', 1)),
    schedule: opts.schedule,
    cancel: opts.cancel,
  });
  const eng = engine;
  eng.changed.on(() => chats.notify());

  // Approving the review keeps the changes in the project.
  const keepChanges = (runId: string) => {
    const s = eng.state(runId);
    if (s?.phase === 'done') for (const [path, content] of Object.entries(s.files)) projects.writeFile(s.projectId, path, content);
  };

  const runs: RunsApi = {
    async start({ chatId, prompt }) {
      const st = settings.get();
      const chat = chats.get(chatId);
      if (st.dev.dockerDown) return { ok: false, reason: 'docker' };
      if (st.dev.noModelKey || st.modelKeys.length === 0) return { ok: false, reason: 'no-key' };
      if (st.dev.modelApiOffline) return { ok: false, reason: 'offline' };
      if (!chat || chat.folderMissing) return { ok: false, reason: 'folder-missing' };
      const runId = eng.start({ chatId, projectId: chat.projectId, prompt });
      chats.addRun(chatId, runId);
      return { ok: true, runId };
    },
    get: (id) => eng.summary(id),
    list: () => eng.ids().map((id) => eng.summary(id)).filter((r) => r !== undefined).sort((a, b) => Date.parse(b.startedAt) - Date.parse(a.startedAt)),
    events: (id) => eng.events(id),
    subscribe: (id, cb) => eng.subscribe(id, cb),
    subscribeAll: (cb) => eng.changed.on(cb),
    approve: (id, gateId, edited) => { eng.approve(id, gateId, edited); keepChanges(id); },
    reject: (id, gateId, reason) => eng.reject(id, gateId, reason),
    pause: (id) => eng.pause(id),
    resume: (id) => eng.resume(id),
    stop: (id) => eng.stop(id),
    stopHealing: (id) => eng.stopHealing(id),
    retryWithHint: (id, hint) => eng.retryWithHint(id, hint),
    rollBack: (id) => eng.rollBack(id),
    userEdit: (id, path, content) => eng.userEdit(id, path, content),
    steer: (id, text) => eng.steer(id, text),
    raiseCap: (id, by) => eng.raiseCap(id, by),
    // The mock's trace is built from its events by the same rules as the API's (features/runs/trace.ts).
    trace: async (id) => buildTrace(id, eng.summary(id)?.phase ?? 'planning', eng.events(id)),
    audit: async (id) => ({
      runId: id, exportedAt: new Date(now()).toISOString(),
      entries: eng.events(id).filter((e) => e.type === 'tool.requested').map((e) => {
        const p = e.payload as { requestId: string; agent: string; subagent?: string; tool: string; arguments?: Record<string, unknown> };
        return {
          at: e.at, requestId: p.requestId, agent: p.agent, ...(p.subagent ? { subagent: p.subagent } : {}), tool: p.tool,
          decision: 'allowed' as const, reason: 'A file the plan lists for this task.',
          arguments: typeof p.arguments?.path === 'string' ? { path: p.arguments.path } : {},
        };
      }),
      acknowledged: eng.events(id).filter((e) => e.type === 'gate.resolved').flatMap((e) => (e.payload as { acknowledged?: { id: string; reason: string }[] }).acknowledged ?? []),
    }),
  };

  return {
    auth: createMockAuth(store, { delayMs: opts.authDelayMs }),
    settings,
    projects,
    chats,
    runs,
    engine: eng,
  };
}
