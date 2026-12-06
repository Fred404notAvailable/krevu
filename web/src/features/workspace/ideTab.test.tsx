import { renderToStaticMarkup } from 'react-dom/server';
import { MemoryRouter } from 'react-router';
import { describe, expect, it } from 'vitest';
import { ApiContext } from '../../api';
import { createMockApi } from '../../api/mock';
import { memoryStore } from '../../api/mock/storage';
import { SettingsPage } from '../settings/SettingsPage';
import { EditorPane } from './EditorPane';
import { IdePanel } from './IdePanel';
import type { Current } from './useCurrent';

function makeCurrent(): Current {
  const f = { path: 'src/index.ts', content: 'export const x = 2;\n', original: 'export const x = 1;\n', previous: null, changed: true, changedBy: 'developer' as const };
  return {
    chat: undefined,
    project: undefined,
    runId: null,
    view: null,
    files: [f],
    file: () => f,
    readOnly: false,
    write: () => {},
  };
}

describe('Workspace IDE tab and Settings toggle (Part B Step 3)', () => {
  it('defaults IDE ghost-text completion to off and renders Settings toggle', () => {
    const api = createMockApi({ store: memoryStore() });
    expect(api.settings.get().ideCompletionEnabled).toBe(false);

    const htmlOff = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <SettingsPage />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(htmlOff).toContain('IDE ghost-text completion');
    expect(htmlOff).toContain('Off');

    api.settings.update({ ideCompletionEnabled: true });
    expect(api.settings.get().ideCompletionEnabled).toBe(true);
  });

  it('renders IDE tab in Workspace EditorPane alongside Monaco Plan, Editor, and Diff', () => {
    const api = createMockApi({ store: memoryStore() });
    const paneHtml = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <EditorPane cur={makeCurrent()} />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(paneHtml).toContain('>IDE<');
    expect(paneHtml).toContain('>Plan<');
    expect(paneHtml).toContain('>Editor<');
    expect(paneHtml).toContain('>Diff (1)<');

    const panelHtml = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <IdePanel cur={makeCurrent()} />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(panelHtml).toContain('VS Code, running in the sandbox. Edits the sandbox copy.');
  });
});
