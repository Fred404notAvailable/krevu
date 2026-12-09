import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it, vi } from 'vitest';
import { MemoryRouter } from 'react-router';
import { ApiContext } from '../../api';
import { createMockApi } from '../../api/mock';
import { memoryStore } from '../../api/mock/storage';
import { TemplatesSection } from '../settings/TemplatesSection';
import { PromptBox } from './PromptBox';
import { appendRequirementsAndStack, PROJECT_BLUEPRINTS } from './blueprints';
import { TemplatesDialog } from './TemplatesDialog';
import { activeSlashQuery, extractPlaceholders, fillTemplate } from './templates';

describe('task templates & slash commands (Phase 8 Step 4)', () => {
  it('extracts and fills named placeholders without executing anything', () => {
    const body = 'Write tests for {file} checking {behavior} in {file}.';
    expect(extractPlaceholders(body)).toEqual(['file', 'behavior']);
    expect(fillTemplate(body, { file: 'src/auth.ts', behavior: '401 errors' })).toBe(
      'Write tests for src/auth.ts checking 401 errors in src/auth.ts.',
    );
    expect(activeSlashQuery('/rest', 5)).toEqual({ start: 0, query: 'rest' });
    expect(activeSlashQuery('Use /fix-test', 13)).toEqual({ start: 4, query: 'fix-test' });
    expect(activeSlashQuery('src/server.ts', 13)).toBeNull();
  });

  it('ships 6 built-ins, hides built-ins without deleting, saves custom templates, and never auto-submits PromptBox', async () => {
    const api = createMockApi({ store: memoryStore() });
    const builtIns = api.templates.list();
    expect(builtIns).toHaveLength(6);
    expect(builtIns.every((t) => t.builtIn && !t.hidden)).toBe(true);

    // Built-ins cannot be deleted, only hidden.
    await expect(api.templates.remove('rest-endpoint')).rejects.toThrow(/hide/i);
    await api.templates.update('rest-endpoint', { hidden: true });
    expect(api.templates.list().find((t) => t.id === 'rest-endpoint')?.hidden).toBe(true);

    const custom = await api.templates.create({
      slash: 'security-audit',
      title: 'Audit auth',
      body: 'Audit {file} for auth issues.',
    });
    expect(custom.builtIn).toBe(false);
    expect(custom.placeholders).toEqual(['file']);

    const settingsHtml = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}><TemplatesSection /></ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(settingsHtml).toContain('data-testid="templates-section"');
    expect(settingsHtml).toContain('/security-audit');
    expect(settingsHtml).toContain('Hidden');

    const submitSpy = vi.fn().mockResolvedValue(true);
    const boxHtml = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <PromptBox label="Prompt" placeholder="Ask..." submitLabel="Start" onSubmit={submitSpy} />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(boxHtml).toContain('/ for templates');
    expect(submitSpy).not.toHaveBeenCalled();

    await api.templates.remove(custom.id);
    expect(api.templates.list()).toHaveLength(6);
  });

  it('provides categorized Web/App/Backend blueprints for both Guided and Technical levels', () => {
    const categories = new Set(PROJECT_BLUEPRINTS.map((b) => b.category));
    expect(categories).toEqual(new Set(['web', 'app', 'backend', 'devops']));

    const webBp = PROJECT_BLUEPRINTS.find((b) => b.id === 'bp-website');
    if (!webBp) throw new Error('Expected bp-website');

    const guidedPrompt = webBp.buildPrompt({ topic: 'Kanniyakumari Tourism', style: 'Modern dark with light-mode toggle' }, 'beginner');
    expect(guidedPrompt).toContain('Kanniyakumari Tourism');
    expect(guidedPrompt).toContain('index.html entrypoint');

    const proPrompt = webBp.buildPrompt({ topic: 'Kanniyakumari Tourism', stack: 'React + Vite + TypeScript' }, 'technical');
    expect(proPrompt).toContain('React + Vite + TypeScript');
    expect(PROJECT_BLUEPRINTS.every((b) => b.defaultSpecs.techStack && b.defaultSpecs.systemRequirements)).toBe(true);
    const modified = appendRequirementsAndStack(
      guidedPrompt,
      'Next.js 15 + Tailwind CSS',
      'Node.js 22+, mobile viewport 390px+, Docker ready',
    );
    expect(modified).toContain('Tech stack: Next.js 15 + Tailwind CSS.');
    expect(modified).toContain('System requirements: Node.js 22+, mobile viewport 390px+, Docker ready.');
    expect(TemplatesDialog).toBeTypeOf('function');
  });
});
