import { describe, expect, it } from 'vitest';
import { buildShowcaseHtml } from './showcase';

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
});
