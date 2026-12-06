import type { ProjectsApi } from '../interfaces.ts';
import type { DraftProjectNotesResponse, Project, ProjectFile, ProjectMentionEntry, ProjectMentionList, ProjectNotes } from '../types.ts';
import { DEMO_FILES, DEMO_PROJECT } from './script.ts';
import { Emitter, uid, type KeyValueStore } from './storage.ts';

const SKIP_DIRS = new Set(['.git', 'node_modules', 'bin', 'obj', '.venv', 'venv', 'dist', 'build', 'target', 'out', '.next']);
const BINARY_EXT = /\.(png|jpe?g|gif|webp|ico|bmp|pdf|docx?|xlsx?|pptx?|zip|tar|gz|7z|exe|dll|so|dylib|db|sqlite)$/i;

export function isSecretPath(rel: string): boolean {
  const norm = rel.replace(/\\/g, '/').replace(/^\/+/, '');
  const segs = norm.split('/').filter(Boolean);
  for (const s of segs) {
    const low = s.toLowerCase();
    if (low === '.env' || low.startsWith('.env.')) return true;
    if (low.includes('credential') || low.includes('secret')) return true;
  }
  const name = segs.at(-1)?.toLowerCase() ?? '';
  return /\.(key|pem|p12|pfx|jks|keystore|crt|cer|der)$/i.test(name)
    || /^(id_(rsa|ed25519|dsa|ecdsa).*|service-account.*\.json|firebase-adminsdk.*\.json|\.npmrc|\.pypirc|\.netrc|\.htpasswd)$/i.test(name);
}

export function mentionPathProblem(raw: string): string | null {
  const p = raw.trim();
  if (!p) return 'Empty mention path.';
  if (p.includes('\\')) return `Mention '${p}' must use forward slashes.`;
  if (p.startsWith('/') || /^[A-Za-z]:/.test(p)) return `Mention '${p}' is outside the workspace.`;
  const segs = p.split('/');
  if (segs.includes('..')) return `Mention '${p}' moves outside the workspace ('..' is not allowed).`;
  if (isSecretPath(p)) return `Mention '${p}' is refused: secret-like files cannot be mentioned.`;
  return null;
}

const MAX_NOTES_CHARS = 12_000;

export function buildNotesPreview(content: string): string {
  const lines = content.replace(/\r\n/g, '\n').split('\n').map((l) => l.trim()).filter(Boolean).slice(0, 3);
  const joined = lines.join('\n');
  return joined.length <= 240 ? joined : `${joined.slice(0, 239)}…`;
}

export function toProjectNotes(content: string | undefined): ProjectNotes {
  if (content === undefined) return { exists: false, content: '', sizeBytes: 0, truncated: false, preview: '' };
  const sizeBytes = new TextEncoder().encode(content).byteLength;
  return {
    exists: true,
    content,
    sizeBytes,
    truncated: content.length > MAX_NOTES_CHARS,
    preview: buildNotesPreview(content),
  };
}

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
    async searchFiles(id, query): Promise<ProjectMentionList> {
      const q = query.trim().replace(/\\/g, '/').toLowerCase();
      const raw = filesOf(id);
      const seen = new Set<string>();
      const entries: ProjectMentionEntry[] = [];
      for (const f of raw) {
        const parts = f.path.replace(/\\/g, '/').split('/').filter(Boolean);
        if (parts.some((s) => SKIP_DIRS.has(s.toLowerCase()))) continue;
        for (let i = 1; i < parts.length; i++) {
          const dir = parts.slice(0, i).join('/');
          if (!seen.has(`d:${dir}`) && (!q || dir.toLowerCase().includes(q))) {
            seen.add(`d:${dir}`);
            entries.push({ path: dir, kind: 'folder' });
          }
        }
        if (isSecretPath(f.path) || BINARY_EXT.test(f.path)) continue;
        if (!seen.has(`f:${f.path}`) && (!q || f.path.toLowerCase().includes(q))) {
          seen.add(`f:${f.path}`);
          entries.push({ path: f.path, kind: 'file' });
        }
      }
      entries.sort((a, b) => (a.kind === b.kind ? a.path.localeCompare(b.path) : a.kind === 'folder' ? -1 : 1));
      return { entries: entries.slice(0, 50), truncated: entries.length > 50 };
    },
    writeFile(id, path, content) {
      const files = filesOf(id);
      const i = files.findIndex((f) => f.path === path);
      const next = i >= 0 ? files.map((f, k) => (k === i ? { path, content } : f)) : [...files, { path, content }];
      store.set(`project.${id}.files`, next);
      changed.emit();
    },
    async notes(id) {
      const f = filesOf(id).find((x) => x.path === 'KREVU.md');
      return toProjectNotes(f?.content);
    },
    async saveNotes(id, content) {
      const files = filesOf(id);
      const i = files.findIndex((f) => f.path === 'KREVU.md');
      const next = i >= 0 ? files.map((f, k) => (k === i ? { path: 'KREVU.md', content } : f)) : [...files, { path: 'KREVU.md', content }];
      store.set(`project.${id}.files`, next);
      changed.emit();
      return toProjectNotes(content);
    },
    async draftNotes(id): Promise<DraftProjectNotesResponse> {
      const files = filesOf(id).map((f) => f.path);
      return {
        content: `# Project Notes\n\n## Files\n${files.slice(0, 5).map((p) => `- \`${p}\``).join('\n') || '- (empty project)'}\n\n## Commands\n- Run tests before finishing.\n`,
        cost: 0.0002,
      };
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
