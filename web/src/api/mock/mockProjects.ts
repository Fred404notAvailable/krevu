import type { ProjectsApi } from '../interfaces.ts';
import type { Project, ProjectFile } from '../types.ts';
import { DEMO_FILES, DEMO_PROJECT } from './script.ts';
import { Emitter, uid, type KeyValueStore } from './storage.ts';

export interface MockProjects extends ProjectsApi {
  /** addDemo without the promise, for the mock's own seeding. */
  addDemoNow(): Project;
  /** A project whose folder is gone (demo data for "Project folder missing"). */
  addMissing(name: string, folder: string): Project;
  baseFile(id: string, path: string): string | null;
  clear(): void;
}

export function createMockProjects(store: KeyValueStore): MockProjects {
  const changed = new Emitter();
  let projects = store.get<Project[]>('projects', []);
  const save = () => { store.set('projects', projects); changed.emit(); };
  const filesOf = (id: string) => store.get<ProjectFile[]>(`project.${id}.files`, []);

  const create = (name: string, folder: string, files: ProjectFile[], folderExists = true): Project => {
    const p: Project = { id: uid('prj'), name, folder, folderExists, branch: 'main' };
    projects = [...projects, p];
    store.set(`project.${p.id}.files`, files);
    save();
    return p;
  };

  const addDemoNow = () =>
    projects.find((p) => p.name === DEMO_PROJECT.name && p.folderExists) ?? create(DEMO_PROJECT.name, DEMO_PROJECT.folder, DEMO_FILES);

  return {
    list: () => projects,
    get: (id) => projects.find((p) => p.id === id),
    async add(folder) {
      const clean = folder.trim().replace(/[\\/]+$/, '');
      const existing = projects.find((p) => p.folder === clean);
      if (existing) return existing;
      const name = clean.split(/[\\/]/).pop() || clean;
      // The mock cannot read your disk: a new folder starts with a README only.
      return create(name, clean, [{ path: 'README.md', content: `# ${name}\n` }]);
    },
    addDemoNow,
    addDemo: async () => addDemoNow(),
    addMissing(name, folder) {
      return create(name, folder, DEMO_FILES, false);
    },
    locate(id, folder) {
      projects = projects.map((p) => (p.id === id ? { ...p, folder: folder.trim(), folderExists: true } : p));
      save();
    },
    files: filesOf,
    writeFile(id, path, content) {
      const files = filesOf(id);
      const i = files.findIndex((f) => f.path === path);
      const next = i >= 0 ? files.map((f, k) => (k === i ? { path, content } : f)) : [...files, { path, content }];
      store.set(`project.${id}.files`, next);
      changed.emit();
    },
    baseFile(id, path) {
      return filesOf(id).find((f) => f.path === path)?.content ?? null;
    },
    clear() {
      for (const p of projects) store.remove(`project.${p.id}.files`);
      projects = [];
      save();
    },
    subscribe: (cb) => changed.on(cb),
  };
}
