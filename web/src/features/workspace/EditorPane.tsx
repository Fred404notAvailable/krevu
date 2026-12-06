import { lazy, Suspense, useMemo } from 'react';
import { agentLabel } from '../../api';
import { Pane, Tabs } from '../../components/Pane';
import { Markdown } from '../../components/Markdown';
import { Loading } from '../../components/Loading';
import { changedLines } from '../../lib/diff';
import { ReviewPanel, SecurityPanel } from './ChecksPanels';
import { IdePanel } from './IdePanel';
import { PreviewPanel } from './PreviewPanel';
import { TracePanel } from './TracePanel';
import { traceable } from '../runs/trace';
import { GateActions } from './GateCard';
import { useDebouncedWrite } from './hooks';
import { useWorkspace, type EditorTab } from './store';
import type { Current } from './useCurrent';

const CodeEditor = lazy(() => import('../editor/CodeEditor').then((m) => ({ default: m.CodeEditor })));
const DiffView = lazy(() => import('../editor/CodeEditor').then((m) => ({ default: m.DiffView })));

function FileTabs({ cur }: { cur: Current }) {
  const { openFiles, activeFile, openFile, closeFile } = useWorkspace();
  if (!openFiles.length) return null;
  return (
    <div role="tablist" aria-label="Open files" className="flex shrink-0 gap-1 overflow-x-auto border-b border-line px-2 py-1.5">
      {openFiles.map((p) => {
        const f = cur.file(p);
        return (
          <div key={p} className={`flex h-7 shrink-0 items-center rounded-[7px] text-[12px] ${p === activeFile ? 'bg-graphite text-bone' : 'text-mute'}`}>
            <button type="button" role="tab" aria-selected={p === activeFile} onClick={() => openFile(p)} className="h-7 rounded-[7px] pl-2.5 pr-1 font-mono">
              {p.split('/').pop()}{f?.changed && <span className="ml-1 text-mute" aria-label="changed by the crew">•</span>}
            </button>
            <button type="button" aria-label={`Close ${p}`} onClick={() => closeFile(p)} className="h-7 rounded-[7px] px-1.5 text-mute hover:text-bone">×</button>
          </div>
        );
      })}
    </div>
  );
}

