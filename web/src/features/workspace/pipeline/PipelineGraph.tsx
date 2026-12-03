import { useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { AGENTS, SUBAGENTS, type AgentId } from '../../../api';
import { ParticleIcon, ParticleSurface } from '../../../particles/ParticleSurface';
import type { Polyline } from '../../../particles/surfaceShapes';
import type { NodeState, RunView } from '../../runs/runView';
import { STATE_WORD } from '../constants';
import { useWorkspace } from '../store';

/**
 * Columns, left to right, one per agent in the order a run reaches them. The
 * Developer's subagents, which run in parallel, are listed under its node.
 */
const COLS: AgentId[][] = AGENTS.map((a) => [a.id]);
const EDGES: Array<[AgentId, AgentId]> = AGENTS.slice(1).map((a, i) => [AGENTS[i].id, a.id]);
const NODE = 36;
const ROW = 96;

function layout(w: number) {
  const h = COLS.reduce((m, c) => Math.max(m, c.length), 1) * ROW;
  const pos: Record<string, { x: number; y: number }> = {};
  COLS.forEach((col, c) => col.forEach((id, r) => {
    pos[id] = { x: (w * (c + 0.5)) / COLS.length, y: (h * (r + 0.5)) / col.length - 12 };
  }));
  // Lines leave a node's right side and reach the next node's left side, at node
  // height, so they never cross the labels under the nodes.
  const lines: Polyline[] = EDGES.map(([a, b]) => {
    const p = pos[a], q = pos[b];
    const x0 = p.x + NODE / 2 + 6, x1 = q.x - NODE / 2 - 6, xm = (x0 + x1) / 2;
    const pts: [number, number][] = [];
    for (let t = 0; t <= 1.0001; t += 0.05) {
      const u = 1 - t;
      pts.push([
        u * u * u * x0 + 3 * u * u * t * xm + 3 * u * t * t * xm + t * t * t * x1,
        u * u * u * p.y + 3 * u * u * t * p.y + 3 * u * t * t * q.y + t * t * t * q.y,
      ]);
    }
    return pts;
  });
  return { pos, lines, height: h };
}

/**
 * The full pipeline graph, on demand (click the strip or press G). Each agent is
 * a particle cluster with its name and state in words. Clicking a node opens its
 * file, logs and tool calls. Escape closes.
 */
export function PipelineGraph({ view, onSelect, onClose }: { view: RunView | null; onSelect: (a: AgentId | null) => void; onClose: () => void }) {
  const box = useRef<HTMLDivElement>(null);
  const [w, setW] = useState(0);
  const selected = useWorkspace((s) => s.selectedAgent);

  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    const ro = new ResizeObserver(() => setW(el.clientWidth));
    ro.observe(el);
    setW(el.clientWidth);
    el.querySelector<HTMLElement>('button[data-node]')?.focus();
    return () => ro.disconnect();
  }, []);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); onClose(); } };
    window.addEventListener('keydown', onKey, true);
    return () => window.removeEventListener('keydown', onKey, true);
  }, [onClose]);

  const g = useMemo(() => layout(w), [w]);

  return (
    <section role="dialog" aria-label="Pipeline graph" className="absolute inset-x-0 top-[52px] z-20 flex max-h-[420px] flex-col rounded-[12px] bg-graphite" data-testid="pipeline-graph">
      <header className="flex h-10 shrink-0 items-center gap-2 border-b border-line/60 px-4">
        <h2 className="pane-label m-0">Pipeline</h2>
        <p className="m-0 min-w-0 flex-1 truncate text-[12px] text-mute">Choose a step to open its file, logs and tool calls.</p>
        <button type="button" onClick={onClose} className="flex h-7 items-center gap-1.5 rounded-[7px] px-2 text-[12px] text-mute hover:text-bone">
          <ParticleIcon name="close" className="h-3.5 w-3.5" /> Close <span className="font-mono text-[10px]">Esc</span>
        </button>
      </header>
      <div ref={box} className="relative min-h-0 overflow-y-auto px-4 py-4">
        {w > 0 && (
          <div className="relative" style={{ height: g.height }}>
            <ParticleSurface shape="lines" lines={g.lines} aria-hidden="true" className="pointer-events-none absolute inset-0" />
            {AGENTS.map(({ id, label }) => {
              const st: NodeState = view ? view.nodes[id] : 'waiting';
              const p = g.pos[id];
              const failed = view?.failedNode === id;
              const word = failed ? (view?.status === 'healing' ? 'Healing' : 'Failed') : STATE_WORD[st];
              const isSel = selected === id;
              return (
                <div key={id} className="absolute flex w-[104px] flex-col items-center" style={{ left: p.x - 52, top: p.y - NODE / 2 }}>
                  <ParticleSurface
                    as="span"
                    shape="cluster"
                    aria-hidden="true"
                    tone={st === 'gate' ? 'signal' : undefined}
                    dim={st === 'waiting'}
                    flicker={st === 'running'}
                    scattered={failed}
                    className="block h-9 w-9"
                    data-agent={id}
                    data-state={failed ? 'failed' : st}
                  />
                  <button
                    type="button"
                    data-node={id}
                    onClick={() => { onSelect(isSel ? null : id); onClose(); }}
                    aria-pressed={isSel}
                    aria-label={`${label} ${word}, show its file, logs and tool calls`}
                    className={`mt-1 flex flex-col items-center rounded-[6px] px-1.5 py-0.5 ${isSel ? 'bg-ink' : ''}`}
                  >
                    <span className="text-[12px] leading-4 text-bone">{label}</span>
                    <span className="text-[12px] leading-4 text-mute">{word}</span>
                  </button>
                  {id === 'developer' && view && (
                    <ul className="m-0 mt-1 list-none p-0 text-center" aria-label="Developer subagents">
                      {SUBAGENTS.filter((s) => view.subagents[s.id]).map((s) => (
                        <li key={s.id} data-subagent={s.id} data-state={view.subagents[s.id]} className="text-[11px] leading-4 text-mute">
                          {s.label}: {STATE_WORD[view.subagents[s.id] ?? 'waiting']}
                          {view.subagentFiles[s.id] && <span className="block font-mono text-[10px] text-bone" data-subagent-file>{view.subagentFiles[s.id]!.split('/').pop()}</span>}
                        </li>
                      ))}
                    </ul>
                  )}
                </div>
              );
            })}
          </div>
        )}
      </div>
    </section>
  );
}
