import type { ChatFilter, ChatsApi } from '../interfaces.ts';
import type { Chat, ChatMessage, ChatStatus, ChatSummary, Project, RunSummary } from '../types.ts';
import { STATUS_WORD } from '../types.ts';
import { titleFromPrompt } from './script.ts';
import { Emitter, uid, type KeyValueStore } from './storage.ts';

interface StoredChat extends Chat {
  deletedAt?: number;
}

export interface MockChats extends ChatsApi {
  appendAt(id: string, msg: Omit<ChatMessage, 'id' | 'at'>, at: number): void;
  addRun(id: string, runId: string, at?: number): void;
  /** Add a chat with a given history (demo data). */
  seed(chat: Omit<Chat, 'id'>): Chat;
  clear(): void;
  notify(): void;
}

/** Chats longer than this offer to summarise. */
export const LONG_CHAT = 40;

export function chatStatus(run: RunSummary | undefined): ChatStatus {
  if (!run) return 'idle';
  switch (run.phase) {
    case 'done': return 'done';
    case 'failed':
    case 'handback': return 'failed';
    case 'plan-gate':
    case 'write-gate':
    case 'review-gate': return 'needs-you';
    default: return run.paused ? 'needs-you' : 'running';
  }
}

export function createMockChats(
  store: KeyValueStore,
  deps: { run: (id: string) => RunSummary | undefined; project: (id: string) => Project | undefined; now?: () => number },
): MockChats {
  const changed = new Emitter();
  const now = deps.now ?? (() => Date.now());
  // Deleted chats are kept 10 s for Undo, then purged on the next load.
  let chats = store.get<StoredChat[]>('chats', []).filter((c) => !c.deletedAt || now() - c.deletedAt < 10_000);
  const save = () => { store.set('chats', chats); changed.emit(); };
  const find = (id: string) => chats.find((c) => c.id === id);
  const update = (id: string, f: (c: StoredChat) => StoredChat) => {
    chats = chats.map((c) => (c.id === id ? f(c) : c));
    save();
  };

  const summarize = (c: StoredChat): ChatSummary => {
    const run = deps.run(c.runIds.at(-1) ?? '');
    const project = deps.project(c.projectId);
    const last = c.messages.at(-1);
    return {
      ...c,
      status: chatStatus(run),
      lastMessage: last ? last.text : 'No messages yet.',
      projectName: project?.name ?? 'Unknown project',
      folderMissing: project ? !project.folderExists : true,
    };
  };

  const matches = (c: ChatSummary, f: ChatFilter) => {
    if (c.archived && !f.includeArchived) return false;
    if (f.projectId && c.projectId !== f.projectId) return false;
    if (f.status && c.status !== f.status) return false;
    const q = f.query?.trim().toLowerCase();
    if (q && !c.title.toLowerCase().includes(q) && !c.messages.some((m) => m.text.toLowerCase().includes(q))) return false;
    return true;
  };

  const appendAt = (id: string, msg: Omit<ChatMessage, 'id' | 'at'>, at: number) => {
    update(id, (c) => ({ ...c, updatedAt: Math.max(c.updatedAt, at), messages: [...c.messages, { ...msg, id: uid('msg'), at }] }));
  };

  const create = (p: Omit<Chat, 'id'>): Chat => {
    const c: StoredChat = { id: uid('chat'), ...p };
    chats = [c, ...chats];
    save();
    return c;
  };

  return {
    list(filter = {}) {
      return chats
        .filter((c) => !c.deletedAt)
        .map(summarize)
        .filter((c) => matches(c, filter))
        .sort((a, b) => Number(b.pinned) - Number(a.pinned) || b.updatedAt - a.updatedAt);
    },
    get(id) {
      const c = find(id);
      return c && !c.deletedAt ? summarize(c) : undefined;
    },
    async create({ projectId, prompt }) {
      const t = now();
      return create({
        title: titleFromPrompt(prompt), projectId, createdAt: t, updatedAt: t, pinned: false, archived: false,
        messages: [{ id: uid('msg'), role: 'user', text: prompt.trim(), at: t }], runIds: [],
      });
    },
    append(id, msg) { appendAt(id, msg, now()); },
    appendAt,
    addRun(id, runId, at = now()) { update(id, (c) => ({ ...c, runIds: [...c.runIds, runId], updatedAt: Math.max(c.updatedAt, at) })); },
    rename(id, title) { if (title.trim()) update(id, (c) => ({ ...c, title: title.trim() })); },
    pin(id, pinned) { update(id, (c) => ({ ...c, pinned })); },
    archive(id, archived) { update(id, (c) => ({ ...c, archived })); },
    remove(id) { update(id, (c) => ({ ...c, deletedAt: now() })); },
    restore(id) { update(id, (c) => ({ ...c, deletedAt: undefined })); },
    async duplicate(id) {
      const c = find(id);
      if (!c) throw new Error('No such chat');
      const t = now();
      return create({ ...c, title: `${c.title} (copy)`, createdAt: t, updatedAt: t, pinned: false, archived: false, runIds: [], messages: c.messages.slice(0, 1).map((m) => ({ ...m, id: uid('msg'), at: t })) });
    },
    exportMarkdown(id) {
      const c = find(id);
      if (!c) return '';
      const s = summarize(c);
      const lines = [`# ${c.title}`, '', `Project: ${s.projectName} · Status: ${STATUS_WORD[s.status]} · Exported ${new Date(now()).toISOString()}`, ''];
      for (const m of c.messages) {
        lines.push(`**${m.role === 'user' ? 'You' : m.role === 'crew' ? 'Crew' : 'Krevu'}** · ${new Date(m.at).toISOString()}`, '', m.text, '');
      }
      return lines.join('\n');
    },
    async summarize(id, mode) {
      const c = find(id);
      if (!c) throw new Error('No such chat');
      const t = now();
      const first = c.messages[0]?.text ?? c.title;
      const summary: ChatMessage = {
        id: uid('msg'), role: 'system', at: t,
        text: `Summary of ${c.messages.length} earlier messages: started with "${first}". ${c.messages.filter((m) => m.role === 'user').length} requests from you, the latest: "${[...c.messages].reverse().find((m) => m.role === 'user')?.text ?? first}".`,
      };
      if (mode === 'continue') {
        update(id, (x) => ({ ...x, messages: [summary, ...x.messages.slice(-4)], updatedAt: t }));
        return find(id) as Chat;
      }
      return create({ title: `${c.title} (continued)`, projectId: c.projectId, createdAt: t, updatedAt: t, pinned: false, archived: false, messages: [summary], runIds: [] });
    },
    seed(chat) { return create(chat); },
    clear() { chats = []; save(); },
    notify() { changed.emit(); },
    subscribe: (cb) => changed.on(cb),
  };
}
