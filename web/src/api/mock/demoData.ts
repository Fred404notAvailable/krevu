/**
 * Example chats for Settings → Developer → Reset demo data. They cover the
 * states a reviewer needs to see: Needs you, Done, Failed (healing exhausted),
 * Project folder missing and a long chat.
 */

import type { MockChats } from './mockChats.ts';
import type { MockProjects } from './mockProjects.ts';
import type { MockRunEngine, EngineState } from './mockRunEngine.ts';
import type { SettingsApi } from '../interfaces.ts';

const MIN = 60_000, HOUR = 60 * MIN, DAY = 24 * HOUR;

export function seedDemoData(d: { engine: MockRunEngine; chats: MockChats; projects: MockProjects; settings: SettingsApi; now: () => number }) {
  const { engine, chats, projects, settings } = d;
  const t = d.now();
  engine.clear();
  chats.clear();
  projects.clear();
  const demo = projects.addDemoNow();
  const old = projects.addMissing('old-api', '~/code/old-api');
  settings.update({ projectId: demo.id });

  const seed = (p: {
    prompt: string; title?: string; projectId: string; at: number;
    until: (s: EngineState) => boolean; exhausted?: boolean; extra?: Array<[role: 'user' | 'crew', text: string]>;
  }) => {
    const chat = chats.seed({
      title: p.title ?? p.prompt, projectId: p.projectId, createdAt: p.at, updatedAt: p.at, pinned: false, archived: false,
      messages: [{ id: `m_${p.at}`, role: 'user', text: p.prompt, at: p.at }], runIds: [],
    });
    const runId = engine.start({ chatId: chat.id, projectId: p.projectId, prompt: p.prompt }, p.at);
    chats.addRun(chat.id, runId, p.at);
    engine.overrides = p.exhausted ? { healingExhausted: true } : {};
    engine.fastForward(runId, p.until, (s) => (p.until(s) ? 'wait' : 'approve'), p.at + 1000);
    engine.overrides = {};
    let at = p.at + 50 * MIN;
    for (const [role, text] of p.extra ?? []) chats.appendAt(chat.id, { role, text }, (at += 2 * MIN));
    return { chat, runId };
  };

  const long: Array<[role: 'user' | 'crew', text: string]> = [];
  const asks = ['Rename invoice totals to amounts.', 'Move tax rules into their own file.', 'Add a test for zero-value invoices.', 'Keep the old export format for now.', 'Use integers for cents everywhere.', 'Explain the rounding change.'];
  for (let i = 0; i < 22; i++) {
    long.push(['user', asks[i % asks.length]]);
    long.push(['crew', `Done. ${i % 3 === 0 ? 'Tests still pass.' : 'I updated 2 files.'}`]);
  }

  const r1 = seed({ prompt: 'Refactor the billing module', projectId: demo.id, at: t - 9 * DAY, until: (s) => s.phase === 'done', extra: long });
  engine.enrichTokenSplit(r1.runId);
  const legacy = seed({ prompt: 'Rate limit the API', projectId: old.id, at: t - 12 * DAY, until: (s) => s.phase === 'done' });
  engine.stripTokenSplit(legacy.runId);
  const r3 = seed({ prompt: 'Add a webhook route', title: 'Add webhook route', projectId: demo.id, at: t - 3 * DAY, until: (s) => s.phase === 'handback', exhausted: true });
  engine.enrichTokenSplit(r3.runId);
  const r4 = seed({ prompt: 'Fix the login redirect', title: 'Fix login redirect', projectId: demo.id, at: t - DAY - 2 * HOUR, until: (s) => s.phase === 'done' });
  engine.enrichTokenSplit(r4.runId);
  const r5 = seed({ prompt: 'Build a REST API with auth', title: 'REST API with auth', projectId: demo.id, at: t - 25 * MIN, until: (s) => s.phase === 'plan-gate' });
  engine.enrichTokenSplit(r5.runId);
}
