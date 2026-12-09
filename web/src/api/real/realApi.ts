/**
 * The real backend: the C# API over HTTP and a WebSocket per run (docs/architecture.md).
 * Selected with VITE_API=real; the mock stays the default.
 *
 * The screens read synchronously (interfaces.ts), so this keeps a local cache of
 * settings, projects, chats and runs, filled from the API at start and refreshed
 * as events arrive. Sign-in stays in the browser (the mock's auth).
 *
 * Writes that create something (chats.create, projects.add, projects.addDemo) are
 * async and wait for the API's answer.
 */
import type * as C from '../generated/contracts.ts';
import type { RunEvent } from '../events.ts';
import type { Api, ApprovalRulesApi, ChatFilter, ChatsApi, CrewApi, ProjectsApi, RunsApi, SandboxApi, SettingsApi, SettingsPatch, SignInResult, TemplatesApi, VaultApi, VaultSkillItem } from '../interfaces.ts';
import type { ApprovalRule, ApprovalRuleList, Attachment, Chat, ChatMessage, ChatStatus, ChatSummary, CrewDryRunResult, CrewProfile, CrewStateResponse, DevSwitches, DiffLineComment, DraftProjectNotesResponse, HookSpec, IdeSessionInfo, IdeSyncState, PreviewSessionInfo, Project, ProjectFile, ProjectMentionList, ProjectNotes, RunExecResult, RunSummary, SaveApprovalRuleRequest, SaveTaskTemplateRequest, Session, Settings, SnapshotSummary, TaskTemplate, TaskTemplateList, UndoRunResult, UserRole, UserSummary } from '../types.ts';
import { createMockAuth } from '../mock/mockAuth.ts';
import { Emitter, localStore, type KeyValueStore } from '../mock/storage.ts';
import { RunStream, type SequencedEvent, type SocketLike, type StreamDeps } from './stream.ts';

export class ApiRequestError extends Error {
  readonly status: number;
  readonly body: C.ApiError | null;
  constructor(status: number, body: C.ApiError | null) {
    super(body?.message ?? `HTTP ${status}`);
    this.status = status;
    this.body = body;
  }
}

export interface RealApiOptions {
  /** Prefix for every path ('' = same origin, through the dev proxy). */
  base?: string;
  fetch?: typeof fetch;
  /** WebSocket factory (tests). */
  socket?: (url: string) => SocketLike;
  store?: KeyValueStore;
  authDelayMs?: number;
}

const ms = (iso: string) => Date.parse(iso);
const DEV_DEFAULT: DevSwitches = { dockerDown: false, noModelKey: false, healingExhausted: false, slowMode: false, modelApiOffline: false };

export function chatStatus(run: RunSummary | undefined): ChatStatus {
  if (!run) return 'idle';
  switch (run.phase) {
    case 'done': return 'done';
    case 'failed': case 'handback': case 'interrupted': return 'failed';
    case 'plan-gate': case 'write-gate': case 'review-gate': return 'needs-you';
    default: return run.paused ? 'needs-you' : 'running';
  }
}

/** One of a run's files as an object URL, fetched with the header the endpoint requires (a bare <img src> is refused). */
export async function fetchRunFile(doFetch: typeof fetch, base: string, runId: string, fileId: string): Promise<string> {
  const res = await doFetch(`${base}/api/runs/${encodeURIComponent(runId)}/files/${encodeURIComponent(fileId)}`, { headers: { 'X-Krevu-Client': 'web' } });
  if (!res.ok) throw new ApiRequestError(res.status, null);
  return URL.createObjectURL(await res.blob());
}

