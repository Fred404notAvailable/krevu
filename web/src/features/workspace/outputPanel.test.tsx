import { renderToStaticMarkup } from 'react-dom/server';
import { MemoryRouter } from 'react-router';
import { describe, expect, it } from 'vitest';
import { ApiContext } from '../../api';
import { createMockApi } from '../../api/mock';
import { memoryStore } from '../../api/mock/storage';
import { buildMockWebFiles } from '../../api/mock/webShowcase';
import { emptyRun } from '../runs/runView';
import { PreviewPanel } from './PreviewPanel';
import { buildShowcaseHtml } from './showcase';
import type { Current } from './useCurrent';

describe('buildShowcaseHtml', () => {
  it('inlines relative stylesheets and scripts and injects console bridge', () => {
    const out = buildShowcaseHtml([
      {
        path: 'index.html',
        content: '<!doctype html><html><head><link rel="stylesheet" href="./styles.css"></head><body><h1>Hi</h1><script src="app.js"></script></body></html>',
      },
      { path: 'styles.css', content: 'body { color: white; }' },
      { path: 'app.js', content: 'console.log("hello showcase");' },
    ], 'tok-1');

    expect(out.entry).toBe('index.html');
    expect(out.html).toContain('<style>\nbody { color: white; }\n</style>');
    expect(out.html).toContain('<script>\nconsole.log("hello showcase");\n</script>');
    expect(out.html).toContain('krevu-showcase');
    expect(out.html).toContain('tok-1');
  });

  it('returns null html when no HTML entrypoint exists', () => {
    const out = buildShowcaseHtml([{ path: 'src/main.py', content: 'print(1)' }]);
    expect(out.entry).toBeNull();
    expect(out.html).toBeNull();
  });

  it('builds a runnable escaped HTML showcase from a mock web prompt', () => {
    const files = buildMockWebFiles('Create a simple toursim website on <kanniyakumari>');
    const out = buildShowcaseHtml(files, 'tok-web');

    expect(files.map((f) => f.path)).toEqual(['index.html', 'styles.css', 'app.js']);
    expect(out.entry).toBe('index.html');
    expect(out.html).toContain('&lt;kanniyakumari&gt;');
    expect(out.html).toContain('<style>');
    expect(out.html).toContain('krevu-showcase');
  });

  it('renders the static showcase frame in PreviewPanel even when finished', () => {
    const api = createMockApi({ store: memoryStore() });
    const webFiles = buildMockWebFiles('Create a tourism website on kanniyakumari').map((f) => ({
      ...f,
      changed: true,
      original: null,
      previous: null,
    }));
    const cur: Current = {
      project: undefined,
      chat: undefined,
      runId: 'run_done_site',
      view: {
        ...emptyRun('run_done_site'),
        status: 'done',
        finished: { filesChanged: 3, testsPassing: 5, testsTotal: 5, cost: 0.3, durationMs: 1000 },
      },
      files: webFiles,
      file: (p) => webFiles.find((f) => f.path === p),
      readOnly: false,
      write: () => {},
    };

    const html = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <PreviewPanel cur={cur} />
        </ApiContext.Provider>
      </MemoryRouter>,
    );

    expect(html).toContain('data-testid="site-showcase-frame"');
    expect(html).toContain('Static showcase (index.html)');
    expect(html).not.toContain('sandbox preview is closed');
  });
});
