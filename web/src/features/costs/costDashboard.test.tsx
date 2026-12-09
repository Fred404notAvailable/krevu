import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { MemoryRouter } from 'react-router';
import { ApiContext } from '../../api';
import { createMockApi } from '../../api/mock';
import { memoryStore } from '../../api/mock/storage';
import { seedDemoData } from '../../api/mock/demoData';
import { CostDashboardView } from './CostsPage';
import { buildCostDashboard, weekStartIso } from './costDashboard';

describe('cost dashboard (Phase 8 Step 6)', () => {
  it('computes totals equal to trace sums, preserves pre-split total-only runs, caps last 10 runs, and formats USD + optional INR', async () => {
    const api = createMockApi({ store: memoryStore() });
    // Seed 5 demo runs (includes legacy pre-split run at t - 12 days).
    seedDemoData({
      engine: api.engine,
      chats: api.chats as unknown as Parameters<typeof seedDemoData>[0]['chats'],
      projects: api.projects as unknown as Parameters<typeof seedDemoData>[0]['projects'],
      settings: api.settings,
      now: () => Date.UTC(2026, 11, 6, 12, 0, 0),
    });
    api.settings.addModelKey('DeepSeek', 'sk-test-123');
    const projId = api.settings.get().projectId!;

    // Add 4 more completed runs with split data (total 9 runs <= 10 so legacy pre-split run is visible in Last 10 runs too).
    for (let i = 0; i < 4; i++) {
      const chat = await api.chats.create({ projectId: projId, prompt: `Extra task ${i}` });
      const started = await api.runs.start({ chatId: chat.id, prompt: `Extra task ${i}` });
      expect(started.ok).toBe(true);
      if (started.ok) {
        api.engine.fastForward(started.runId, (s) => s.phase === 'done', () => 'approve', Date.UTC(2026, 11, 6, 13, i, 0));
        api.engine.enrichTokenSplit(started.runId);
      }
    }

    const runs = api.runs.list();
    expect(runs.length).toBe(9);
    const entries = await Promise.all(runs.map(async (run) => ({ run, trace: await api.runs.trace(run.id) })));

    const dash = buildCostDashboard(entries);
    const sumTraceCosts = Math.round(entries.reduce((s, e) => s + e.trace.totals.cost, 0) * 1e6) / 1e6;
    const sumAgentCosts = Math.round(dash.byAgent.reduce((s, a) => s + a.cost, 0) * 1e6) / 1e6;
    const sumWeekCosts = Math.round(dash.byWeek.reduce((s, w) => s + w.cost, 0) * 1e6) / 1e6;
    expect(dash.totalCost).toBeCloseTo(sumTraceCosts, 5);
    expect(dash.totalCost).toBeCloseTo(sumAgentCosts, 5);
    expect(dash.totalCost).toBeCloseTo(sumWeekCosts, 5);
    expect(dash.last10Runs).toHaveLength(9);
    expect(dash.legacyRunCount).toBe(1);
    expect(dash.splitRunCount).toBe(8);
    expect(weekStartIso('2026-12-06T12:00:00.000Z')).toBe('2026-11-30');

    // Old pre-split run shows total only, without INR when rate absent.
    const htmlUsdOnly = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <CostDashboardView entries={entries} />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(htmlUsdOnly).toContain('total only');
    expect(htmlUsdOnly).not.toContain('₹');

    // With INR rate configured, INR also renders alongside USD.
    const htmlWithInr = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <CostDashboardView entries={entries} inrRate={85} />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(htmlWithInr).toContain('₹');
    expect(htmlWithInr).toContain('85/USD');

    // Also verify Last 10 runs caps at 10 when >10 runs exist.
    const extraTwo = [...entries, ...entries.slice(0, 3)];
    expect(buildCostDashboard(extraTwo).last10Runs).toHaveLength(10);
  });
});