export async function createRealApi(opts: RealApiOptions = {}): Promise<Api & { close(): void }> {
  const base = opts.base ?? '';
  const doFetch = opts.fetch ?? ((...a: Parameters<typeof fetch>) => fetch(...a));
  const store = opts.store ?? localStore();
  let authToken: string | null = store.get<string | null>('real.token', null) ?? (() => {
    try { return typeof window !== 'undefined' ? window.sessionStorage.getItem('krevu.real.token') : null; }
    catch { return null; }
  })();

  async function call<T>(method: string, path: string, body?: unknown): Promise<T> {
    const headers: Record<string, string> = {};
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    if (authToken) headers.Authorization = `Bearer ${authToken}`;
    const res = await doFetch(base + path, {
      method,
      credentials: 'include',
      headers: Object.keys(headers).length ? headers : undefined,
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    const text = await res.text();
    const parsed = text ? JSON.parse(text) : null;
    if (!res.ok) throw new ApiRequestError(res.status, parsed);
    return parsed as T;
  }
  const quietly = (p: Promise<unknown>) => { p.catch((e) => console.warn('[krevu api]', e)); };

  /* ---------------- cache ---------------- */

  let settings: C.Settings;
  let dev: DevSwitches = { ...DEV_DEFAULT, ...store.get<Partial<DevSwitches>>('real.dev', {}) };
  const projects = new Map<string, Project>();
  const files = new Map<string, ProjectFile[] | 'loading'>();
  const fileEdits = new Map<string, Map<string, string>>();
  const chats = new Map<string, Chat>();
  const hidden = new Set<string>();
  const runs = new Map<string, RunSummary>();
  let templateList: TaskTemplate[] = [];
  let approvalRuleList: ApprovalRule[] = [];
  const events = new Map<string, RunEvent[]>();
  const streams = new Map<string, RunStream>();

  const settingsChanged = new Emitter();
  const projectsChanged = new Emitter();
  const chatsChanged = new Emitter();
  const runsChanged = new Emitter();
  const templatesChanged = new Emitter();
  const approvalRulesChanged = new Emitter();
  const perRun = new Map<string, Emitter<[RunEvent]>>();

  const toChat = (c: C.Chat): Chat => ({
    id: c.id, title: c.title, projectId: c.projectId, createdAt: ms(c.createdAt), updatedAt: ms(c.updatedAt),
    pinned: c.pinned, archived: c.archived, runIds: [...c.runIds],
    messages: c.messages.map((m): ChatMessage => ({ id: m.id, role: m.role, text: m.text, at: ms(m.at) })),
  });

  async function loadSettings() { settings = await call<C.Settings>('GET', '/api/settings'); settingsChanged.emit(); }
  async function loadTemplates() { templateList = (await call<TaskTemplateList>('GET', '/api/templates')).templates; templatesChanged.emit(); }
  async function loadApprovalRules() { approvalRuleList = (await call<ApprovalRuleList>('GET', '/api/approval-rules')).rules; approvalRulesChanged.emit(); }
  async function loadProjects() {
    const list = await call<C.ProjectList>('GET', '/api/projects');
    projects.clear();
    for (const p of list.projects) projects.set(p.id, p);
    projectsChanged.emit();
  }
  async function loadRuns() {
    const list = await call<C.RunList>('GET', '/api/runs');
    for (const r of list.runs) runs.set(r.id, r);
    runsChanged.emit();
    chatsChanged.emit();
  }
  /** The chat list, and each chat whose updatedAt moved (for its messages). */
  async function loadChats() {
    const list = await call<C.ChatList>('GET', '/api/chats');
    await Promise.all(list.chats.map(async (s) => {
      const have = chats.get(s.id);
      if (have && have.updatedAt === ms(s.updatedAt) && have.runIds.length === s.runIds.length) {
        // Housekeeping (rename, pin, archive) does not move updatedAt: take it from the list.
        if (have.title !== s.title || have.pinned !== s.pinned || have.archived !== s.archived)
          chats.set(s.id, { ...have, title: s.title, pinned: s.pinned, archived: s.archived });
        return;
      }
      chats.set(s.id, toChat(await call<C.Chat>('GET', `/api/chats/${s.id}`)));
    }));
    // Removed elsewhere: gone from the list.
    const listed = new Set(list.chats.map((s) => s.id));
    for (const id of chats.keys()) if (!listed.has(id) && !hidden.has(id)) chats.delete(id);
    chatsChanged.emit();
  }

  // After events arrive: the server has new chat messages and run phases. One refresh per burst.
  let refreshTimer: ReturnType<typeof setTimeout> | null = null;
  const refreshSoon = () => {
    if (refreshTimer) return;
    refreshTimer = setTimeout(() => {
      refreshTimer = null;
      quietly(Promise.all([loadRuns(), loadChats()]));
    }, 150);
  };

  /* ---------------- streams ---------------- */

  const streamDeps: StreamDeps = {
    connect(runId, afterSeq) {
      const proto = typeof location !== 'undefined' && location.protocol === 'https:' ? 'wss' : 'ws';
      const host = typeof location !== 'undefined' ? location.host : '127.0.0.1:5317';
      const url = `${base.replace(/^http/, 'ws') || `${proto}://${host}`}/api/runs/${runId}/stream?afterSeq=${afterSeq}`;
      return opts.socket ? opts.socket(url) : (new WebSocket(url) as unknown as SocketLike);
    },
    fetchAfter: async (runId, afterSeq) => (await call<C.EventList>('GET', `/api/runs/${runId}/events?afterSeq=${afterSeq}`)).events as SequencedEvent[],
  };

  function streamFor(runId: string): RunStream {
    let s = streams.get(runId);
    if (!s) {
      events.set(runId, events.get(runId) ?? []);
      s = new RunStream(runId, streamDeps, (batch) => {
        const list = events.get(runId)!;
        // A new array each time, so readers that compare arrays see the change.
        events.set(runId, [...list, ...batch]);
        for (const e of batch) {
          perRun.get(runId)?.emit(e);
          if (e.type === 'run.finished' || e.type === 'run.failed') setTimeout(() => { streams.get(runId)?.close(); }, 0);
        }
        runsChanged.emit();
        refreshSoon();
      });
      streams.set(runId, s);
      s.open();
    }
    return s;
  }

  /* ---------------- settings ---------------- */

  const webSettings = (): Settings => ({
    setupComplete: settings.setupComplete,
    projectId: settings.projectId,
    costCap: settings.costCap,
    models: { ...settings.models },
    approvals: { ...settings.approvals },
    // The API never returns a key; the list shows that one is stored.
    modelKeys: settings.modelKeys.map((k) => ({ id: k.id, provider: k.provider, key: '', addedAt: ms(k.addedAt) })),
    ...(settings.modelGateway ? { modelGateway: settings.modelGateway } : {}),
    ...(settings.modelImages !== undefined ? { modelImages: settings.modelImages } : {}),
    ...(settings.inrRate !== undefined ? { inrRate: settings.inrRate } : {}),
    ideCompletionEnabled: settings.ideCompletionEnabled ?? false,
    learnFromApprovals: settings.learnFromApprovals ?? false,
    retentionDays: settings.retentionDays ?? 30,
    dev,
  });
  let settingsView = (): Settings => webSettings();
  let cachedSettings: Settings | null = null;
  settingsChanged.on(() => { cachedSettings = null; });
  settingsView = () => (cachedSettings ??= webSettings());

  const settingsApi: SettingsApi = {
    get: () => settingsView(),
    update(p: SettingsPatch) {
      if (p.dev) { dev = { ...dev, ...p.dev }; store.set('real.dev', dev); }
      const patch: C.SettingsPatch = {};
      if (p.setupComplete !== undefined) patch.setupComplete = p.setupComplete;
      if (p.projectId !== undefined) patch.projectId = p.projectId;
      if (p.costCap !== undefined) patch.costCap = p.costCap;
      if (p.models) patch.models = p.models;
      if (p.approvals) patch.approvals = { ...settings.approvals, ...p.approvals };
      if (p.ideCompletionEnabled !== undefined) patch.ideCompletionEnabled = p.ideCompletionEnabled;
      if (p.learnFromApprovals !== undefined) patch.learnFromApprovals = p.learnFromApprovals;
      if (p.retentionDays !== undefined) patch.retentionDays = p.retentionDays;
      // Shown at once; the API's answer replaces it.
      settings = {
        ...settings, ...(patch as Partial<C.Settings>),
        models: { ...settings.models, ...p.models }, approvals: { ...settings.approvals, ...p.approvals },
      };
      settingsChanged.emit();
      if (Object.keys(patch).length) quietly(call<C.Settings>('PATCH', '/api/settings', patch).then((s) => { settings = s; settingsChanged.emit(); }));
    },
    addModelKey(provider, key) {
      quietly(call('PUT', '/api/secrets/model-key', { provider, key }).then(loadSettings));
    },
    removeModelKey(id) {
      settings = { ...settings, modelKeys: settings.modelKeys.filter((k) => k.id !== id) };
      settingsChanged.emit();
      quietly(call('DELETE', `/api/secrets/model-key/${id}`).then(loadSettings));
    },
    // The API makes one tiny real call when the real model is in use, and says so; the
    // typed key is tested, else the stored one.
    async testModelKey(key) {
      const r = await call<C.TestModelKeyResult>('POST', '/api/secrets/model-key/test', key.trim() ? { key: key.trim() } : {});
      return { ok: r.ok, message: r.message };
    },
    async checkDocker() {
      if (dev.dockerDown) return { running: false };
      try {
        const st = await call<{ dockerRunning: boolean }>('GET', '/api/sandbox/status');
        return { running: st.dockerRunning };
      } catch {
        return { running: false };
      }
    },
    clearLearning: async () => {
      await call('DELETE', '/api/learning');
    },
    hooks: async () => {
      const r = await call<{ hooks: HookSpec[] }>('GET', '/api/settings/hooks');
      return r.hooks;
    },
    addHook: (hook) => call<HookSpec>('POST', '/api/settings/hooks', hook),
    removeHook: async (id) => {
      await call('DELETE', `/api/settings/hooks/${id}`);
    },
    // No resetDemoData: the screens hide "Reset demo data" with the real API.
    subscribe: (cb) => settingsChanged.on(cb),
  };

  /* ---------------- projects ---------------- */

  const projectsApi: ProjectsApi = {
    list: () => [...projects.values()],
    get: (id) => projects.get(id),
    add: async (folder) => keepProject(await call<Project>('POST', '/api/projects', { folder })),
    addDemo: async () => keepProject(await call<Project>('POST', '/api/projects/demo')),
    locate(id, folder) {
      const p = projects.get(id);
      if (p) { projects.set(id, { ...p, folder: folder.trim(), folderExists: true }); projectsChanged.emit(); }
    },
    files(id) {
      const have = files.get(id);
      if (have === undefined) {
        files.set(id, 'loading');
        quietly(call<C.ProjectFileList>('GET', `/api/projects/${id}/files`)
          .then((r) => { files.set(id, r.files); projectsChanged.emit(); })
          .catch((e) => { files.delete(id); throw e; }));
        return EMPTY_FILES;
      }
      if (have === 'loading') return EMPTY_FILES;
      const edits = fileEdits.get(id);
      return edits ? mergeEdits(have, edits) : have;
    },
    searchFiles: (id, query) => call<ProjectMentionList>('GET', `/api/projects/${id}/files?query=${encodeURIComponent(query)}`),
    writeFile(id, path, content) {
      // Phase 2 does not write to project folders; the edit lives in this tab.
      const edits = fileEdits.get(id) ?? new Map<string, string>();
      edits.set(path, content);
      fileEdits.set(id, edits);
      projectsChanged.emit();
    },
    notes: (id) => call<ProjectNotes>('GET', `/api/projects/${id}/notes`),
    async saveNotes(id, content) {
      const saved = await call<ProjectNotes>('PUT', `/api/projects/${id}/notes`, { content });
      files.delete(id);
      projectsChanged.emit();
      return saved;
    },
    draftNotes: (id) => call<DraftProjectNotesResponse>('POST', `/api/projects/${id}/notes/draft`),
    subscribe: (cb) => projectsChanged.on(cb),
  };
  function keepProject(p: Project): Project {
    projects.set(p.id, p);
    projectsChanged.emit();
    return p;
  }
  const EMPTY_FILES: ProjectFile[] = [];
  const merged = new WeakMap<ProjectFile[], { edits: number; out: ProjectFile[] }>();
  function mergeEdits(list: ProjectFile[], edits: Map<string, string>): ProjectFile[] {
    const c = merged.get(list);
    if (c && c.edits === edits.size + [...edits.values()].join('').length) return c.out;
    const out = list.map((f) => (edits.has(f.path) ? { path: f.path, content: edits.get(f.path)! } : f));
    for (const [path, content] of edits) if (!list.some((f) => f.path === path)) out.push({ path, content });
    merged.set(list, { edits: edits.size + [...edits.values()].join('').length, out });
    return out;
  }

  /* ---------------- chats ---------------- */

  const summarize = (c: Chat): ChatSummary => {
    const run = runs.get(c.runIds.at(-1) ?? '');
    const project = projects.get(c.projectId);
    const last = c.messages.at(-1);
    return {
      ...c, status: chatStatus(run), lastMessage: last ? last.text : 'No messages yet.',
      projectName: project?.name ?? 'Unknown project', folderMissing: project ? !project.folderExists : true,
    };
  };
  const summaries = new Map<string, { chat: Chat; run: RunSummary | undefined; project: Project | undefined; s: ChatSummary }>();
  const summaryOf = (c: Chat): ChatSummary => {
    const run = runs.get(c.runIds.at(-1) ?? '');
    const project = projects.get(c.projectId);
    const have = summaries.get(c.id);
    if (have && have.chat === c && have.run === run && have.project === project) return have.s;
    const s = summarize(c);
    summaries.set(c.id, { chat: c, run, project, s });
    return s;
  };
  const matches = (c: ChatSummary, f: ChatFilter) => {
    if (c.archived && !f.includeArchived) return false;
    if (f.projectId && c.projectId !== f.projectId) return false;
    if (f.status && c.status !== f.status) return false;
    const q = f.query?.trim().toLowerCase();
    return !q || c.title.toLowerCase().includes(q) || c.messages.some((m) => m.text.toLowerCase().includes(q));
  };
  const local = (id: string, change: Partial<Chat>) => {
    const c = chats.get(id);
    if (c) { chats.set(id, { ...c, ...change }); chatsChanged.emit(); }
  };
  const createChat = async (projectId: string, prompt: string): Promise<Chat> => {
    const c = toChat(await call<C.Chat>('POST', '/api/chats', { projectId, prompt }));
    chats.set(c.id, c);
    chatsChanged.emit();
    return c;
  };
  /** Shown at once; stored with PATCH /api/chats/{id}, whose answer replaces it. */
  const patchChat = (id: string, change: Partial<Chat>, body: C.ChatPatch) => {
    local(id, change);
    quietly(call<C.Chat>('PATCH', `/api/chats/${id}`, body).then((r) => {
      if (!hidden.has(id)) { chats.set(id, toChat(r)); chatsChanged.emit(); }
    }));
  };

  const chatsApi: ChatsApi = {
    list: (filter = {}) => [...chats.values()].filter((c) => !hidden.has(c.id)).map(summaryOf).filter((c) => matches(c, filter))
      .sort((a, b) => Number(b.pinned) - Number(a.pinned) || b.updatedAt - a.updatedAt),
    get: (id) => { const c = chats.get(id); return c && !hidden.has(id) ? summaryOf(c) : undefined; },
    create: ({ projectId, prompt }) => createChat(projectId, prompt),
    append(id, msg) {
      const c = chats.get(id);
      if (c) local(id, { messages: [...c.messages, { ...msg, id: `local_${Date.now()}`, at: Date.now() }], updatedAt: Date.now() });
      quietly(call<C.Chat>('POST', `/api/chats/${id}/messages`, msg).then((r) => { chats.set(id, toChat(r)); chatsChanged.emit(); }));
    },
    rename: (id, title) => { if (title.trim()) patchChat(id, { title: title.trim() }, { title: title.trim() }); },
    pin: (id, pinned) => patchChat(id, { pinned }, { pinned }),
    archive: (id, archived) => patchChat(id, { archived }, { archived }),
    remove: (id) => { hidden.add(id); patchChat(id, {}, { removed: true }); },
    restore: (id) => { hidden.delete(id); patchChat(id, {}, { removed: false }); },
    async duplicate(id) {
      const c = chats.get(id);
      if (!c) throw new Error('No such chat');
      return createChat(c.projectId, c.messages[0]?.text ?? c.title);
    },
    exportMarkdown(id) {
      const c = chats.get(id);
      if (!c) return '';
      const s = summaryOf(c);
      const lines = [`# ${c.title}`, '', `Project: ${s.projectName} · Status: ${s.status} · Exported ${new Date().toISOString()}`, ''];
      for (const m of c.messages) lines.push(`**${m.role === 'user' ? 'You' : m.role === 'crew' ? 'Crew' : 'Krevu'}** · ${new Date(m.at).toISOString()}`, '', m.text, '');
      return lines.join('\n');
    },
    async summarize(id, mode) {
      const c = chats.get(id);
      if (!c) throw new Error('No such chat');
      return mode === 'continue' ? c : createChat(c.projectId, `Continue from "${c.title}".`);
    },
    subscribe: (cb) => chatsChanged.on(cb),
  };

  /* ---------------- runs ---------------- */

  const notSupported = (what: string) => () => console.warn(`[krevu api] ${what} is not available with the real backend yet.`);
  const runsApi: RunsApi = {
    async uploadAttachment(file) {
      const form = new FormData();
      form.append('file', file);
      const res = await doFetch(`${base}/api/attachments`, { method: 'POST', body: form });
      const text = await res.text();
      const parsed = text ? JSON.parse(text) : null;
      if (!res.ok) throw new ApiRequestError(res.status, parsed);
      return parsed as Attachment;
    },
    async start({ chatId, prompt, mentions, attachments, testFirst, secondOpinion, generateDocs }) {
      const r = await call<C.StartRunResult>('POST', '/api/runs', {
        chatId,
        prompt,
        ...(mentions?.length ? { mentions } : {}),
        ...(attachments?.length ? { attachments } : {}),
        ...(testFirst ? { testFirst: true } : {}),
        ...(secondOpinion ? { secondOpinion: true } : {}),
        ...(generateDocs ? { generateDocs: true } : {}),
      });
      if (r.ok) {
        const c = chats.get(chatId);
        if (c) local(chatId, { runIds: [...c.runIds, r.runId] });
        runs.set(r.runId, await call<C.RunSummary>('GET', `/api/runs/${r.runId}`));
        streamFor(r.runId);
        runsChanged.emit();
        chatsChanged.emit();
      }
      return r;
    },
    get: (id) => runs.get(id),
    list: () => [...runs.values()].sort((a, b) => ms(b.startedAt) - ms(a.startedAt)),
    events(id) {
      if (!streams.has(id) && runs.has(id)) streamFor(id);
      return events.get(id) ?? EMPTY_EVENTS;
    },
    subscribe(id, cb) {
      let em = perRun.get(id);
      if (!em) { em = new Emitter(); perRun.set(id, em); }
      if (!streams.has(id)) streamFor(id);
      return em.on(cb);
    },
    subscribeAll: (cb) => runsChanged.on(cb),
    // The plan is edited as JSON; the worker validates it and reopens the gate with what was wrong.
    planEditFormat: 'json',
    approve(id, gateId, editedPlan, approvedPaths, acknowledged, commit) {
      const body = editedPlan ? { decision: 'edit', comment: editedPlan }
        : {
          decision: 'approve', ...(approvedPaths ? { approvedPaths } : {}), ...(acknowledged?.length ? { acknowledged } : {}),
          ...(commit?.choice ? { commit: commit.choice } : {}), ...(commit?.author ? { gitAuthor: commit.author } : {}),
        };
      quietly(call('POST', `/api/runs/${id}/gates/${gateId}`, body));
    },
    trace: (id) => call('GET', `/api/runs/${id}/trace`),
    audit: (id) => call('GET', `/api/runs/${id}/audit`),
    // The endpoint serves only this run's files, and only with this header (a bare <img src> is refused).
    file: (id, fileId) => fetchRunFile(doFetch, base, id, fileId),
    requestChanges(id, gateId, comment, lineComments?: DiffLineComment[]) {
      quietly(call('POST', `/api/runs/${id}/gates/${gateId}`, {
        decision: 'edit',
        comment,
        ...(lineComments?.length ? { lineComments } : {}),
      }));
    },
    reject(id, gateId, reason) {
      quietly(call('POST', `/api/runs/${id}/gates/${gateId}`, { decision: 'reject', comment: reason }));
    },
    stop(id) { quietly(call('POST', `/api/runs/${id}/stop`)); },
    pause(id) { quietly(call('POST', `/api/runs/${id}/pause`)); },
    resume(id) { quietly(call('POST', `/api/runs/${id}/continue`)); },
    recover(id) { quietly(call('POST', `/api/runs/${id}/recover`)); },
    stopHealing(id) { quietly(call('POST', `/api/runs/${id}/heal/stop`)); },
    retryWithHint(id, hint) { quietly(call('POST', `/api/runs/${id}/heal/retry`, { hint })); },
    rollBack: notSupported('Roll back'),
    userEdit: notSupported('Editing a file during a run'),
    steer: notSupported('Steering'),
    raiseCap(id, by) { quietly(call('POST', `/api/runs/${id}/cap`, { by })); },
    startIdeSession: (id) => call<IdeSessionInfo>('POST', `/api/runs/${id}/ide/session`),
    ideState: (id) => call<IdeSyncState>('GET', `/api/runs/${id}/ide/state`),
    startPreviewSession: (id) => call<PreviewSessionInfo>('POST', `/api/runs/${id}/preview/session`),
    exec: (id, req) => call<RunExecResult>('POST', `/api/runs/${id}/exec`, req),
    stopPreviewSession: (id) => call<{ ok: boolean }>('POST', `/api/runs/${id}/preview/stop`),
    snapshots: async (id) => (await call<{ snapshots: SnapshotSummary[] }>('GET', `/api/runs/${id}/snapshots`)).snapshots,
    rewind: (id, snapshotId) => call<{ ok: boolean; restored?: SnapshotSummary }>('POST', `/api/runs/${id}/rewind`, { snapshotId }),
    undoRun: async (id) => {
      const r = await call<UndoRunResult>('POST', `/api/runs/${id}/undo`);
      quietly(Promise.all([loadRuns(), loadChats()]));
      return r;
    },
    projectMap: (id) => call<{ exists: boolean; content: string }>('GET', `/api/runs/${id}/project-map`),
    saveProjectMapNotes: async (id) => {
      const saved = await call<ProjectNotes>('POST', `/api/runs/${id}/project-map/save-notes`);
      return saved;
    },
  };
  const EMPTY_EVENTS: RunEvent[] = [];

  /* ---------------- start ---------------- */

  const hydrate = async () => {
    await Promise.all([loadSettings(), loadProjects(), loadTemplates(), loadApprovalRules()]);
    await loadRuns();
    await loadChats();
    // Runs still moving get their stream now, so lists and badges stay current.
    for (const r of runs.values()) if (!['done', 'failed', 'interrupted'].includes(r.phase)) streamFor(r.id);
  };

  let passcodeState: { enabled: boolean; authenticated: boolean; lockedUntil?: string; retryAfterSeconds?: number } = {
    enabled: false,
    authenticated: true,
  };
  const passcodeChanged = new Emitter();
  const baseAuth = createMockAuth(store, { delayMs: opts.authDelayMs });

  settings = {
    setupComplete: true,
    projectId: null,
    costCap: 2,
    models: {
      prompt_optimizer: 'claude-haiku-5-5', architect: 'claude-opus-5-5', developer: 'claude-sonnet-5-5',
      qa: 'claude-haiku-5-5', security: 'claude-sonnet-5-5', review: 'claude-opus-5-5', devops: 'claude-haiku-5-5',
    },
    approvals: { gateBeforeWrite: false },
    modelKeys: [],
    ideCompletionEnabled: false,
  };

  const initialAuth = await call<{ enabled: boolean; authenticated: boolean; lockedUntil?: string; retryAfterSeconds?: number }>('GET', '/api/auth/status')
    .catch(() => ({ enabled: false, authenticated: true }));
  const initialMe = await call<{ authenticated: boolean; authRequired: boolean; hasUsers: boolean; user: Session | null }>('GET', '/api/users/me')
    .catch(() => ({ authenticated: true, authRequired: false, hasUsers: false, user: null as Session | null }));
  passcodeState = initialAuth;
  let serverSession: Session | null = initialMe.user;
  const setToken = (tok: string | null, remember: boolean) => {
    authToken = tok;
    if (tok && remember) store.set('real.token', tok);
    else store.remove('real.token');
    try {
      if (tok && !remember) window.sessionStorage.setItem('krevu.real.token', tok);
      else window.sessionStorage.removeItem('krevu.real.token');
    } catch { /* blocked */ }
  };
  if ((!passcodeState.enabled || passcodeState.authenticated) && (!initialMe.authRequired || initialMe.authenticated)) {
    await hydrate();
  }

  const realAuthApi = {
    ...baseAuth,
    current: () => serverSession ?? (initialMe.authRequired ? null : baseAuth.current()),
    async signIn(p: { email: string; password: string; remember: boolean }): Promise<SignInResult> {
      try {
        const res = await call<{ ok: boolean; user: Session; token?: string }>('POST', '/api/users/login', p);
        setToken(res.token ?? null, p.remember);
        serverSession = res.user;
        await hydrate();
        passcodeChanged.emit();
        return { ok: true, user: { email: res.user.email, name: res.user.name, role: res.user.role } };
      } catch (e) {
        if (e instanceof ApiRequestError && e.status === 404) return baseAuth.signIn(p);
        return { ok: false, error: e instanceof Error ? e.message : 'Sign-in failed.' };
      }
    },
    async signUp(p: { name?: string; email: string; password: string; remember: boolean }): Promise<SignInResult> {
      try {
        const res = await call<{ ok: boolean; user: Session; token?: string }>('POST', '/api/users/register', p);
        setToken(res.token ?? null, p.remember);
        serverSession = res.user;
        await hydrate();
        passcodeChanged.emit();
        return { ok: true, user: { email: res.user.email, name: res.user.name, role: res.user.role } };
      } catch (e) {
        if (e instanceof ApiRequestError && e.status === 404 && baseAuth.signUp) return baseAuth.signUp(p);
        return { ok: false, error: e instanceof Error ? e.message : 'Could not create account.' };
      }
    },
    signOut() {
      baseAuth.signOut();
      serverSession = null;
      setToken(null, true);
      quietly(call('POST', '/api/users/logout'));
      if (passcodeState.enabled) {
        passcodeState = { ...passcodeState, authenticated: false };
        passcodeChanged.emit();
        quietly(call('POST', '/api/auth/logout'));
      } else {
        passcodeChanged.emit();
      }
    },
    listUsers: async () => (await call<{ users: UserSummary[] }>('GET', '/api/users')).users,
    updateUserRole: async (userId: string, patch: { role?: UserRole; disabled?: boolean }) =>
      (await call<{ ok: boolean; user: UserSummary }>('PATCH', `/api/users/${encodeURIComponent(userId)}`, patch)).user,
    subscribe(cb: () => void) {
      const u1 = baseAuth.subscribe(cb);
      const u2 = passcodeChanged.on(cb);
      return () => { u1(); u2(); };
    },
    passcodeStatus: () => passcodeState,
    async unlockPasscode(passcode: string) {
      try {
        const res = await call<{ ok: boolean; enabled: boolean; authenticated: boolean }>('POST', '/api/auth/unlock', { passcode });
        passcodeState = { enabled: res.enabled, authenticated: res.authenticated };
        await hydrate();
        passcodeChanged.emit();
        return { ok: true };
      } catch (e) {
        if (e instanceof ApiRequestError) {
          const retry = (e.body as unknown as { retryAfterSeconds?: number } | null)?.retryAfterSeconds;
          if (retry) passcodeState = { ...passcodeState, retryAfterSeconds: retry };
          passcodeChanged.emit();
          return { ok: false, message: e.message, retryAfterSeconds: retry };
        }
        return { ok: false, message: 'Could not verify passcode.' };
      }
    },
    async setPasscode(currentPasscode: string | undefined, newPasscode: string) {
      try {
        const res = await call<{ ok: boolean; message?: string }>('PUT', '/api/auth/passcode', { currentPasscode, newPasscode });
        passcodeState = { enabled: true, authenticated: true };
        passcodeChanged.emit();
        return { ok: true, message: res.message };
      } catch (e) {
        return { ok: false, message: e instanceof Error ? e.message : 'Could not update passcode.' };
      }
    },
    async disablePasscode(currentPasscode: string) {
      try {
        const res = await call<{ ok: boolean; message?: string }>('POST', '/api/auth/passcode/disable', { currentPasscode });
        passcodeState = { enabled: false, authenticated: true };
        passcodeChanged.emit();
        return { ok: true, message: res.message };
      } catch (e) {
        return { ok: false, message: e instanceof Error ? e.message : 'Could not disable passcode.' };
      }
    },
  };

  const templatesApi: TemplatesApi = {
    list: () => templateList,
    async create(req: SaveTaskTemplateRequest) {
      const created = await call<TaskTemplate>('POST', '/api/templates', req);
      await loadTemplates();
      return created;
    },
    async update(id: string, req: SaveTaskTemplateRequest) {
      const updated = await call<TaskTemplate>('PUT', `/api/templates/${encodeURIComponent(id)}`, req);
      await loadTemplates();
      return updated;
    },
    async remove(id: string) {
      await call('DELETE', `/api/templates/${encodeURIComponent(id)}`);
      await loadTemplates();
    },
    subscribe: (cb) => templatesChanged.on(cb),
  };

  const approvalRulesApi: ApprovalRulesApi = {
    list: (projectId?: string) => (projectId ? approvalRuleList.filter((r) => r.projectId === projectId) : approvalRuleList),
    async create(req: SaveApprovalRuleRequest) {
      const created = await call<ApprovalRule>('POST', '/api/approval-rules', req);
      await loadApprovalRules();
      return created;
    },
    async update(id: string, req: SaveApprovalRuleRequest) {
      const updated = await call<ApprovalRule>('PUT', `/api/approval-rules/${encodeURIComponent(id)}`, req);
      await loadApprovalRules();
      return updated;
    },
    async remove(id: string) {
      await call('DELETE', `/api/approval-rules/${encodeURIComponent(id)}`);
      await loadApprovalRules();
    },
    subscribe: (cb) => approvalRulesChanged.on(cb),
  };

  const crewApi: CrewApi = {
    get: () => call<CrewStateResponse>('GET', '/api/crew'),
    save: (profile: CrewProfile) => call<CrewStateResponse>('PUT', '/api/crew', profile),
    reset: () => call<CrewStateResponse>('POST', '/api/crew/reset'),
    dryRun: (prompt: string) => call<CrewDryRunResult>('POST', '/api/crew/dry-run', { prompt }),
    runProfile: (runId: string) => call<{ runId: string; profileId: string }>('GET', `/api/runs/${runId}/crew`),
  };

  const vaultApi: VaultApi = {
    skills: (query?: string) => call<{ skills: VaultSkillItem[]; error?: string }>('GET', `/api/vault/skills${query?.trim() ? `?q=${encodeURIComponent(query.trim())}` : ''}`),
  };

  const sandboxApi: SandboxApi = {
    status: () => call<{ dockerRunning: boolean; containers: string[] }>('GET', '/api/sandbox/status'),
  };

  return {
    auth: realAuthApi,
    settings: settingsApi,
    projects: projectsApi,
    chats: chatsApi,
    runs: runsApi,
    templates: templatesApi,
    approvalRules: approvalRulesApi,
    crew: crewApi,
    vault: vaultApi,
    sandbox: sandboxApi,
    close() { for (const s of streams.values()) s.close(); },
  };
}
