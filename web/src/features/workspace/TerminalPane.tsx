import { Fragment, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { agentLabel } from '../../api';
import { Pane, Tabs } from '../../components/Pane';
import { ParticleIcon, StatusDot } from '../../particles/ParticleSurface';
import { modLabel } from '../../lib/keys';
import type { LogLine, RunView } from '../runs/runView';
import { OutputPanel } from './OutputPanel';
import type { ShowcaseFile } from './showcase';
import { useWorkspace } from './store';
import { terminalSummary } from './terminalSummary';

/**
 * One log line. Quiet by default: text in mute. Only a failing test's name and
 * the first line of its error are in the fail colour; the stack stays mute; a
 * run's summary line is bone.
 */
function Line({ l }: { l: LogLine }) {
  const prefix = l.agent ? <span className="text-mute">[{agentLabel(l.agent, l.subagent)}] </span> : null;
  if (l.stream === 'stderr') {
    const [first, second, ...rest] = l.text.split('\n');
    return (
      <>
        <p className="m-0 whitespace-pre-wrap text-fail">{prefix}{first}</p>
        {second !== undefined && <p className="m-0 whitespace-pre-wrap text-fail">{second}</p>}
        {rest.map((r, i) => <p key={i} className="m-0 whitespace-pre-wrap text-mute">{r}</p>)}
      </>
    );
  }
  const summary = /^Tests: /.test(l.text);
  return <p className={`m-0 whitespace-pre-wrap ${summary ? 'text-bone' : 'text-mute'}`}>{prefix}{l.text}</p>;
}

function Logs({ view }: { view: RunView }) {
  const selected = useWorkspace((s) => s.selectedAgent);
  const [shown, setShown] = useState<Record<number, true>>({});
  const end = useRef<HTMLDivElement>(null);
  const logs = useMemo(() => view.logs.filter((l) => !selected || l.agent === selected || (l.stream === 'system' && !l.agent)), [view.logs, selected]);
  useEffect(() => { end.current?.scrollIntoView({ block: 'end' }); }, [logs.length]);

  // Fold each superseded attempt into one line.
  const out: Array<{ key: string; fold?: number; line?: LogLine }> = [];
  let folding: number | undefined;
  for (const l of logs) {
    const run = l.testRun;
    const superseded = run !== undefined && view.testRuns[run]?.superseded && !shown[run];
    if (superseded) {
      if (folding !== run) out.push({ key: `fold-${run}`, fold: run });
      folding = run;
      continue;
    }
    folding = undefined;
    out.push({ key: `l-${l.id}`, line: l });
  }

  return (
    <div role="log" aria-label="Run logs" aria-live="off" className="min-h-0 flex-1 overflow-y-auto px-4 py-3 font-mono text-[12.5px] leading-[19px]">
      {selected && <p className="m-0 text-mute">Showing logs from {agentLabel(selected)}.</p>}
      {!logs.length && <p className="m-0 text-mute">Waiting for output.</p>}
      {out.map((o) => (
        <Fragment key={o.key}>
          {o.fold !== undefined ? (
            <button type="button" onClick={() => setShown((s) => ({ ...s, [o.fold as number]: true }))} className="my-0.5 block rounded font-sans text-[12px] text-mute underline underline-offset-4 hover:text-bone">
              {view.testRuns[o.fold].label} failed (show)
            </button>
          ) : o.line && <Line l={o.line} />}
        </Fragment>
      ))}
      <div ref={end} />
    </div>
  );
}

function Tests({ view }: { view: RunView }) {
  if (!view.tests.length) return <p className="m-0 px-4 py-3 text-[13px] text-mute">No tests have run yet.</p>;
  return (
    <div className="min-h-0 flex-1 overflow-y-auto px-4 py-3">
      <ul className="m-0 list-none p-0" aria-label="Test results">
        {view.tests.map((t) => (
          <li key={t.name} className="flex h-9 items-center gap-2.5">
            {t.status === 'pending' ? <span className="h-4 w-4" /> : <StatusDot tone={t.status === 'pass' ? 'pass' : 'fail'} />}
            <span className={`font-mono text-[12.5px] ${t.status === 'fail' ? 'text-fail' : 'text-bone'}`}>{t.name}</span>
            <span className="ml-auto text-[12px] text-mute">{t.status === 'pass' ? 'Passed' : t.status === 'fail' ? 'Failed' : 'Running'}{t.ms ? <span className="font-mono"> · {t.ms} ms</span> : null}</span>
          </li>
        ))}
      </ul>
      {view.failing && (
        <div className="mt-3 rounded-[10px] bg-graphite px-4 py-3" role="alert">
          <p className="m-0 text-[13px] leading-5 text-bone"><span className="font-mono text-fail">{view.failing.name}</span> failed: {view.failing.message}</p>
          <blockquote className="m-0 mt-2 whitespace-pre-wrap font-mono text-[12.5px] leading-[19px]">
            {view.failing.quote.split('\n').map((q, i) => <span key={i} className={`block ${i === 0 ? 'text-fail' : 'text-mute'}`}>{q}</span>)}
          </blockquote>
        </div>
      )}
    </div>
  );
}

interface TerminalPaneProps {
  view: RunView | null;
  files?: ReadonlyArray<ShowcaseFile>;
  /** Always open, with no collapse button (narrow screens). */
  forceOpen?: boolean;
  /** Open or collapsed, when the page keeps its own state (the IDE); defaults to the Workspace's. */
  mode?: 'open' | 'collapsed';
  onMode?: (m: 'open' | 'collapsed') => void;
  /** A third tab (the IDE's Problems). */
  problems?: { label: string; node: ReactNode };
  /** Extra header buttons (e.g. maximise). */
  headerActions?: ReactNode;
  onHeaderDoubleClick?: () => void;
  headerHint?: string;
}

/**
 * Logs and tests. Collapsed, it is a 32 px status bar that says how the tests
 * stand; Ctrl or Cmd + J or the chevron opens it.
 */
export function TerminalPane({ view, files = [], forceOpen = false, mode: modeProp, onMode, problems, headerActions, onHeaderDoubleClick, headerHint }: TerminalPaneProps) {
  const tab = useWorkspace((s) => s.termTab);
  const setTab = useWorkspace((s) => s.setTermTab);
  const wsMode = useWorkspace((s) => s.terminal);
  const setWsMode = useWorkspace((s) => s.setTerminal);
  const mode = modeProp ?? wsMode;
  const setMode = onMode ?? setWsMode;
  const open = forceOpen || mode === 'open';
  const shownTab = tab === 'problems' && !problems ? 'terminal' : tab;
  const sum = terminalSummary(view);
  const failing = view?.tests.filter((t) => t.status === 'fail').length ?? 0;

  if (!open) {
    return (
      <button
        type="button"
        onClick={() => setMode('open')}
        aria-expanded="false"
        aria-keyshortcuts="Control+J Meta+J"
        className="flex h-8 w-full shrink-0 items-center gap-2.5 rounded-[12px] bg-ink px-4 text-left hover:bg-graphite"
        data-testid="terminal-bar"
      >
        <span className="pane-label">Terminal</span>
        {sum.tone && <StatusDot tone={sum.tone} className="h-3.5 w-3.5" />}
        <span className="min-w-0 flex-1 truncate text-[12px] text-bone" role="status">{sum.text}</span>
        <span className="hidden shrink-0 font-mono text-[11px] text-mute min-[1100px]:inline">{modLabel()} J</span>
        <ParticleIcon name="chevron" className="h-4 w-4 rotate-180" />
        <span className="sr-only">Open the terminal</span>
      </button>
    );
  }

  return (
    <Pane
      title="Terminal"
      onHeaderDoubleClick={onHeaderDoubleClick}
      headerHint={headerHint}
      actions={<>
        <Tabs label="Terminal views" value={shownTab} onChange={setTab} items={[
          { id: 'terminal', label: 'Logs' },
          { id: 'tests', label: failing ? `Tests (${failing} failing)` : 'Tests' },
          { id: 'output', label: 'Output' },
          ...(problems ? [{ id: 'problems' as const, label: problems.label }] : []),
        ]} />
        {headerActions}
        {!forceOpen && (
          <button type="button" onClick={() => setMode('collapsed')} aria-expanded="true" aria-label={`Collapse the terminal (${modLabel()} J)`} className="ml-1 flex h-7 w-7 items-center justify-center rounded-[7px] text-mute hover:text-bone">
            <ParticleIcon name="chevron" className="h-4 w-4" />
          </button>
        )}
      </>}
    >
      {shownTab === 'problems' && problems ? problems.node
        : shownTab === 'output' ? <OutputPanel view={view} files={files} />
        : !view ? <p className="m-0 px-4 py-3 text-[13px] text-mute">Logs appear here when a run starts.</p>
        : shownTab === 'terminal' ? <Logs view={view} /> : <Tests view={view} />}
    </Pane>
  );
}
