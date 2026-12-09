import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import { useLocation, useNavigate, useSearchParams } from 'react-router';
import { useApi } from '../../api';
import type { AgentId } from '../../api';
import { useMedia } from '../../lib/useMedia';
import { isMod } from '../../lib/keys';
import { NARROW_QUERY } from '../shell/store';
import { TopBarContent } from '../shell/TopBar';
import { ChatsDrawer } from '../chats/ChatsDrawer';
import { ErrorBoundary } from '../../components/ErrorBoundary';
import { EditorPane } from './EditorPane';
import { EmptyWorkspace } from './EmptyWorkspace';
import { useGateShortcuts } from './hooks';
import { MIN, layoutForState, layoutState, useLayout } from './layout';
import { PipelineStrip } from './pipeline/PipelineStrip';
import { RunPanel } from './RunPanel';
import { SplitLayout } from './SplitLayout';
import { TerminalPane } from './TerminalPane';
import { WorkspaceTopBar } from './WorkspaceTopBar';
import { persistChatUi, restoreChatUi, useWorkspace, type NarrowPane } from './store';
import { useCurrent, type Current } from './useCurrent';

/** One click on a pipeline step moves the editor, the terminal and the feed to that step. */
function useSelectStep(cur: Current) {
  const ws = useWorkspace();
  return useCallback((agent: AgentId | null) => {
    ws.select(agent);
    if (!agent) return;
    ws.setTermTab(agent === 'qa' ? 'tests' : 'terminal');
    if (agent === 'architect') { ws.setTab('plan'); return; }
    const mine = Object.entries(cur.view?.files ?? {})
      .filter(([, f]) => f.changedBy === agent || (agent === 'review' && f.crewChanged))
      .sort((a, b) => b[1].changedAt - a[1].changedAt)[0];
    if (mine) ws.openFile(mine[0], agent === 'review' ? 'diff' : 'editor');
  }, [cur.view?.files, ws]);
}

/**
 * The layout follows the run state (density brief, step 5). When the state
 * changes, the centre tab, the terminal and the feed move to what that state
 * needs; anything the user changes after that wins until the next change.
 */
