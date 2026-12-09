import type { SaveTaskTemplateRequest, TaskTemplate } from '../types.ts';
import type { TemplatesApi } from '../interfaces.ts';
import { Emitter, uid, type KeyValueStore } from './storage.ts';

const BUILT_INS: ReadonlyArray<Omit<TaskTemplate, 'placeholders' | 'builtIn' | 'hidden'>> = [
  {
    id: 'rest-endpoint', slash: 'rest-endpoint', title: 'Add a REST endpoint',
    description: 'Create a new HTTP endpoint with validation and tests.',
    body: 'Add a REST endpoint for {resource} in {file} with input validation, error handling, and tests.',
  },
  {
    id: 'page-form', slash: 'page-form', title: 'Add a form to a page',
    description: 'Add an accessible form with validation and tests.',
    body: 'Add a form to {page} in {file} with accessible labels, client validation, and tests.',
  },
  {
    id: 'fix-test', slash: 'fix-test', title: 'Fix a failing test',
    description: 'Diagnose a failing test without weakening assertions.',
    body: 'Diagnose and fix the failing test in {file} without relaxing assertions, then run the test suite to verify.',
  },
  {
    id: 'write-tests', slash: 'write-tests', title: 'Write tests for a file',
    description: 'Add unit and edge-case tests for an existing module.',
    body: 'Write unit and edge-case tests for {file} covering normal behavior and boundary conditions.',
  },
  {
    id: 'refactor-fn', slash: 'refactor-fn', title: 'Refactor a function',
    description: 'Simplify a function while preserving behavior.',
    body: 'Refactor {function} in {file} to improve clarity and reduce nesting without changing behavior.',
  },
  {
    id: 'add-readme', slash: 'add-readme', title: 'Add a README',
    description: 'Document setup, commands, and tests for the project.',
    body: 'Write a clear README.md for {project} documenting setup, configuration, commands, and tests.',
  },
];

const PLACEHOLDER = /\{([a-zA-Z_][a-zA-Z0-9_]{0,31})\}/g;

function extractPlaceholders(body: string): string[] {
  const seen = new Set<string>();
  for (const m of body.matchAll(PLACEHOLDER)) seen.add(m[1]);
  return [...seen];
}

interface StoredTemplates {
  custom: TaskTemplate[];
  builtInOverrides: TaskTemplate[];
  hiddenBuiltIns: string[];
}

export function createMockTemplates(store: KeyValueStore): TemplatesApi {
  const KEY = 'templates.v1';
  const changed = new Emitter();

  const read = (): StoredTemplates =>
    store.get<StoredTemplates>(KEY, { custom: [], builtInOverrides: [], hiddenBuiltIns: [] });

  const write = (next: StoredTemplates) => {
    store.set(KEY, next);
    changed.emit();
  };

  const merged = (): TaskTemplate[] => {
    const s = read();
    const hidden = new Set(s.hiddenBuiltIns);
    const ovs = new Map(s.builtInOverrides.map((t) => [t.id, t]));
    const list: TaskTemplate[] = BUILT_INS.map((b) => {
      const ov = ovs.get(b.id);
      const body = ov?.body ?? b.body;
      return {
        id: b.id,
        slash: ov?.slash ?? b.slash,
        title: ov?.title ?? b.title,
        description: ov?.description ?? b.description,
        body,
        placeholders: extractPlaceholders(body),
        builtIn: true,
        hidden: hidden.has(b.id),
      };
    });
    for (const c of s.custom) {
      list.push({ ...c, placeholders: extractPlaceholders(c.body), builtIn: false });
    }
    return list;
  };

  return {
    list: merged,
    async create(req: SaveTaskTemplateRequest): Promise<TaskTemplate> {
      const slash = (req.slash ?? '').trim().toLowerCase();
      const title = (req.title ?? '').trim();
      const body = req.body ?? '';
      if (!/^[a-z0-9][a-z0-9-]{0,39}$/.test(slash)) throw new Error('Invalid slash name.');
      if (!title || !body || body.includes('\0')) throw new Error('Template title and plain-text body are required.');
      if (merged().some((t) => t.slash === slash)) throw new Error(`/${slash} already exists.`);
      const s = read();
      const created: TaskTemplate = {
        id: uid('tpl'),
        slash,
        title,
        ...(req.description?.trim() ? { description: req.description.trim() } : {}),
        body,
        placeholders: extractPlaceholders(body),
        builtIn: false,
        hidden: Boolean(req.hidden),
      };
      write({ ...s, custom: [...s.custom, created] });
      return created;
    },
    async update(id: string, req: SaveTaskTemplateRequest): Promise<TaskTemplate> {
      const s = read();
      const builtIn = BUILT_INS.find((b) => b.id === id);
      if (builtIn) {
        const curOv = s.builtInOverrides.find((o) => o.id === id);
        const body = req.body ?? curOv?.body ?? builtIn.body;
        const slash = (req.slash ?? curOv?.slash ?? builtIn.slash).trim().toLowerCase();
        const title = (req.title ?? curOv?.title ?? builtIn.title).trim();
        if (!title || !body || body.includes('\0')) throw new Error('Template title and plain-text body are required.');
        const hiddenSet = new Set(s.hiddenBuiltIns);
        if (req.hidden === true) hiddenSet.add(id);
        if (req.hidden === false) hiddenSet.delete(id);
        const updated: TaskTemplate = {
          id, slash, title,
          description: req.description !== undefined ? req.description : (curOv?.description ?? builtIn.description),
          body, placeholders: extractPlaceholders(body), builtIn: true, hidden: hiddenSet.has(id),
        };
        write({
          ...s,
          hiddenBuiltIns: [...hiddenSet],
          builtInOverrides: [...s.builtInOverrides.filter((o) => o.id !== id), updated],
        });
        return updated;
      }
      const idx = s.custom.findIndex((c) => c.id === id);
      if (idx < 0) throw new Error('Template not found.');
      const cur = s.custom[idx];
      const body = req.body ?? cur.body;
      const slash = (req.slash ?? cur.slash).trim().toLowerCase();
      const title = (req.title ?? cur.title).trim();
      const updated: TaskTemplate = {
        ...cur, slash, title,
        description: req.description !== undefined ? req.description : cur.description,
        body, placeholders: extractPlaceholders(body), hidden: req.hidden ?? cur.hidden,
      };
      write({ ...s, custom: s.custom.map((c, i) => (i === idx ? updated : c)) });
      return updated;
    },
    async remove(id: string): Promise<void> {
      if (BUILT_INS.some((b) => b.id === id)) {
        throw new Error('Built-in templates cannot be deleted; hide them instead.');
      }
      const s = read();
      write({ ...s, custom: s.custom.filter((c) => c.id !== id) });
    },
    subscribe: (cb) => changed.on(cb),
  };
}
