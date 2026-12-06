import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { MemoryRouter } from 'react-router';
import { ApiContext } from '../../api';
import { createMockApi } from '../../api/mock';
import { mentionPathProblem } from '../../api/mock/mockProjects';
import { memoryStore } from '../../api/mock/storage';
import { activeMentionQuery, extractMentions } from './mentions';
import { RunPanel } from './RunPanel';
import { emptyRun, reduceRun } from '../runs/runView';
import type { Current } from './useCurrent';

describe('@ file mentions (Phase 8 Step 2)', () => {
  it('extracts mentions while ignoring emails and detects unsafe paths', () => {
    expect(extractMentions('Email user@example.com about @src/server.ts and @src')).toEqual(['src/server.ts', 'src']);
    expect(activeMentionQuery('Look at @src/se', 15)).toEqual({ start: 8, query: 'src/se' });
    expect(activeMentionQuery('user@ex', 7)).toBeNull();
    expect(mentionPathProblem('../secret.txt')).toContain('..');
    expect(mentionPathProblem('.env')).toContain('secret');
    expect(mentionPathProblem('id.pem')).toContain('secret');
    expect(mentionPathProblem('src/server.ts')).toBeNull();
  });

  it('skips secrets, binaries and node_modules in searchFiles and stores hash-only refs on run.started', async () => {
    const api = createMockApi({ store: memoryStore() });
    const proj = await api.projects.addDemo();
    api.settings.addModelKey('DeepSeek', 'sk-test-123');
    api.projects.writeFile(proj.id, '.env', 'SECRET=1');
    api.projects.writeFile(proj.id, 'private.key', 'KEY');
    api.projects.writeFile(proj.id, 'node_modules/pkg/index.js', 'x');
    api.projects.writeFile(proj.id, 'img/logo.png', 'png');

    const res = await api.projects.searchFiles(proj.id, '');
    const paths = res.entries.map((e) => e.path);
    expect(paths).toContain('src');
    expect(paths).toContain('src/server.ts');
    expect(paths).not.toContain('.env');
    expect(paths).not.toContain('private.key');
    expect(paths).not.toContain('img/logo.png');
    expect(paths.some((p) => p.includes('node_modules'))).toBe(false);

    const chat = await api.chats.create({ projectId: proj.id, prompt: 'Check @src/server.ts' });
    await expect(api.runs.start({ chatId: chat.id, prompt: 'Read @.env', mentions: ['.env'] })).rejects.toThrow(/secret/i);

    const started = await api.runs.start({ chatId: chat.id, prompt: 'Check @src/server.ts', mentions: ['src/server.ts', 'src'] });
    expect(started.ok).toBe(true);
    if (!started.ok) return;

    const events = api.runs.events(started.runId);
    const runStarted = events[0];
    expect(runStarted.type).toBe('run.started');
    if (runStarted.type !== 'run.started') return;
    expect(runStarted.payload.mentions).toHaveLength(2);
    expect(runStarted.payload.mentions?.[0].sha256).toBeTruthy();

    let view = emptyRun(started.runId);
    view = reduceRun(view, runStarted);
    const cur: Current = {
      project: proj, chat: undefined, runId: started.runId, view, files: [], file: () => undefined, readOnly: false, write: () => {},
    };
    const html = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}><RunPanel cur={cur} /></ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(html).toContain('data-testid="run-mentions"');
    expect(html).toContain('@src/server.ts');
    expect(html).toContain('@src/');
  });
});
