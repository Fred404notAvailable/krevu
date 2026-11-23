import { useEffect, useMemo, useRef, useState } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { STATUS_WORD, useApi, useLive } from '../../api';
import { Kbd } from '../../components/Button';
import { Dialog } from '../../components/Dialog';
import { fuzzyFilter } from '../../lib/fuzzy';
import { modLabel } from '../../lib/keys';
import { when } from '../../lib/format';
import { isActive } from '../runs/runView';
import { useOpenChat } from '../chats/useOpenChat';
import { useIde } from '../ide/store';
import { NAV } from '../shell/nav';
import { useShell } from '../shell/store';
import { useWorkspace } from '../workspace/store';
import { useCurrent } from '../workspace/useCurrent';

type Group = 'Actions' | 'Screens' | 'Chats' | 'Files' | 'Settings';
const ORDER: Group[] = ['Actions', 'Chats', 'Screens', 'Files', 'Settings'];

interface Command {
  id: string;
  group: Group;
  label: string;
  hint?: string;
  shortcut?: string;
  run: () => void;
  /** Keep the palette open (e.g. "Open recent chat" shows the chats). */
  stay?: boolean;
}

/** Ctrl or Cmd + K from anywhere: screens, chats, files, settings and actions. */
export function CommandPalette() {
  const open = useShell((s) => s.paletteOpen);
  // Mounted only while open, so its search and mode start fresh each time.
  return open ? <Palette /> : null;
}

