import { useState } from 'react';
import { useNavigate } from 'react-router';
import { STATUS_WORD, useApi, useLive } from '../../api';
import { Button } from '../../components/Button';
import { Menu } from '../../components/Menu';
import { ParticleIcon, StatusDot } from '../../particles/ParticleSurface';
import { money, when } from '../../lib/format';
import { isActive, isOpen, statusChip } from '../runs/runView';
import { OpenFolderDialog } from './OpenFolderDialog';
import { useWorkspace } from './store';
import type { Current } from './useCurrent';

export function StatusChip({ cur }: { cur: Current }) {
  const chip = statusChip(cur.view);
  return (
    <span role="status" aria-label={`Run status: ${chip.word}`} className="flex h-8 shrink-0 items-center gap-2 rounded-full bg-graphite px-3 text-[13px] text-bone" data-testid="status-chip">
      {chip.tone && <StatusDot tone={chip.tone} />}
      {chip.word}
    </span>
  );
}

export function ProjectSwitcher({ cur }: { cur: Current }) {
  const api = useApi();
  const projects = useLive(api.projects.subscribe, () => api.projects.list());
  const [open, setOpen] = useState(false);
  return (
    <>
      <Menu
        label={`${cur.project?.name ?? 'No project'}, switch project`}
        button={<><ParticleIcon name="folder" className="h-4 w-4" /><span className="max-w-[140px] truncate font-mono text-[12px]">{cur.project?.name ?? 'No project'}</span><ParticleIcon name="chevron" className="h-3.5 w-3.5" /></>}
        items={projects.map((p) => ({ key: p.id, label: p.name, hint: p.folderExists ? p.folder : 'Folder not found', current: p.id === cur.project?.id, onSelect: () => api.settings.update({ projectId: p.id }) }))}
        footer={<button type="button" role="menuitem" onClick={() => setOpen(true)} className="w-full rounded-[8px] px-2.5 py-2 text-left text-sm text-bone hover:bg-ink">Open an existing folder…</button>}
      />
      <OpenFolderDialog open={open} onClose={() => setOpen(false)} />
    </>
  );
}

/** The current chat's title (click to rename) with a menu of the last five chats. */
export function ChatTitle({ cur }: { cur: Current }) {
  const api = useApi();
  const navigate = useNavigate();
  const setChat = useWorkspace((s) => s.setChat);
  const recent = useLive(api.chats.subscribe, () => api.chats.list().slice(0, 5));
  const [editing, setEditing] = useState(false);
  const [title, setTitle] = useState('');
  const chat = cur.chat;

  const open = (id: string, projectId: string) => {
    if (projectId !== cur.project?.id) api.settings.update({ projectId });
    setChat(projectId, id);
    navigate('/');
  };

  return (
    <div className="flex min-w-0 items-center">
      {chat && editing ? (
        <form onSubmit={(e) => { e.preventDefault(); api.chats.rename(chat.id, title); setEditing(false); }}>
          <label htmlFor="chat-title" className="sr-only">Chat title</label>
          <input id="chat-title" autoFocus value={title} onChange={(e) => setTitle(e.target.value)} onBlur={() => { api.chats.rename(chat.id, title); setEditing(false); }} onKeyDown={(e) => { if (e.key === 'Escape') setEditing(false); }}
            className="h-8 w-[min(260px,40vw)] rounded-[8px] bg-graphite px-2 text-sm text-bone" />
        </form>
      ) : chat ? (
        <button type="button" onClick={() => { setTitle(chat.title); setEditing(true); }} title="Rename this chat" className="h-8 min-w-0 truncate rounded-[8px] px-2 text-[16px] font-medium leading-6 text-bone hover:bg-graphite">
          <span className="sr-only">Chat: </span>{chat.title}
        </button>
      ) : (
        <span className="px-2 text-sm text-mute">New chat</span>
      )}
      <Menu
        label="Recent chats"
        buttonClass="w-8 justify-center px-0"
        button={<ParticleIcon name="chevron" className="h-4 w-4" />}
        items={recent.map((c) => ({ key: c.id, label: c.title, hint: `${STATUS_WORD[c.status]} · ${when(c.updatedAt)}`, current: c.id === chat?.id, onSelect: () => open(c.id, c.projectId) }))}
        footer={
          <div className="space-y-0.5">
            {cur.project && (
              <button
                type="button"
                role="menuitem"
                onClick={() => { setChat(cur.project!.id, null); navigate('/'); }}
                className="w-full rounded-[8px] px-2.5 py-2 text-left text-sm font-medium text-bone hover:bg-ink"
              >
                + New chat
              </button>
            )}
            <button type="button" role="menuitem" onClick={() => navigate('/chats')} className="w-full rounded-[8px] px-2.5 py-2 text-left text-sm text-mute hover:bg-ink hover:text-bone">All chats</button>
          </div>
        }
      />
    </div>
  );
}

/** Top bar for the Workspace: project, chat title, status, Pause and Stop, cost. */
export function WorkspaceTopBar({ cur }: { cur: Current }) {
  const { runs } = useApi();
  const v = cur.view;
  const active = isActive(v);
  const paused = v?.status === 'paused';
  return (
    <div className="flex min-w-0 flex-1 items-center gap-1.5 min-[900px]:gap-2">
      <div className="hidden min-[700px]:block"><ProjectSwitcher cur={cur} /></div>
      <ChatTitle cur={cur} />
      <div className="ml-auto flex shrink-0 items-center gap-2">
        <StatusChip cur={cur} />
        {/* Pause and Stop stay one click away while the crew is moving (UX plan: Running). Quiet ghost buttons. */}
        {v && isOpen(v) && cur.runId && (
          <>
            {paused
              ? <Button size="sm" variant="ghost" icon="play" aria-label="Resume" onClick={() => runs.resume(cur.runId as string)}><span className="max-[1279px]:sr-only">Resume</span></Button>
              : <Button size="sm" variant="ghost" icon="pause" aria-label="Pause" disabled={!active} onClick={() => runs.pause(cur.runId as string)}><span className="max-[1279px]:sr-only">Pause</span></Button>}
            <Button size="sm" variant="ghost" icon="stop" aria-label="Stop" onClick={() => runs.stop(cur.runId as string)}><span className="max-[1279px]:sr-only">Stop</span></Button>
          </>
        )}
        <span className="hidden font-mono text-[12px] text-mute min-[1100px]:inline" aria-label="Cost so far">{money(v?.cost ?? 0)}</span>
      </div>
    </div>
  );
}
