import { useEffect, useMemo, useRef, useState } from 'react';
import { useNavigate } from 'react-router';
import { STATUS_WORD, useApi, useLive, type ChatStatus, type ChatSummary } from '../../api';
import { Button } from '../../components/Button';
import { Menu } from '../../components/Menu';
import { toast } from '../../components/toast';
import { ParticleIcon, ParticleRim, StatusDot } from '../../particles/ParticleSurface';
import type { Tone } from '../../particles/surfaceEngine';
import { when } from '../../lib/format';
import { EXAMPLE_PROMPTS } from '../workspace/constants';
import { download, slug } from '../workspace/report';
import { useStartRun } from '../workspace/useStartRun';
import { useWorkspace } from '../workspace/store';
import { groupChats } from './group';
import { useOpenChat } from './useOpenChat';

const TONE: Record<ChatStatus, Tone | null> = { running: 'caution', 'needs-you': 'signal', done: 'pass', failed: 'fail', idle: null };

function Row({ chat }: { chat: ChatSummary }) {
  const api = useApi();
  const open = useOpenChat();
  const [renaming, setRenaming] = useState(false);
  const [title, setTitle] = useState(chat.title);
  const tone = TONE[chat.status];

  const remove = () => {
    api.chats.remove(chat.id);
    toast({ tone: 'pass', text: `Deleted "${chat.title}".`, ms: 6000, action: { label: 'Undo', run: () => api.chats.restore(chat.id) } });
  };

  return (
    <li className="group flex items-start gap-2 rounded-[10px] px-2 py-2 hover:bg-graphite" data-testid="chat-row">
      <div className="min-w-0 flex-1">
        {renaming ? (
          <form onSubmit={(e) => { e.preventDefault(); api.chats.rename(chat.id, title); setRenaming(false); }}>
            <label htmlFor={`rename-${chat.id}`} className="sr-only">New title</label>
            <input id={`rename-${chat.id}`} autoFocus value={title} onChange={(e) => setTitle(e.target.value)} onBlur={() => { api.chats.rename(chat.id, title); setRenaming(false); }} onKeyDown={(e) => { if (e.key === 'Escape') { e.stopPropagation(); setRenaming(false); } }}
              className="h-7 w-full rounded-[7px] bg-ink px-2 text-sm text-bone" />
          </form>
        ) : (
          <button type="button" onClick={() => open(chat.id)} className="block w-full min-w-0 rounded text-left">
            <span className="flex items-center gap-2">
              {chat.pinned && <ParticleIcon name="pin" className="h-3.5 w-3.5" />}
              <span className="truncate text-sm font-medium text-bone">{chat.title}</span>
            </span>
            <span className="mt-0.5 block truncate text-[13px] text-mute">{chat.lastMessage}</span>
            <span className="mt-1 flex items-center gap-2 text-[12px] text-mute">
              {tone && <StatusDot tone={tone} className="h-3.5 w-3.5" />}
              <span className="text-bone">{STATUS_WORD[chat.status]}</span>
              <span>· {chat.projectName}{chat.folderMissing ? ' (folder not found)' : ''}</span>
              <span className="ml-auto shrink-0">{when(chat.updatedAt)}</span>
            </span>
          </button>
        )}
      </div>
      <Menu
        label={`Actions for ${chat.title}`}
        align="right"
        buttonClass="w-8 justify-center px-0"
        button={<ParticleIcon name="more" className="h-4 w-4" />}
        items={[
          { key: 'rename', label: 'Rename', onSelect: () => { setTitle(chat.title); setRenaming(true); } },
          { key: 'pin', label: chat.pinned ? 'Unpin' : 'Pin to top', onSelect: () => api.chats.pin(chat.id, !chat.pinned) },
          { key: 'dup', label: 'Duplicate as new chat', onSelect: () => { void api.chats.duplicate(chat.id).then((d) => toast({ tone: 'pass', text: `Created "${d.title}".` })); } },
          { key: 'export', label: 'Export as Markdown', onSelect: () => download(`krevu-chat-${slug(chat.title)}.md`, api.chats.exportMarkdown(chat.id)) },
          { key: 'archive', label: chat.archived ? 'Unarchive' : 'Archive', onSelect: () => api.chats.archive(chat.id, !chat.archived) },
          { key: 'delete', label: 'Delete', onSelect: remove },
        ]}
      />
    </li>
  );
}