function Palette() {
  const close = useShell((s) => s.closePalette);
  const toggleRail = useShell((s) => s.toggleRail);
  const api = useApi();
  const navigate = useNavigate();
  const { pathname } = useLocation();
  const cur = useCurrent();
  const openChat = useOpenChat();
  const [q, setQ] = useState('');
  const [mode, setMode] = useState<'all' | 'chats'>('all');
  const [sel, setSel] = useState(0);
  const list = useRef<HTMLUListElement>(null);
  const chats = useLive(api.chats.subscribe, () => api.chats.list().slice(0, 20));

  const commands = useMemo<Command[]>(() => {
    const v = cur.view;
    const chatCmds: Command[] = chats.map((c) => ({ id: `chat:${c.id}`, group: 'Chats', label: c.title, hint: `${STATUS_WORD[c.status]} · ${when(c.updatedAt)}`, run: () => openChat(c.id) }));
    if (mode === 'chats') return chatCmds;
    const actions: Command[] = [
      { id: 'new-run', group: 'Actions', label: 'New run', hint: 'Start from an empty Workspace', run: () => { if (cur.project) useWorkspace.getState().setChat(cur.project.id, null); navigate('/'); } },
      { id: 'open-recent', group: 'Actions', label: 'Open recent chat', hint: 'Show the last chats', stay: true, run: () => { setMode('chats'); setQ(''); setSel(0); } },
      { id: 'open-ide', group: 'Actions', label: 'Open IDE', run: () => navigate('/ide') },
      { id: 'toggle-rail', group: 'Actions', label: 'Toggle rail', hint: 'Collapse or expand the rail', run: toggleRail },
    ];
    if (v?.gate?.kind === 'plan' && cur.runId) actions.unshift({ id: 'approve', group: 'Actions', label: 'Approve plan', shortcut: 'A', run: () => api.runs.approve(cur.runId as string, v.gate?.gateId as string) });
    if (v && isActive(v) && cur.runId) {
      actions.push({ id: 'pause', group: 'Actions', label: 'Pause the run', run: () => api.runs.pause(cur.runId as string) });
      actions.push({ id: 'stop', group: 'Actions', label: 'Stop the run', run: () => api.runs.stop(cur.runId as string) });
    }
    if (v?.status === 'paused' && cur.runId) actions.push({ id: 'resume', group: 'Actions', label: 'Resume the run', run: () => api.runs.resume(cur.runId as string) });
    const screens: Command[] = NAV.map((n) => ({ id: `nav:${n.to}`, group: 'Screens', label: n.label, hint: n.to, run: () => navigate(n.to) }));
    const files: Command[] = cur.files.map((f) => ({
      id: `file:${f.path}`, group: 'Files', label: f.path, hint: f.changed ? 'changed by the crew' : undefined, shortcut: undefined,
      run: () => { if (pathname === '/ide') useIde.getState().open(f.path); else { useWorkspace.getState().openFile(f.path); navigate('/'); } },
    }));
    const settings: Command[] = [
      ['models', 'Models and keys'], ['approvals', 'Approvals'], ['cost', 'Cost cap'], ['developer', 'Developer switches'],
    ].map(([id, label]) => ({ id: `set:${id}`, group: 'Settings', label, run: () => navigate(`/settings#${id}`) }));
    return [...actions, ...chatCmds.slice(0, 8), ...screens, ...files, ...settings];
  }, [api, chats, cur.files, cur.project, cur.runId, cur.view, mode, navigate, openChat, pathname, toggleRail]);

  const results = useMemo(() => {
    const r = fuzzyFilter(commands, q, (c) => c.label);
    // Grouped in a fixed order; within a group, best match first.
    return ORDER.flatMap((g) => r.filter((c) => c.group === g)).slice(0, 40);
  }, [commands, q]);

  const run = (c: Command | undefined) => {
    if (!c) return;
    c.run();
    if (!c.stay) close();
  };

  useEffect(() => {
    list.current?.querySelector(`[data-index="${sel}"]`)?.scrollIntoView({ block: 'nearest' });
  }, [sel]);

  return (
    <Dialog open onClose={() => (mode === 'chats' ? setMode('all') : close())} title="Command palette" align="top" width="w-[min(600px,calc(100vw-32px))]" initialFocus="#palette-input">
      <div className="flex items-center gap-2">
        {mode === 'chats' && <button type="button" onClick={() => setMode('all')} className="h-7 shrink-0 rounded-[7px] bg-graphite px-2 text-[12px] text-bone">Recent chats ×</button>}
        <label htmlFor="palette-input" className="sr-only">Search screens, chats, files, settings and actions</label>
        <input
          id="palette-input"
          role="combobox"
          aria-expanded="true"
          aria-controls="palette-list"
          aria-activedescendant={results[sel] ? `cmd-${sel}` : undefined}
          autoComplete="off"
          value={q}
          onChange={(e) => { setQ(e.target.value); setSel(0); }}
          onKeyDown={(e) => {
            if (e.key === 'ArrowDown') { e.preventDefault(); setSel((s) => Math.min(results.length - 1, s + 1)); }
            if (e.key === 'ArrowUp') { e.preventDefault(); setSel((s) => Math.max(0, s - 1)); }
            if (e.key === 'Enter') { e.preventDefault(); run(results[sel]); }
            if (e.key === 'Backspace' && !q && mode === 'chats') setMode('all');
          }}
          placeholder={mode === 'chats' ? 'Search recent chats' : 'Type a command, screen, chat or file'}
          className="h-10 min-w-0 flex-1 rounded-[10px] bg-graphite px-3 text-sm text-bone placeholder:text-mute"
        />
      </div>
      <ul ref={list} id="palette-list" role="listbox" aria-label="Results" className="m-0 mt-3 max-h-[50vh] list-none overflow-y-auto p-0">
        {results.map((c, i) => {
          const header = i === 0 || results[i - 1].group !== c.group ? c.group : null;
          return (
            <li key={c.id} role="presentation">
              {header && <p className="m-0 px-3 pb-1 pt-2 font-mono text-[11px] uppercase text-mute" role="presentation">{header}</p>}
              <div
                id={`cmd-${i}`}
                data-index={i}
                role="option"
                aria-selected={i === sel}
                onPointerMove={() => setSel(i)}
                onClick={() => run(c)}
                className={`flex cursor-pointer items-center gap-3 rounded-[8px] px-3 py-2 text-sm ${i === sel ? 'bg-graphite text-bone' : 'text-bone'}`}
              >
                <span className={`min-w-0 flex-1 truncate ${c.group === 'Files' ? 'font-mono text-[12px]' : ''}`}>{c.label}</span>
                {c.hint && <span className="shrink-0 truncate text-[12px] text-mute">{c.hint}</span>}
                {c.shortcut && <Kbd>{c.shortcut}</Kbd>}
              </div>
            </li>
          );
        })}
        {!results.length && <li className="px-3 py-2 text-sm text-mute" role="presentation">Nothing matches.</li>}
      </ul>
      <p className="m-0 mt-3 border-t border-line pt-2 text-[12px] text-mute">
        <Kbd>↑</Kbd> <Kbd>↓</Kbd> to move · <Kbd>Enter</Kbd> to open · <Kbd>Esc</Kbd> to close · <Kbd>{modLabel()} K</Kbd> anywhere
      </p>
    </Dialog>
  );
}
