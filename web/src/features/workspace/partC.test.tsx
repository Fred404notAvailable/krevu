import { renderToStaticMarkup } from 'react-dom/server';
import { MemoryRouter } from 'react-router';
import { describe, expect, it } from 'vitest';
import { ApiContext } from '../../api';
import { createMockApi } from '../../api/mock';
import { memoryStore } from '../../api/mock/storage';
import { PreviewPanel } from './PreviewPanel';
import { ReplayRewindSection } from './ReplayRewindSection';
import type { Current } from './useCurrent';

function makeCur(): Current {
  return {
    project: undefined,
    chat: undefined,
    runId: 'run_c2_test',
    view: null,
    files: [],
    file: () => undefined,
    readOnly: false,
    write: () => {},
  };
}

describe('Part C Workspace UI essentials', () => {
  it('renders Live Preview with three width presets cleanly', () => {
    const api = createMockApi({ store: memoryStore() });
    const html = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <PreviewPanel cur={makeCur()} />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(html).toContain('Desktop (1280)');
    expect(html).toContain('Tablet (768)');
    expect(html).toContain('Mobile (390)');
    expect(html).toContain('Sandbox preview (authenticated proxy, no host port).');
  });

  it('renders Replay & rewind controls from stored run events', async () => {
    const api = createMockApi({ store: memoryStore() });
    const proj = await api.projects.addDemo();
    api.settings.update({ projectId: proj.id, costCap: 2 });
    api.settings.addModelKey('DeepSeek', 'sk-test-local-0000');
    const chat = await api.chats.create({ projectId: proj.id, prompt: 'Preview app' });
    const started = await api.runs.start({ chatId: chat.id, prompt: 'Preview app' });
    if (!started.ok) throw new Error('Expected run to start');
    const cur = { ...makeCur(), runId: started.runId };
    const html = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <ReplayRewindSection cur={cur} />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(html).toContain('data-testid="replay-rewind"');
    expect(html).toContain('Replay (');
  });
});