/** Recent chats: a drawer over the pipeline pane, with its own URL (/chats). */
export function ChatsDrawer({ pipelineWidth }: { pipelineWidth: number }) {
  const api = useApi();
  const navigate = useNavigate();
  const { startNew } = useStartRun();
  const [query, setQuery] = useState('');
  const [projectId, setProjectId] = useState('');
  const [status, setStatus] = useState<ChatStatus | ''>('');
  const [archived, setArchived] = useState(false);
  const panel = useRef<HTMLElement>(null);
  const opener = useRef<HTMLElement | null>(null);

  const projects = useLive(api.projects.subscribe, () => api.projects.list());
  const all = useLive(api.chats.subscribe, () => api.chats.list({ includeArchived: true }));
  const chats = useLive(api.chats.subscribe, () => api.chats.list({ query, projectId: projectId || undefined, status: status || undefined, includeArchived: archived }), [query, projectId, status, archived]);
  const groups = useMemo(() => groupChats(archived ? chats.filter((c) => c.archived) : chats), [chats, archived]);
  const close = () => navigate('/');

  useEffect(() => {
    opener.current = document.activeElement as HTMLElement | null;
    panel.current?.querySelector<HTMLInputElement>('#chat-search')?.focus();
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && !document.querySelector('[aria-modal="true"]') && !(e.target as HTMLElement)?.closest?.('[role="menu"]')) { e.preventDefault(); navigate('/'); }
    };
    window.addEventListener('keydown', onKey);
    return () => { window.removeEventListener('keydown', onKey); opener.current?.focus?.(); };
  }, [navigate]);

  return (
    <aside ref={panel} aria-labelledby="chats-title" className="absolute inset-y-0 left-0 z-30 flex p-2" style={{ width: `min(100%, ${Math.max(pipelineWidth, 440)}px)` }} data-testid="chats-drawer">
      <ParticleRim radius={14} className="flex min-h-0 w-full flex-col bg-ink">
        <header className="flex h-12 shrink-0 items-center gap-2 border-b border-line px-3">
          <h2 id="chats-title" className="m-0 text-[15px]">Recent chats</h2>
          <Button
            size="sm"
            onClick={() => {
              const pid = api.settings.get().projectId ?? projectId;
              if (pid) useWorkspace.getState().setChat(pid, null);
              navigate('/');
            }}
            className="ml-auto"
          >
            + New chat
          </Button>
          <button type="button" onClick={close} aria-label="Close recent chats" className="flex h-8 items-center gap-1.5 rounded-[8px] px-2 text-[13px] text-mute hover:text-bone">
            <ParticleIcon name="close" className="h-4 w-4" /> Close <span className="font-mono text-[10px]">Esc</span>
          </button>
        </header>
        {all.length === 0 ? (
          <div className="p-5" role="status">
            <p className="m-0 text-bone">No chats yet.</p>
            <p className="m-0 mt-1 text-sm text-mute">Start one, or try an example.</p>
            <div className="mt-4"><Button variant="primary" onClick={close}>Start a chat</Button></div>
            <div className="mt-4 flex flex-wrap gap-2">
              {EXAMPLE_PROMPTS.map((p) => (
                <button key={p} type="button" onClick={() => { void startNew(p).then((ok) => ok && navigate('/')); }} className="h-8 rounded-full border border-line px-3 text-[13px] text-bone hover:border-mute">{p}</button>
              ))}
            </div>
          </div>
        ) : (
          <>
            <div className="shrink-0 space-y-2 border-b border-line p-3">
              <label htmlFor="chat-search" className="sr-only">Search titles and messages</label>
              <input id="chat-search" type="search" value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Search titles and messages" className="h-9 w-full rounded-[10px] bg-graphite px-3 text-sm text-bone placeholder:text-mute" />
              <div className="flex flex-wrap items-center gap-2">
                <label htmlFor="chat-project" className="sr-only">Project</label>
                <select id="chat-project" value={projectId} onChange={(e) => setProjectId(e.target.value)} className="h-8 rounded-[8px] bg-graphite px-2 text-[13px] text-bone">
                  <option value="">All projects</option>
                  {projects.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
                </select>
                <label htmlFor="chat-status" className="sr-only">Status</label>
                <select id="chat-status" value={status} onChange={(e) => setStatus(e.target.value as ChatStatus | '')} className="h-8 rounded-[8px] bg-graphite px-2 text-[13px] text-bone">
                  <option value="">All statuses</option>
                  {(['running', 'needs-you', 'done', 'failed'] as const).map((s) => <option key={s} value={s}>{STATUS_WORD[s]}</option>)}
                </select>
                <label className="ml-auto flex items-center gap-2 text-[13px] text-bone">
                  <input type="checkbox" checked={archived} onChange={(e) => setArchived(e.target.checked)} className="h-4 w-4 accent-bone" /> Archived
                </label>
              </div>
            </div>
            <div className="min-h-0 flex-1 overflow-y-auto p-2">
              {!groups.length && <p className="m-0 p-3 text-sm text-mute" role="status">{archived ? 'No archived chats.' : 'No chats match.'}</p>}
              {groups.map((g) => (
                <section key={g.name} aria-label={g.name} className="mb-2">
                  <h3 className="m-0 px-2 py-1.5 font-mono text-[11px] font-medium uppercase tracking-normal text-mute">{g.name}</h3>
                  <ul className="m-0 list-none p-0">{g.chats.map((c) => <Row key={c.id} chat={c} />)}</ul>
                </section>
              ))}
            </div>
          </>
        )}
      </ParticleRim>
    </aside>
  );
}