function useStateLayout(cur: Current) {
  const state = layoutState(cur.view, !!cur.chat);
  const gateKind = cur.view?.gate?.kind;
  const healPath = cur.view?.heal?.path ?? cur.view?.handback?.path ?? null;
  const key = `${cur.chat?.id ?? ''}:${state}:${gateKind ?? ''}`;
  const last = useRef<string | null>(null);

  useEffect(() => {
    if (last.current === key) return;
    const first = last.current === null;
    last.current = key;
    const ws = useWorkspace.getState();
    const l = layoutForState(state, gateKind);
    // On first load keep what the chat had open (restored from storage); preserve IDE tab if user opened it.
    if ((!first || !ws.openFiles.length) && ws.tab !== 'ide' && ws.tab !== 'preview') ws.setTab(l.tab);
    if (l.terminal !== 'hidden') ws.setTerminal(l.terminal);
    ws.setTermTab(l.termTab);
    ws.setFeedCollapsed(l.feedCollapsed);
    ws.setFollow(state === 'building');
    if (state === 'finished') {
      // The diff opens on a file the crew changed (not a new one) when there is one.
      const changed = Object.entries(cur.view?.files ?? {}).filter(([, f]) => f.crewChanged);
      ws.setDiffFile((changed.find(([, f]) => f.original !== null) ?? changed[0])?.[0] ?? null);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, state, gateKind]);

  // Tests failing or handed back: the diff shows the proposed patch as soon as there is one.
  useEffect(() => {
    if ((state === 'healing' || state === 'handback') && healPath) useWorkspace.getState().openFile(healPath, 'diff', true);
  }, [state, healPath]);

  // Building: the editor follows the file being written.
  const files = cur.view?.files;
  useEffect(() => {
    const ws = useWorkspace.getState();
    if (state !== 'building' || !ws.follow || !files || ws.tab === 'ide' || ws.tab === 'preview') return;
    const latest = Object.entries(files).filter(([, f]) => f.changedBy !== 'user').sort((a, b) => b[1].changedAt - a[1].changedAt)[0];
    if (latest && (ws.activeFile !== latest[0] || ws.tab !== 'editor')) ws.openFile(latest[0], 'editor', true);
  }, [files, state]);

  return state;
}

const NARROW_PANES: ReadonlyArray<{ id: NarrowPane; label: string }> = [
  { id: 'run', label: 'Run' }, { id: 'code', label: 'Code' }, { id: 'terminal', label: 'Terminal' },
];

/** The Workspace: the pipeline strip, editor and diff, terminal and tests, the run panel. */
export function WorkspacePage() {
  const cur = useCurrent();
  const narrow = useMedia(NARROW_QUERY);
  const { pathname } = useLocation();
  const state = useStateLayout(cur);
  const { layout, setLayout, reset } = useLayout(cur.project?.id ?? '', state);
  const box = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState({ w: 0, h: 0 });
  const pane = useWorkspace((s) => s.narrowPane);
  const setPane = useWorkspace((s) => s.setNarrowPane);
  const terminal = useWorkspace((s) => s.terminal);
  const onSelect = useSelectStep(cur);
  useGateShortcuts(cur.view);

  useEffect(() => { document.title = cur.chat ? `${cur.chat.title} – Krevu` : 'Workspace – Krevu'; }, [cur.chat]);

  // A link to one chat (/?chat=<id>, as scripts\first-real-run.ps1 opens it): open it once its chat is known.
  const [params] = useSearchParams();
  const linked = params.get('chat');
  const api = useApi();
  const setChat = useWorkspace((s) => s.setChat);
  const navigate = useNavigate();
  useEffect(() => {
    if (!linked) return undefined;
    let tries = 0;
    const t = window.setInterval(() => {
      tries += 1;
      const c = api.chats.get(linked);
      if (c) {
        window.clearInterval(t);
        if (api.settings.get().projectId !== c.projectId) api.settings.update({ projectId: c.projectId });
        setChat(c.projectId, c.id);
        navigate('/', { replace: true });
      } else if (tries > 100) window.clearInterval(t);
    }, 100);
    return () => window.clearInterval(t);
  }, [linked, api, setChat, navigate]);

  // Restore this chat's open files after a reload, and keep them saved as they change.
  const chatId = cur.chat?.id ?? null;
  useEffect(() => { restoreChatUi(chatId); }, [chatId]);
  const ui = useWorkspace((s) => `${s.openFiles.join('|')}#${s.activeFile}#${s.diffFile}#${s.tab}`);
  useEffect(() => { persistChatUi(chatId); }, [chatId, ui]);

  // Ctrl or Cmd + J opens and closes the terminal.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (!isMod(e) || e.key.toLowerCase() !== 'j') return;
      e.preventDefault();
      const ws = useWorkspace.getState();
      ws.setTerminal(ws.terminal === 'open' ? 'collapsed' : 'open');
      if (narrow) ws.setNarrowPane('terminal');
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [narrow]);

  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    const ro = new ResizeObserver(() => setSize({ w: el.clientWidth, h: el.clientHeight }));
    ro.observe(el);
    setSize({ w: el.clientWidth, h: el.clientHeight });
    return () => ro.disconnect();
  }, []);

  // A gate on a narrow screen: show the run panel, where the gate card is.
  const gateId = cur.view?.gate?.gateId;
  useEffect(() => { if (gateId && narrow) setPane('run'); }, [gateId, narrow, setPane]);

  return (
    <div ref={box} className="relative h-full min-h-0">
      <TopBarContent><WorkspaceTopBar cur={cur} /></TopBarContent>
      {!cur.chat ? (
        <EmptyWorkspace projectName={cur.project?.name} />
      ) : narrow ? (
        <div className="flex h-full min-h-0 flex-col gap-2 p-2">
          <PipelineStrip view={cur.view} onSelect={(a) => { onSelect(a); if (a) setPane('code'); }} compact />
          <div role="tablist" aria-label="Workspace panes" className="flex shrink-0 gap-1">
            {NARROW_PANES.map((p) => (
              <button key={p.id} type="button" role="tab" aria-selected={pane === p.id} onClick={() => setPane(p.id)} className={`h-8 flex-1 rounded-[8px] text-[13px] ${pane === p.id ? 'bg-graphite text-bone' : 'text-mute'}`}>
                {p.label}{p.id === 'run' && cur.view?.gate ? ' ·' : ''}
              </button>
            ))}
          </div>
          <div className="flex min-h-0 flex-1 flex-col">
            {pane === 'run' && <RunPanel cur={cur} />}
            {pane === 'code' && <EditorPane cur={cur} />}
            {pane === 'terminal' && <TerminalPane view={cur.view} files={cur.files} forceOpen />}
          </div>
        </div>
      ) : (
        <SplitLayout
          width={size.w}
          height={size.h}
          strip={<ErrorBoundary area="the pipeline"><PipelineStrip view={cur.view} onSelect={onSelect} /></ErrorBoundary>}
          editor={<ErrorBoundary area="the editor"><EditorPane cur={cur} /></ErrorBoundary>}
          terminal={<ErrorBoundary area="the terminal"><TerminalPane view={cur.view} files={cur.files} /></ErrorBoundary>}
          terminalMode={terminal}
          editorShare={layout.editor}
          onEditorShare={(v) => setLayout((l) => ({ ...l, editor: v }))}
          onEditorReset={reset}
          mins={{ centre: MIN.centre, editorPx: MIN.editorPx, terminalPx: MIN.terminalPx }}
          right={{
            node: <ErrorBoundary area="the run panel"><RunPanel cur={cur} /></ErrorBoundary>,
            width: layout.run, min: MIN.run, label: 'run panel',
            onWidth: (w) => setLayout((l) => ({ ...l, run: w })), onReset: reset,
          }}
        />
      )}
      {pathname === '/chats' && <ChatsDrawer pipelineWidth={narrow ? size.w : 440} />}
    </div>
  );
}
