/**
 * The in-memory mock backend. Only src/main.tsx and tests import this file;
 * screens use the interfaces through useApi().
 */

import { buildTrace } from '../../features/runs/trace';
import type { Api, CrewApi, RunsApi, SandboxApi, VaultApi } from '../interfaces.ts';
import type { AgentId, Attachment, CrewDiff, CrewProfile, MentionRef } from '../types.ts';
import { createMockAuth } from './mockAuth.ts';
import { createMockChats } from './mockChats.ts';
import { createMockProjects, mentionPathProblem } from './mockProjects.ts';
import { MockRunEngine } from './mockRunEngine.ts';
import { createMockSettings } from './mockSettings.ts';
import { createMockTemplates } from './mockTemplates.ts';
import { createMockApprovalRules } from './mockApprovalRules.ts';
import { localStore, uid, type KeyValueStore } from './storage.ts';
import { seedDemoData } from './demoData.ts';

const MOCK_ALLOWED_MIME: Record<string, string> = {
  '.txt': 'text/plain', '.md': 'text/markdown', '.markdown': 'text/markdown', '.csv': 'text/csv', '.tsv': 'text/tab-separated-values',
  '.json': 'application/json', '.pdf': 'application/pdf',
  '.docx': 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  '.xlsx': 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
  '.pptx': 'application/vnd.openxmlformats-officedocument.presentationml.presentation',
  '.png': 'image/png', '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.webp': 'image/webp', '.gif': 'image/gif',
};

export interface MockApiOptions {
  store?: KeyValueStore;
  authDelayMs?: number;
  dockerDelayMs?: number;
  /** Multiplies every simulated step duration. Defaults to the `dev.speed` value in storage, or 1. */
  speed?: () => number;
  schedule?: (fn: () => void, ms: number) => unknown;
  cancel?: (h: unknown) => void;
  now?: () => number;
}

export interface MockApi extends Api {
  engine: MockRunEngine;
}

