import { lazy, Suspense, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { Button, Kbd } from '../../components/Button';
import { Dialog } from '../../components/Dialog';
import { Loading } from '../../components/Loading';
import { Pane, Tabs } from '../../components/Pane';
import { toast } from '../../components/toast';
import { ParticleIcon, StatusDot } from '../../particles/ParticleSurface';
import { changedLines, countChanges } from '../../lib/diff';
import { fuzzyFilter, searchFiles } from '../../lib/fuzzy';
import { isMod, modLabel } from '../../lib/keys';
import { useMedia } from '../../lib/useMedia';
import { NARROW_QUERY } from '../shell/store';
import { TopBarContent } from '../shell/TopBar';
import { useDebouncedWrite, useGateShortcuts } from '../workspace/hooks';
import { RunPanel } from '../workspace/RunPanel';
import { TerminalPane } from '../workspace/TerminalPane';
import { StatusChip } from '../workspace/WorkspaceTopBar';
import { useCurrent, type Current, type VfsFile } from '../workspace/useCurrent';
import { useIde } from './store';
import { IDE_DEFAULT, IDE_MIN, useIdeLayout } from './layout';
import { SplitLayout } from '../workspace/SplitLayout';
import { useWorkspace } from '../workspace/store';

const CodeEditor = lazy(() => import('../editor/CodeEditor').then((m) => ({ default: m.CodeEditor })));
const DiffView = lazy(() => import('../editor/CodeEditor').then((m) => ({ default: m.DiffView })));

/** Files as a tree: folders first, each file with a marker if the crew changed it. */
function FileTree({ files }: { files: VfsFile[] }) {
  const open = useIde((s) => s.open);
  const accepted = useIde((s) => s.accepted);
  const tree = useMemo(() => {
    const dirs = new Map<string, VfsFile[]>();
    for (const f of files) {
      const d = f.path.includes('/') ? f.path.slice(0, f.path.lastIndexOf('/')) : '';
      dirs.set(d, [...(dirs.get(d) ?? []), f]);
    }
    return [...dirs.entries()].sort(([a], [b]) => (a === '' ? 1 : b === '' ? -1 : a.localeCompare(b)));
  }, [files]);
  return (
    <ul className="m-0 list-none p-1" aria-label="Files">
      {tree.map(([dir, fs]) => (
        <li key={dir || '.'}>
          {dir && <p className="m-0 flex items-center gap-1.5 px-2 pt-2 font-mono text-[11px] text-mute"><ParticleIcon name="folder" className="h-3.5 w-3.5" />{dir}</p>}
          <ul className="m-0 list-none p-0">
            {fs.map((f) => (
              <li key={f.path}>
                <button type="button" onClick={() => open(f.path)} className={`flex h-7 w-full items-center gap-2 rounded-[6px] text-left font-mono text-[12px] text-bone hover:bg-graphite ${dir ? 'pl-6 pr-2' : 'px-2'}`}>
                  <span className="truncate">{f.path.split('/').pop()}</span>
                  {f.changed && !accepted[f.path] && <span className="ml-auto shrink-0 font-sans text-[11px] text-mute">{f.original === null ? 'new' : 'changed'}<span className="sr-only"> by the crew</span></span>}
                </button>
              </li>
            ))}
          </ul>
        </li>
      ))}
    </ul>
  );
}

function SearchPanel({ files }: { files: VfsFile[] }) {
  const [q, setQ] = useState('');
  const open = useIde((s) => s.open);
  const results = useMemo(() => searchFiles(files, q), [files, q]);
  return (
    <div className="p-2">
      <label htmlFor="ide-search" className="sr-only">Search across files</label>
      <input id="ide-search" type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Search across files" className="h-8 w-full rounded-[8px] bg-graphite px-2.5 text-[13px] text-bone placeholder:text-mute" />
      <p className="m-0 mt-2 px-1 text-[12px] text-mute" role="status">{q.trim().length < 2 ? 'Type at least 2 characters.' : `${results.length} result${results.length === 1 ? '' : 's'}`}</p>
      <ul className="m-0 mt-1 list-none p-0">
        {results.map((r) => (
          <li key={`${r.path}:${r.line}`}>
            <button type="button" onClick={() => open(r.path, { line: r.line })} className="block w-full rounded-[6px] px-2 py-1 text-left hover:bg-graphite">
              <span className="block font-mono text-[11px] text-mute">{r.path}:{r.line}</span>
              <span className="block truncate font-mono text-[12px] text-bone">{r.text}</span>
            </button>
          </li>
        ))}
      </ul>
    </div>
  );
}

function GitPanel({ files }: { files: VfsFile[] }) {
  const ide = useIde();
  const [msg, setMsg] = useState('');
  const [committed, setCommitted] = useState<Record<string, string>>({});
  const changed = files.filter((f) => f.content !== (f.original ?? '') && committed[f.path] !== f.content);
  return (
    <div className="p-2">
      <div className="flex items-center gap-2 px-1">
        <label htmlFor="git-branch" className="text-[12px] text-mute">Branch</label>
        <select id="git-branch" value={ide.branch} onChange={(e) => { ide.setBranch(e.target.value); toast({ tone: 'pass', text: `Switched to ${e.target.value}.` }); }} className="h-7 flex-1 rounded-[7px] bg-graphite px-2 font-mono text-[12px] text-bone">
          <option value="main">main</option>
          <option value="krevu/run">krevu/run</option>
        </select>
      </div>
      <p className="m-0 mt-3 px-1 font-mono text-[11px] uppercase text-mute">Changes ({changed.length})</p>
      <ul className="m-0 mt-1 list-none p-0">
        {changed.map((f) => {
          const c = countChanges(f.original, f.content);
          return (
            <li key={f.path}>
              <button type="button" onClick={() => ide.open(f.path, { diff: true })} className="flex w-full items-center gap-2 rounded-[6px] px-2 py-1 text-left font-mono text-[12px] text-bone hover:bg-graphite">
                <span className="w-3 text-mute" aria-label={f.original === null ? 'added' : 'modified'}>{f.original === null ? 'A' : 'M'}</span>
                <span className="truncate">{f.path}</span>
                <span className="ml-auto shrink-0 text-[11px]"><span className="text-pass">+{c.added}</span> <span className="text-fail">−{c.removed}</span></span>
              </button>
            </li>
          );
        })}
        {!changed.length && <li className="px-2 py-1 text-[13px] text-mute">Nothing to commit.</li>}
      </ul>
      {changed.length > 0 && (
        <form className="mt-3 px-1" onSubmit={(e) => {
          e.preventDefault();
          if (!msg.trim()) return;
          setCommitted({ ...committed, ...Object.fromEntries(changed.map((f) => [f.path, f.content])) });
          toast({ tone: 'pass', text: `Committed ${changed.length} files to ${ide.branch}.`, detail: 'Mock git: nothing left this machine.' });
          setMsg('');
        }}>
          <label htmlFor="commit-msg" className="sr-only">Commit message</label>
          <input id="commit-msg" value={msg} onChange={(e) => setMsg(e.target.value)} placeholder="Commit message" className="h-8 w-full rounded-[8px] bg-graphite px-2.5 text-[13px] text-bone placeholder:text-mute" />
          <div className="mt-2"><Button size="sm" type="submit" disabled={!msg.trim()}>Commit</Button></div>
        </form>
      )}
    </div>
  );
}

function CrewChange({ cur, file }: { cur: Current; file: VfsFile }) {
  const ide = useIde();
  if (!file.changed || ide.accepted[file.path]) return null;
  const c = countChanges(file.original, file.content);
  return (
    <div className="flex shrink-0 flex-wrap items-center gap-2 border-b border-line bg-graphite px-3 py-1.5 text-[12px]" role="region" aria-label="Crew change">
      <span className="text-bone">Crew change: {file.original === null ? 'new file' : `${c.added} lines added, ${c.removed} removed`}</span>
      <span className="ml-auto flex gap-2">
        <Button size="sm" onClick={() => { ide.accept(file.path); toast({ tone: 'pass', text: `Accepted the change to ${file.path}.` }); }}>Accept</Button>
        <Button size="sm" onClick={() => { cur.write(file.path, file.original ?? ''); ide.accept(file.path); toast({ tone: 'caution', text: `Reverted ${file.path}.`, detail: 'Recorded as your edit.' }); }}>Revert</Button>
      </span>
    </div>
  );
}

function EditorGroupView({ cur, index }: { cur: Current; index: number }) {
  const ide = useIde();
  const g = ide.groups[index];
  const write = useDebouncedWrite(cur.write);
  const f = g.active ? cur.file(g.active) : undefined;
  return (
    <div className={`flex min-h-0 min-w-0 flex-1 flex-col ${ide.groups.length > 1 && ide.focused === index ? 'bg-ink' : ''}`} onFocusCapture={() => ide.focus(index)} onPointerDown={() => ide.focus(index)}>
      <div role={g.files.length ? "tablist" : undefined} aria-label={g.files.length ? `Editor group ${index + 1}` : undefined} className="flex h-9 shrink-0 items-center gap-1 overflow-x-auto border-b border-line px-1.5">
        {g.files.map((p) => (
          <div key={p} className={`flex h-7 shrink-0 items-center rounded-[7px] text-[12px] ${p === g.active ? 'bg-graphite text-bone' : 'text-mute'}`}>
            <button type="button" role="tab" aria-selected={p === g.active} onClick={() => ide.open(p)} className="h-7 rounded-[7px] pl-2.5 pr-1 font-mono">{p.split('/').pop()}</button>
            <button type="button" aria-label={`Close ${p}`} onClick={() => ide.close(index, p)} className="h-7 rounded-[7px] px-1.5 text-mute hover:text-bone">×</button>
          </div>
        ))}
        {!g.files.length && <span className="px-2 text-[12px] text-mute">No file open</span>}
      </div>
      {f ? (
        <>
          <CrewChange cur={cur} file={f} />
          <Suspense fallback={<Loading label="Loading the editor" />}>
            {g.diff
              ? <DiffView path={f.path} original={f.original ?? ''} modified={f.content} />
              : <CodeEditor path={f.path} value={f.content} readOnly={cur.readOnly} line={ide.focused === index ? ide.line : undefined}
                  marks={f.changed && !ide.accepted[f.path] ? changedLines(f.original, f.content) : []}
                  onChange={(v) => write(f.path, v)} />}
          </Suspense>
        </>
      ) : (
        <p className="m-auto p-6 text-center text-sm text-mute">Open a file from the explorer, or press <Kbd>{modLabel()} P</Kbd>.</p>
      )}
    </div>
  );
}

function QuickOpen({ files }: { files: VfsFile[] }) {
  const ide = useIde();
  const [q, setQ] = useState('');
  const [sel, setSel] = useState(0);
  const results = useMemo(() => fuzzyFilter(files, q, (f) => f.path).slice(0, 12), [files, q]);
  const pick = (p: string) => { ide.open(p); ide.setQuickOpen(false); setQ(''); };
  return (
    <Dialog open={ide.quickOpen} onClose={() => ide.setQuickOpen(false)} title="Quick open" align="top" width="w-[min(560px,calc(100vw-32px))]">
      <label htmlFor="quick-open" className="sr-only">Open a file by name</label>
      <input id="quick-open" role="combobox" aria-expanded="true" aria-controls="quick-open-list" aria-activedescendant={results[sel] ? `qo-${sel}` : undefined}
        value={q} onChange={(e) => { setQ(e.target.value); setSel(0); }} placeholder="Open a file by name"
        onKeyDown={(e) => {
          if (e.key === 'ArrowDown') { e.preventDefault(); setSel((s) => Math.min(results.length - 1, s + 1)); }
          if (e.key === 'ArrowUp') { e.preventDefault(); setSel((s) => Math.max(0, s - 1)); }
          if (e.key === 'Enter' && results[sel]) { e.preventDefault(); pick(results[sel].path); }
        }}
        className="h-10 w-full rounded-[10px] bg-graphite px-3 text-sm text-bone placeholder:text-mute" />
      <ul id="quick-open-list" role="listbox" aria-label="Files" className="m-0 mt-2 list-none p-0">
        {results.map((f, i) => (
          <li key={f.path} id={`qo-${i}`} role="option" aria-selected={i === sel} onClick={() => pick(f.path)} className={`cursor-pointer rounded-[8px] px-3 py-1.5 font-mono text-[12px] ${i === sel ? 'bg-graphite text-bone' : 'text-mute'}`}>
            {f.path}
          </li>
        ))}
        {!results.length && <li className="px-3 py-1.5 text-sm text-mute">No file matches.</li>}
      </ul>
    </Dialog>
  );
}

/** The Problems tab of the terminal: the failing test, in words. */
function Problems({ cur }: { cur: Current }) {
  const f = cur.view?.failing;
  return (
    <div className="min-h-0 flex-1 overflow-y-auto px-4 py-3 text-[13px] leading-5">
      {f ? (
        <div className="flex items-start gap-2.5" role="alert">
          <StatusDot tone="fail" className="mt-0.5 h-4 w-4" />
          <div>
            <p className="m-0 text-bone"><span className="font-mono text-fail">{f.name}</span>: {f.message}</p>
            <p className="m-0 mt-1 font-mono text-[12.5px] text-fail">{f.quote.split('\n')[0]}</p>
          </div>
        </div>
      ) : <p className="m-0 text-mute">No problems.</p>}
    </div>
  );
}

/** A small icon button in a pane header (collapse, maximise). The label is the tooltip and the accessible name. */
function HeaderButton({ label, icon, onClick, pressed, testId }: { label: string; icon: 'collapse' | 'expand' | 'maximise' | 'restore'; onClick: () => void; pressed?: boolean; testId?: string }) {
  return (
    <button type="button" onClick={onClick} aria-label={label} title={label} aria-pressed={pressed} data-testid={testId}
      className="flex h-7 w-7 shrink-0 items-center justify-center rounded-[7px] text-mute hover:bg-graphite hover:text-bone">
      <ParticleIcon name={icon} className="h-4 w-4" />
    </button>
  );
}

type Maximised = 'editor' | 'terminal' | null;

/** The IDE: explorer, editors (split), terminal and problems, and the chat dock. Same files and run as the Workspace. */
export function IdePage() {
  const cur = useCurrent();
  const ide = useIde();
  const narrow = useMedia(NARROW_QUERY);
  const { layout, set } = useIdeLayout();
  const [maximised, setMaximised] = useState<Maximised>(null);
  const box = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState({ w: 0, h: 0 });
  useGateShortcuts(cur.view);
  const mod = modLabel();

  useEffect(() => { document.title = 'IDE – Krevu'; }, []);

  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    const measure = () => setSize({ w: el.clientWidth, h: el.clientHeight });
    const ro = new ResizeObserver(measure);
    ro.observe(el);
    measure();
    return () => ro.disconnect();
  }, [narrow]);

  // Shortcuts: Ctrl or Cmd + P quick open, + B explorer, + J terminal; Escape restores a maximised pane.
  const latest = useRef({ layout, maximised, set });
  useEffect(() => { latest.current = { layout, maximised, set }; });
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const k = e.key.toLowerCase();
      const l = latest.current;
      if (isMod(e) && k === 'p') { e.preventDefault(); useIde.getState().setQuickOpen(true); return; }
      if (isMod(e) && k === 'b') { e.preventDefault(); l.set({ explorerCollapsed: !l.layout.explorerCollapsed }); return; }
      if (isMod(e) && k === 'j') {
        e.preventDefault();
        if (l.maximised === 'terminal') { setMaximised(null); l.set({ terminal: 'collapsed' }); return; }
        l.set({ terminal: l.layout.terminal === 'open' ? 'collapsed' : 'open' });
        return;
      }
      if (e.key === 'Escape' && l.maximised && !document.querySelector('[aria-modal="true"]')) setMaximised(null);
    };
    window.addEventListener('keydown', onKey, true);
    return () => window.removeEventListener('keydown', onKey, true);
  }, []);

  // A failing test opens the terminal by itself, on Tests, at about 35 % height.
  const failing = !!cur.view?.failing;
  const wasFailing = useRef(false);
  useEffect(() => {
    if (failing && !wasFailing.current) {
      latest.current.set({ terminal: 'open', editor: IDE_DEFAULT.editor });
      useWorkspace.getState().setTermTab('tests');
    }
    wasFailing.current = failing;
  }, [failing]);

  const toggleMax = (p: 'editor' | 'terminal') => setMaximised((m) => (m === p ? null : p));
  const hint = 'Double-click to maximise; Escape restores';

  const explorer = (
    <Pane title="Explorer" actions={!narrow && <HeaderButton label={`Collapse the explorer (${mod} B)`} icon="collapse" onClick={() => set({ explorerCollapsed: true })} testId="collapse-explorer" />}>
      {/* The tabs get their own row, so the label and the tabs never overlap. */}
      <div className="flex shrink-0 items-center border-b border-line/60 px-2 py-1.5">
        <Tabs label="Explorer views" value={ide.explorerTab} onChange={ide.setExplorerTab} items={[{ id: 'files', label: 'Files' }, { id: 'search', label: 'Search' }, { id: 'git', label: 'Git' }]} />
      </div>
      <div className="min-h-0 flex-1 overflow-y-auto">
        {ide.explorerTab === 'files' && <FileTree files={cur.files} />}
        {ide.explorerTab === 'search' && <SearchPanel files={cur.files} />}
        {ide.explorerTab === 'git' && <GitPanel files={cur.files} />}
      </div>
    </Pane>
  );
  const editors = (
    <Pane
      title="Editor"
      onHeaderDoubleClick={narrow ? undefined : () => toggleMax('editor')}
      headerHint={narrow ? undefined : hint}
      actions={<>
        {!narrow && layout.explorerCollapsed && <Button size="sm" variant="ghost" icon="folder" onClick={() => set({ explorerCollapsed: false })} aria-label={`Show the explorer (${mod} B)`} data-testid="show-explorer">Explorer</Button>}
        <Button size="sm" variant="ghost" icon="split" onClick={ide.toggleSplit} aria-pressed={ide.groups.length > 1}>{ide.groups.length > 1 ? 'Single view' : 'Split'}</Button>
        {!narrow && <HeaderButton label={maximised === 'editor' ? 'Restore the editor (Escape)' : 'Maximise the editor'} icon={maximised === 'editor' ? 'restore' : 'maximise'} pressed={maximised === 'editor'} onClick={() => toggleMax('editor')} testId="maximise-editor" />}
      </>}
    >
      <div className="flex min-h-0 flex-1 divide-x divide-line">
        {ide.groups.map((_, i) => <EditorGroupView key={i} cur={cur} index={i} />)}
      </div>
    </Pane>
  );
  const terminal = (
    <TerminalPane
      view={cur.view}
      files={cur.files}
      forceOpen={narrow || maximised === 'terminal'}
      mode={layout.terminal}
      onMode={(m) => set({ terminal: m })}
      problems={{ label: cur.view?.failing ? 'Problems (1)' : 'Problems', node: <Problems cur={cur} /> }}
      onHeaderDoubleClick={narrow ? undefined : () => toggleMax('terminal')}
      headerHint={narrow ? undefined : hint}
      headerActions={!narrow && <HeaderButton label={maximised === 'terminal' ? 'Restore the terminal (Escape)' : 'Maximise the terminal'} icon={maximised === 'terminal' ? 'restore' : 'maximise'} pressed={maximised === 'terminal'} onClick={() => toggleMax('terminal')} testId="maximise-terminal" />}
    />
  );
  const dock = (
    <RunPanel cur={cur} headerActions={<HeaderButton label="Hide the chat" icon="expand" onClick={() => set({ dockCollapsed: true })} testId="collapse-dock" />} />
  );
  const showChat = (
    <button type="button" onClick={() => set({ dockCollapsed: false })} aria-expanded="false" data-testid="show-chat"
      className="flex h-full w-9 flex-col items-center gap-2 rounded-[12px] bg-ink pt-3 text-[12px] text-mute hover:text-bone">
      <ParticleIcon name="chats" className="h-5 w-5" />
      <span className="[writing-mode:vertical-rl]">Show chat{cur.view?.gate ? ' (needs you)' : ''}</span>
    </button>
  );

  return (
    <div ref={box} className="h-full min-h-0">
      <TopBarContent>
        <div className="flex min-w-0 flex-1 items-center gap-2">
          <span className="truncate font-mono text-[12px] text-bone">{cur.project?.name ?? 'No project'}</span>
          <span className="flex shrink-0 items-center gap-1 text-[12px] text-mute"><ParticleIcon name="branch" className="h-3.5 w-3.5" />{ide.branch}</span>
          <div className="ml-auto flex shrink-0 items-center gap-2">
            <StatusChip cur={cur} />
            <Button size="sm" onClick={() => toast({ tone: 'signal', text: 'Open in VS Code arrives in a later version.', detail: 'For now, open the project folder in VS Code yourself.' })}>
              <span className="max-[899px]:sr-only">Open in VS Code</span><span className="min-[900px]:hidden" aria-hidden="true">VS Code</span>
            </Button>
            <button type="button" onClick={() => ide.setQuickOpen(true)} className="hidden h-8 items-center whitespace-nowrap rounded-[8px] px-2 text-[13px] text-mute hover:text-bone min-[1100px]:flex">Quick open <span className="ml-2"><Kbd>{mod} P</Kbd></span></button>
          </div>
        </div>
      </TopBarContent>

      {narrow ? (
        <div className="flex h-full min-h-0 flex-col p-2">
          <div role="tablist" aria-label="IDE panes" className="mb-2 flex shrink-0 gap-1">
            {(['files', 'editor', 'terminal', 'chat'] as const).map((p) => (
              <button key={p} type="button" role="tab" aria-selected={ide.narrowPane === p} onClick={() => ide.setNarrowPane(p)} className={`h-8 flex-1 rounded-[8px] text-[13px] capitalize ${ide.narrowPane === p ? 'bg-graphite text-bone' : 'text-mute'}`}>{p}</button>
            ))}
          </div>
          <div className="flex min-h-0 flex-1 flex-col">
            {ide.narrowPane === 'files' && explorer}
            {ide.narrowPane === 'editor' && editors}
            {ide.narrowPane === 'terminal' && terminal}
            {ide.narrowPane === 'chat' && <RunPanel cur={cur} />}
          </div>
        </div>
      ) : (
        <SplitLayout
          width={size.w}
          height={size.h}
          maximised={maximised}
          editor={editors}
          terminal={terminal}
          terminalMode={maximised === 'terminal' ? 'open' : layout.terminal}
          editorShare={layout.editor}
          onEditorShare={(v) => set({ editor: v })}
          onEditorReset={() => set({ editor: IDE_DEFAULT.editor })}
          mins={{ centre: IDE_MIN.centre, editorPx: IDE_MIN.editorPx, terminalPx: IDE_MIN.terminalPx }}
          left={{
            node: explorer, width: layout.explorer, min: IDE_MIN.explorer, collapsed: layout.explorerCollapsed, label: 'explorer',
            onWidth: (w) => set({ explorer: w }), onReset: () => set({ explorer: IDE_DEFAULT.explorer }),
          }}
          right={{
            node: dock, width: layout.dock, min: IDE_MIN.dock, collapsed: layout.dockCollapsed, collapsedNode: showChat, label: 'chat dock',
            onWidth: (w) => set({ dock: w }), onReset: () => set({ dock: IDE_DEFAULT.dock }),
          }}
        />
      )}
      <QuickOpen files={cur.files} />
    </div>
  );
}
