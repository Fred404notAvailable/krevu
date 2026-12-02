import { Fragment, useCallback, useEffect, useState } from 'react';
import { agentLabel, type AgentId } from '../../../api';
import { ParticleSurface } from '../../../particles/ParticleSurface';
import { duration } from '../../../lib/format';
import { isTyping } from '../../../lib/keys';
import type { RunView } from '../../runs/runView';
import { useWorkspace } from '../store';
import { agentsDone, stepsFor } from './model';
import { PipelineGraph } from './PipelineGraph';

/** One step: a small particle cluster (status-dot size), the label and the state in words. */
function StepMark({ id, label, state, word, compact }: { id: string; label: string; state: string; word: string; compact: boolean }) {
  return (
    <span className="flex shrink-0 items-center gap-2" data-step={id} data-state={state}>
      <ParticleSurface
        as="span"
        shape="cluster"
        aria-hidden="true"
        tone={state === 'gate' ? 'signal' : undefined}
        dim={state === 'waiting'}
        flicker={state === 'running'}
        scattered={state === 'failed' || state === 'healing'}
        className="block h-3.5 w-3.5"
      />
      <span className="text-[12px] leading-4 text-bone">{label}</span>
      <span className={`text-[12px] leading-4 text-mute ${compact && state !== 'running' && state !== 'gate' && state !== 'healing' ? 'sr-only' : ''}`}>{word}</span>
    </span>
  );
}

/**
 * The pipeline as a 44 px strip across the top of the centre area. Clicking it,
 * or pressing G, opens the full graph. A finished run collapses to one line.
 */
export function PipelineStrip({ view, onSelect, compact = false }: { view: RunView | null; onSelect: (a: AgentId | null) => void; compact?: boolean }) {
  const [open, setOpen] = useState(false);
  const selected = useWorkspace((s) => s.selectedAgent);
  const steps = stepsFor(view);
  const finished = view?.status === 'done' || view?.status === 'failed';
  const { done, total } = agentsDone(view);
  const close = useCallback(() => setOpen(false), []);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key.toLowerCase() !== 'g' || e.ctrlKey || e.metaKey || e.altKey || isTyping(e) || document.querySelector('[aria-modal="true"]')) return;
      e.preventDefault();
      setOpen((o) => !o);
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  const summary = finished
    ? view?.status === 'done'
      ? `${done} of ${total} steps done · ${duration(view.finished?.durationMs ?? 0)}`
      : `${view?.failure?.message ?? 'Stopped.'} · ${done} of ${total} steps done`
    : null;

  return (
    <div className="relative shrink-0">
      <div className="flex h-11 items-center gap-3 rounded-[12px] bg-ink px-4 min-[1600px]:px-5">
        <button
          type="button"
          onClick={() => setOpen((o) => !o)}
          aria-expanded={open}
          aria-keyshortcuts="g"
          aria-label={`Pipeline: ${summary ?? steps.map((s) => `${s.label.replace(/ · \d+$/, '')} ${s.word}`).join(', ')}. Show the graph`}
          className="flex h-8 min-w-0 shrink-0 items-center gap-2.5 rounded-[8px] px-1 hover:bg-graphite"
          data-testid="pipeline-strip"
        >
          <span className="pane-label sr-only min-[1100px]:not-sr-only">Pipeline</span>
          {summary ? (
            <span className="text-[13px] leading-5 text-bone">{summary}</span>
          ) : (
            steps.map((s, i) => (
              <Fragment key={s.id}>
                {i > 0 && <span aria-hidden="true" className="text-[12px] text-mute">→</span>}
                <StepMark id={s.id} label={s.label} state={s.state} word={s.word} compact={compact} />
              </Fragment>
            ))
          )}
        </button>
        {!summary && view && (
          <p role="status" className="m-0 min-w-0 flex-1 truncate text-[12px] leading-4 text-mute" title={view.doing}>{view.doing}</p>
        )}
        {selected && (
          <button type="button" onClick={() => onSelect(null)} className="ml-auto shrink-0 rounded px-1.5 text-[12px] text-mute underline underline-offset-4 hover:text-bone">
            Showing {agentLabel(selected)} · show all
          </button>
        )}
        {!compact && <span className="ml-auto hidden shrink-0 font-mono text-[11px] text-mute min-[1100px]:inline">G for the graph</span>}
      </div>
      {open && <PipelineGraph view={view} onSelect={onSelect} onClose={close} />}
    </div>
  );
}