export function createMockApi(opts: MockApiOptions = {}): MockApi {
  const store = opts.store ?? localStore();
  const now = opts.now ?? (() => Date.now());
  const projects = createMockProjects(store);
  // The engine and the chats need each other: chats show a run's status, runs post crew messages.
  let engine: MockRunEngine | null = null;
  const chats = createMockChats(store, { run: (id) => engine?.summary(id), project: (id) => projects.get(id), now });
  const templates = createMockTemplates(store);
  const approvalRules = createMockApprovalRules(store, now);
  const settings = createMockSettings(store, {
    dockerDelayMs: opts.dockerDelayMs,
    onReset: () => seedDemoData({ engine: engine as MockRunEngine, chats, projects, settings, now }),
  });
  engine = new MockRunEngine({
    store,
    settings: () => settings.get(),
    baseFile: (projectId, path) => projects.baseFile(projectId, path),
    say: (chatId, text, at) => chats.appendAt(chatId, { role: 'crew', text }, at),
    now,
    speed: opts.speed ?? (() => store.get<number>('dev.speed', 1)),
    schedule: opts.schedule,
    cancel: opts.cancel,
  });
  const eng = engine;
  eng.changed.on(() => chats.notify());

  // Approving the review keeps the changes in the project.
  const keepChanges = (runId: string) => {
    const s = eng.state(runId);
    if (s?.phase === 'done') for (const [path, content] of Object.entries(s.files)) projects.writeFile(s.projectId, path, content);
  };

  const stagedAttachments = new Map<string, Attachment>();

  const runs: RunsApi = {
    async uploadAttachment(file) {
      const ext = `.${file.name.split('.').pop()?.toLowerCase() ?? ''}`;
      const mediaType = MOCK_ALLOWED_MIME[ext];
      if (!mediaType) throw new Error(`Unsupported attachment type for '${file.name}'.`);
      if (file.size > 20 * 1024 * 1024) throw new Error(`Attachment '${file.name}' exceeds the 20 MB limit.`);
      const isImage = mediaType.startsWith('image/');
      const att: Attachment = {
        id: uid('att'),
        name: file.name,
        mediaType,
        sizeBytes: file.size,
        extractionStatus: isImage ? 'image' : 'extracted',
        extractedFileId: `f_${'0123456789abcdef0123'}.${isImage ? 'png' : 'txt'}`,
      };
      stagedAttachments.set(att.id, att);
      return att;
    },
    async start({ chatId, prompt, mentions, attachments }) {
      const st = settings.get();
      const chat = chats.get(chatId);
      if (st.dev.dockerDown) return { ok: false, reason: 'docker' };
      if (st.dev.noModelKey || st.modelKeys.length === 0) return { ok: false, reason: 'no-key' };
      if (st.dev.modelApiOffline) return { ok: false, reason: 'offline' };
      if (!chat || chat.folderMissing) return { ok: false, reason: 'folder-missing' };
      if ((attachments?.length ?? 0) > 10) throw new Error('At most 10 attachments are allowed per prompt.');
      const resolvedAttachments: Attachment[] = [];
      for (const id of attachments ?? []) {
        const a = stagedAttachments.get(id);
        if (!a) throw new Error(`Attachment '${id}' was not found.`);
        resolvedAttachments.push(a);
      }
      const mentionRefs: MentionRef[] = [];
      if (mentions?.length) {
        const files = projects.files(chat.projectId);
        for (const raw of mentions) {
          const bad = mentionPathProblem(raw);
          if (bad) throw new Error(bad);
          const norm = raw.trim().replace(/^\/+|\/+$/g, '');
          const file = files.find((f) => f.path === norm);
          if (file) {
            const bytes = new TextEncoder().encode(file.content);
            let hash = 'mock';
            if (globalThis.crypto?.subtle) {
              const buf = await globalThis.crypto.subtle.digest('SHA-256', bytes);
              hash = Array.from(new Uint8Array(buf), (b) => b.toString(16).padStart(2, '0')).join('');
            }
            mentionRefs.push({ path: norm, kind: 'file', sha256: hash });
          } else if (files.some((f) => f.path.startsWith(`${norm}/`))) {
            mentionRefs.push({ path: norm, kind: 'folder' });
          } else {
            throw new Error(`Mention '${norm}' does not exist in this project.`);
          }
        }
      }
      const runId = eng.start({
        chatId, projectId: chat.projectId, prompt,
        mentions: mentionRefs.length ? mentionRefs : undefined,
        attachments: resolvedAttachments.length ? resolvedAttachments : undefined,
      });
      chats.addRun(chatId, runId);
      return { ok: true, runId };
    },
    get: (id) => eng.summary(id),
    list: () => eng.ids().map((id) => eng.summary(id)).filter((r) => r !== undefined).sort((a, b) => Date.parse(b.startedAt) - Date.parse(a.startedAt)),
    events: (id) => eng.events(id),
    subscribe: (id, cb) => eng.subscribe(id, cb),
    subscribeAll: (cb) => eng.changed.on(cb),
    approve: (id, gateId, edited) => { eng.approve(id, gateId, edited); keepChanges(id); },
    reject: (id, gateId, reason) => eng.reject(id, gateId, reason),
    pause: (id) => eng.pause(id),
    resume: (id) => eng.resume(id),
    stop: (id) => eng.stop(id),
    stopHealing: (id) => eng.stopHealing(id),
    retryWithHint: (id, hint) => eng.retryWithHint(id, hint),
    rollBack: (id) => eng.rollBack(id),
    userEdit: (id, path, content) => eng.userEdit(id, path, content),
    steer: (id, text) => eng.steer(id, text),
    raiseCap: (id, by) => eng.raiseCap(id, by),
    // The mock's trace is built from its events by the same rules as the API's (features/runs/trace.ts).
    trace: async (id) => buildTrace(id, eng.summary(id)?.phase ?? 'planning', eng.events(id)),
    // The mock has no browser: a drawn stand-in at the shot's width, so the panel looks as it will.
    file: async (_id, fileId) => mockShot(fileId),
    audit: async (id) => ({
      runId: id, exportedAt: new Date(now()).toISOString(),
      entries: eng.events(id).filter((e) => e.type === 'tool.requested').map((e) => {
        const p = e.payload as { requestId: string; agent: string; subagent?: string; tool: string; arguments?: Record<string, unknown> };
        return {
          at: e.at, requestId: p.requestId, agent: p.agent, ...(p.subagent ? { subagent: p.subagent } : {}), tool: p.tool,
          decision: 'allowed' as const, reason: 'A file the plan lists for this task.',
          arguments: typeof p.arguments?.path === 'string' ? { path: p.arguments.path } : {},
        };
      }),
      acknowledged: eng.events(id).filter((e) => e.type === 'gate.resolved').flatMap((e) => (e.payload as { acknowledged?: { id: string; reason: string }[] }).acknowledged ?? []),
    }),
    exec: async (id, req) => {
      const cmd = req.action === 'custom' ? (req.command?.trim() || 'echo ok') : req.action === 'check' ? 'npm run typecheck' : 'npm test';
      return {
        ok: true,
        command: cmd,
        exitCode: 0,
        timedOut: false,
        durationMs: 145,
        stdout: `[mock sandbox ${id}] $ ${cmd}\nAll checks passed.`,
        stderr: '',
      };
    },
  };

  const BUILTIN_TOOLS: Record<AgentId, string[]> = {
    prompt_optimizer: ['vault.search_skills', 'vault.read_skill', 'fs.list', 'fs.read', 'files.text', 'files.image'],
    architect: ['fs.list', 'fs.read', 'fs.search', 'vault.read_skill', 'files.text', 'files.image'],
    developer: ['fs.list', 'fs.read', 'fs.write', 'fs.patch', 'fs.delete', 'shell.run', 'check.run', 'deps.add', 'deps.install', 'db.migrate', 'vault.read_skill', 'files.text', 'files.image'],
    qa: ['fs.list', 'fs.read', 'test.run', 'deps.install', 'vault.read_skill', 'files.text', 'files.image', 'mcp.call', 'serve.start', 'serve.stop'],
    security: ['fs.list', 'fs.read', 'security.scan', 'vault.read_skill'],
    review: ['fs.list', 'fs.read', 'sandbox.diff', 'vault.read_skill', 'files.text', 'files.image'],
    devops: ['fs.list', 'fs.read', 'sandbox.export', 'docs.write', 'git.preflight', 'git.commit', 'vault.read_skill', 'deps.install'],
  };
  const builtInCrew = (): CrewProfile => ({
    id: 'builtin',
    name: 'Built-in crew',
    version: 1,
    builtIn: true,
    updatedAt: new Date(now()).toISOString(),
    agents: Object.fromEntries(
      (Object.keys(BUILTIN_TOOLS) as AgentId[]).map((a) => [
        a,
        { instructions: `Built-in ${a} instructions.`, allowedTools: [...BUILTIN_TOOLS[a]], skillHints: [] },
      ]),
    ) as unknown as CrewProfile['agents'],
  });
  let currentCrew: CrewProfile = store.get<CrewProfile>('crew.profile', builtInCrew());
  const diffCrew = (cur: CrewProfile, base: CrewProfile): CrewDiff => {
    const changes = (Object.keys(BUILTIN_TOOLS) as AgentId[]).flatMap((a) => {
      const c = cur.agents[a];
      const b = base.agents[a];
      const removedTools = b.allowedTools.filter((t) => !c.allowedTools.includes(t));
      const instructionsChanged = c.instructions.trim() !== b.instructions.trim();
      const addedSkillHints = c.skillHints.filter((h) => !b.skillHints.includes(h));
      const removedSkillHints = b.skillHints.filter((h) => !c.skillHints.includes(h));
      return instructionsChanged || removedTools.length || addedSkillHints.length || removedSkillHints.length
        ? [{ agent: a, instructionsChanged, removedTools, addedSkillHints, removedSkillHints }]
        : [];
    });
    return { customized: changes.length > 0, changes };
  };
  const crew: CrewApi = {
    async get() {
      const base = builtInCrew();
      return { profile: currentCrew, builtIn: base, diff: diffCrew(currentCrew, base) };
    },
    async save(profile) {
      const base = builtInCrew();
      for (const a of Object.keys(BUILTIN_TOOLS) as AgentId[]) {
        const spec = profile.agents[a];
        for (const t of spec.allowedTools) {
          if (!BUILTIN_TOOLS[a].includes(t)) throw new Error(`Agent '${a}' cannot add tool '${t}'.`);
        }
      }
      currentCrew = { ...profile, id: `crew_v${currentCrew.version + 1}`, version: currentCrew.version + 1, builtIn: false, updatedAt: new Date(now()).toISOString() };
      store.set('crew.profile', currentCrew);
      return { profile: currentCrew, builtIn: base, diff: diffCrew(currentCrew, base) };
    },
    async reset() {
      const base = builtInCrew();
      currentCrew = base;
      store.set('crew.profile', base);
      return { profile: base, builtIn: base, diff: diffCrew(base, base) };
    },
    async dryRun(prompt) {
      return {
        profileId: currentCrew.id,
        version: currentCrew.version,
        cost: 0,
        prompt,
        stages: (Object.keys(BUILTIN_TOOLS) as AgentId[]).map((a) => ({
          agent: a,
          roleSummary: currentCrew.agents[a].instructions,
          tools: currentCrew.agents[a].allowedTools,
          skillHints: currentCrew.agents[a].skillHints,
          wouldWrite: a === 'developer' && currentCrew.agents[a].allowedTools.includes('fs.write'),
          needsApproval: a === 'architect' || a === 'devops',
        })),
      };
    },
  };

  const vault: VaultApi = {
    async skills(query) {
      const demo = [
        { name: 'rest-api-standards', description: 'Clean REST endpoints, validation, and status codes.' },
        { name: 'strict-typescript', description: 'Strict TypeScript module structure and type guards.' },
      ];
      const q = (query ?? '').trim().toLowerCase();
      return { skills: q ? demo.filter((s) => s.name.includes(q) || s.description.toLowerCase().includes(q)) : demo };
    },
  };

  const sandbox: SandboxApi = {
    async status() {
      return { dockerRunning: !settings.get().dev.dockerDown, containers: [] };
    },
  };

  return {
    auth: createMockAuth(store, { delayMs: opts.authDelayMs }),
    settings,
    projects,
    chats,
    runs,
    templates,
    approvalRules,
    crew,
    vault,
    sandbox,
    engine: eng,
  };
}

