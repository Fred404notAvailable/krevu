import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { MemoryRouter } from 'react-router';
import { ApiContext } from '../../api';
import { createMockApi } from '../../api/mock';
import { memoryStore } from '../../api/mock/storage';
import { SettingsPage } from '../settings/SettingsPage';
import { RunPanel } from './RunPanel';
import { emptyRun, reduceRun } from '../runs/runView';
import type { Current } from './useCurrent';

describe('Project notes (Phase 8 Step 1)', () => {
  it('shows Project notes used in the RunPanel when run.started carries projectNotes', () => {
    const api = createMockApi({ store: memoryStore() });
    let view = emptyRun('run_1');
    view = reduceRun(view, {
      contractVersion: 1,
      type: 'run.started',
      runId: 'run_1',
      at: '2026-12-06T12:00:00.000Z',
      payload: {
        chatId: 'chat_1',
        projectId: 'prj_1',
        prompt: 'Build API',
        projectNotes: {
          sizeBytes: 128,
          preview: '# Notes\nUse strict mode.',
          truncated: false,
        },
      },
    });
    const cur: Current = {
      project: undefined,
      chat: undefined,
      runId: 'run_1',
      view,
      files: [],
      file: () => undefined,
      readOnly: false,
      write: () => {},
    };

    const html = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <RunPanel cur={cur} />
        </ApiContext.Provider>
      </MemoryRouter>,
    );

    expect(html).toContain('data-testid="project-notes-used"');
    expect(html).toContain('Project notes used');
    expect(html).toContain('128 B');
    expect(html).toContain('Use strict mode.');
  });

  it('drafts KREVU.md without saving until saveNotes is called, and renders the Settings section', async () => {
    const api = createMockApi({ store: memoryStore() });
    const proj = await api.projects.addDemo();
    api.settings.update({ projectId: proj.id });

    expect((await api.projects.notes(proj.id)).exists).toBe(false);
    const draft = await api.projects.draftNotes(proj.id);
    expect(draft.content).toContain('# Project Notes');
    expect((await api.projects.notes(proj.id)).exists).toBe(false);

    const saved = await api.projects.saveNotes(proj.id, draft.content);
    expect(saved.exists).toBe(true);
    expect((await api.projects.notes(proj.id)).content).toBe(draft.content);

    const html = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <SettingsPage />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(html).toContain('Project notes (KREVU.md)');
    expect(html).toContain('data-testid="project-notes-editor"');
  });
});
