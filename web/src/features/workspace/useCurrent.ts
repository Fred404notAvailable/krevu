import { useCallback, useMemo } from 'react';
import { useApi, useLive, useSettings, type AgentId, type ChatSummary, type Project } from '../../api';
import { useRunView } from '../runs/hooks';
import { isOpen, type RunView } from '../runs/runView';
import { useWorkspace } from './store';

export interface VfsFile {
  path: string;
  content: string;
  /** Changed by this chat's latest run. */
  changed: boolean;
  changedBy?: AgentId | 'user';
  original: string | null;
  previous: string | null;
}

export interface Current {
  project: Project | undefined;
  chat: ChatSummary | undefined;
  runId: string | null;
  view: RunView | null;
  /** Project files with this run's changes on top (the virtual file system). */
  files: VfsFile[];
  file(path: string): VfsFile | undefined;
  readOnly: boolean;
  /** Save an edit: a moving run records it and pauses at the next safe step. */
  write(path: string, content: string): void;
}

/** The current project, chat, run and virtual file system for the Workspace and the IDE. */
export function useCurrent(): Current {
  const api = useApi();
  const settings = useSettings();
  const projectId = settings.projectId ?? '';
  const project = useLive(api.projects.subscribe, () => api.projects.get(projectId), [projectId]);
  const chatId = useWorkspace((s) => s.chatByProject[projectId] ?? null);
  const chat = useLive(api.chats.subscribe, () => (chatId ? api.chats.get(chatId) : undefined), [chatId]);
  const runId = chat?.runIds.at(-1) ?? null;
  const view = useRunView(runId);
  const base = useLive(api.projects.subscribe, () => api.projects.files(projectId), [projectId]);

  const files = useMemo<VfsFile[]>(() => {
    const map = new Map<string, VfsFile>();
    for (const f of base) map.set(f.path, { path: f.path, content: f.content, changed: false, original: f.content, previous: f.content });
    for (const [path, f] of Object.entries(view?.files ?? {})) {
      map.set(path, { path, content: f.current, changed: f.crewChanged, changedBy: f.changedBy, original: f.original, previous: f.previous });
    }
    return [...map.values()].sort((a, b) => a.path.localeCompare(b.path));
  }, [base, view?.files]);

  const readOnly = !!chat?.folderMissing;
  const open = isOpen(view);
  const write = useCallback((path: string, content: string) => {
    if (readOnly) return;
    if (runId && open) api.runs.userEdit(runId, path, content);
    else api.projects.writeFile(projectId, path, content);
  }, [api, runId, projectId, readOnly, open]);

  const file = useCallback((path: string) => files.find((f) => f.path === path), [files]);

  return { project, chat, runId, view, files, file, readOnly, write };
}