/** Plan, Editor and Diff. Code sits on solid ink inside the pane's rim. */
export function EditorPane({ cur }: { cur: Current }) {
  const ws = useWorkspace();
  const { view } = cur;
  const write = useDebouncedWrite(cur.write);
  const changedFiles = useMemo(() => cur.files.filter((f) => f.changed || f.changedBy === 'user'), [cur.files]);
  const gate = view?.gate?.kind === 'plan' ? view.gate : null;
  const active = ws.activeFile ? cur.file(ws.activeFile) : undefined;
  const diffPath = ws.diffFile ?? changedFiles.at(-1)?.path ?? null;
  const diff = diffPath ? cur.file(diffPath) : undefined;
  // While a test heals (or is handed back), the patched file's diff is the proposed patch:
  // the version before the latest change against the patched one.
  const patch = !!diff && (view?.status === 'healing' || view?.status === 'handback') && (view.heal?.path ?? view.handback?.path) === diff.path;
  const diffBase = patch ? diff?.previous ?? '' : diff?.original ?? '';

  const tabs: ReadonlyArray<{ id: EditorTab; label: string }> = [
    { id: 'plan', label: 'Plan' },
    { id: 'editor', label: 'Editor' },
    { id: 'diff', label: changedFiles.length ? `Diff (${changedFiles.length})` : 'Diff' },
    { id: 'ide', label: 'IDE' },
    ...(view ? [{ id: 'preview' as const, label: 'Site' }] : []),
    { id: 'security', label: view?.findings?.some((f) => (f.state ?? 'open') === 'open') ? `Security (${view.findings.filter((f) => (f.state ?? 'open') === 'open').length})` : 'Security' },
    { id: 'review', label: 'Review' },
    // A finished run's trace: where its time, calls and money went (docs/tracing.md).
    ...(traceable(view) ? [{ id: 'trace' as const, label: 'Trace' }] : []),
  ];

  return (
    <Pane title="Code" actions={<Tabs label="Editor views" value={ws.tab} onChange={ws.setTab} items={tabs} />}>
      {ws.tab === 'plan' && (
        <div role="tabpanel" aria-labelledby="tab-plan" className="flex min-h-0 flex-1 flex-col">
          {!view?.plan ? (
            <p className="m-auto p-6 text-center text-sm text-mute">{view ? 'The Architect is writing the plan.' : 'The plan appears here when a run starts.'}</p>
          ) : (
            <>
              <div className="min-h-0 flex-1 overflow-y-auto px-4 py-3">
                {ws.editingPlan && gate ? (
                  <>
                    <label htmlFor="plan-edit" className="font-mono text-[11px] uppercase text-mute">Edit the plan (Markdown)</label>
                    <textarea id="plan-edit" value={ws.planDraft} onChange={(e) => ws.setPlanDraft(e.target.value)} className="mt-2 h-[calc(100%-28px)] min-h-48 w-full resize-none rounded-[10px] bg-graphite p-3 font-mono text-[12px] leading-5 text-bone" />
                  </>
                ) : (
                  <Markdown source={view.plan.markdown} />
                )}
              </div>
              {gate && cur.runId && (
                <div className="flex shrink-0 flex-wrap items-center gap-2 border-t border-line px-3 py-2.5">
                  <GateActions runId={cur.runId} gate={gate} compact />
                </div>
              )}
            </>
          )}
        </div>
      )}

      {ws.tab === 'editor' && (
        <div role="tabpanel" aria-labelledby="tab-editor" className="flex min-h-0 flex-1 flex-col">
          <FileTabs cur={cur} />
          {active ? (
            <Suspense fallback={<Loading label="Loading the editor" />}>
              <CodeEditor
                path={active.path}
                value={active.content}
                readOnly={cur.readOnly}
                marks={active.changed ? changedLines(active.original, active.content) : []}
                onChange={(v) => write(active.path, v)}
              />
            </Suspense>
          ) : (
            <div className="m-auto max-w-sm p-6 text-center text-sm text-mute">
              <p className="m-0">No file open.</p>
              <p className="m-0 mt-1">Click a step in the pipeline, or pick a file below.</p>
              <div className="mt-3 flex flex-wrap justify-center gap-2">
                {cur.files.slice(0, 6).map((f) => (
                  <button key={f.path} type="button" onClick={() => ws.openFile(f.path)} className="rounded font-mono text-[12px] text-bone underline underline-offset-4">{f.path}</button>
                ))}
              </div>
            </div>
          )}
          {active && cur.runId && view && view.status !== 'done' && view.status !== 'failed' && (
            <p className="m-0 shrink-0 border-t border-line px-3 py-1.5 text-[12px] text-mute">Editing pauses the run at the next safe step. {active.changedBy && active.changed ? `Last changed by ${agentLabel(active.changedBy)}.` : ''}</p>
          )}
        </div>
      )}

      {ws.tab === 'security' && <SecurityPanel view={view ?? null} />}
      {ws.tab === 'review' && <ReviewPanel view={view ?? null} />}
      {ws.tab === 'trace' && <TracePanel view={view ?? null} />}
      {ws.tab === 'ide' && <IdePanel cur={cur} />}
      {ws.tab === 'preview' && <PreviewPanel cur={cur} />}

      {ws.tab === 'diff' && (
        <div role="tabpanel" aria-labelledby="tab-diff" className="flex min-h-0 flex-1 flex-col">
          {changedFiles.length ? (
            <>
              <div className="flex shrink-0 items-center gap-2 border-b border-line px-3 py-1.5">
                <label htmlFor="diff-file" className="text-[12px] text-mute">File</label>
                <select id="diff-file" value={diffPath ?? ''} onChange={(e) => ws.setDiffFile(e.target.value)} className="h-7 rounded-[7px] bg-graphite px-2 font-mono text-[12px] text-bone">
                  {changedFiles.map((f) => <option key={f.path} value={f.path}>{f.path}</option>)}
                </select>
                <span className="ml-auto text-[12px] text-mute">{patch ? `Proposed patch${view?.heal ? `, attempt ${view.heal.attempt} of ${view.heal.max}` : ''}` : diff?.original === null ? 'New file' : 'Changes since the run started'}</span>
              </div>
              {diff && (
                <Suspense fallback={<Loading label="Loading the diff" />}>
                  <DiffView path={diff.path} original={diffBase} modified={diff.content} />
                </Suspense>
              )}
            </>
          ) : (
            <p className="m-auto p-6 text-center text-sm text-mute">No changes yet. Diffs appear as the crew writes files.</p>
          )}
        </div>
      )}
    </Pane>
  );
}