/** A stand-in screenshot for the mock: an SVG data URL, labelled with its width (the file ID's last four hex digits). */
export function mockShot(fileId: string): string {
  const w = parseInt(/([0-9a-f]{4})\.png$/.exec(fileId)?.[1] ?? '', 16) || 1280;
  const h = Math.round(w * 0.62);
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${w}" height="${h}" viewBox="0 0 ${w} ${h}"><rect width="100%" height="100%" fill="#14161a"/>`
    + `<rect x="${w * 0.06}" y="${h * 0.08}" width="${w * 0.88}" height="${h * 0.1}" rx="8" fill="#23262d"/>`
    + `<rect x="${w * 0.06}" y="${h * 0.26}" width="${w * 0.55}" height="${h * 0.06}" rx="6" fill="#2d313a"/>`
    + `<rect x="${w * 0.06}" y="${h * 0.38}" width="${w * 0.88}" height="${h * 0.42}" rx="10" fill="#1c1f25"/>`
    + `<text x="50%" y="${h * 0.92}" fill="#8a8f98" font-family="monospace" font-size="${Math.max(14, w / 40)}" text-anchor="middle">${w} px (mock)</text></svg>`;
  return `data:image/svg+xml;charset=utf-8,${encodeURIComponent(svg)}`;
}
