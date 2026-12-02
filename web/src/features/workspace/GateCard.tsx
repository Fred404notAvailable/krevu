import { useState } from 'react';
import { useApi } from '../../api';
import { Button, Kbd } from '../../components/Button';
import { Markdown } from '../../components/Markdown';
import { ParticleRim, ParticleSurface } from '../../particles/ParticleSurface';
import { money } from '../../lib/format';
import type { OpenGate, RunView } from '../runs/runView';
import { planDraft, useWorkspace } from './store';

/** Approve, Edit and Reject. Shortcuts A, E and R work anywhere outside a text field. */
export function GateActions({ runId, gate, compact = false }: { runId: string; gate: OpenGate; compact?: boolean }) {
  const { runs } = useApi();
  const ws = useWorkspace();
  const [reason, setReason] = useState('');
  const approve = () => {
    const edited = gate.kind === 'plan' && ws.editingPlan ? ws.planDraft : undefined;
    runs.approve(runId, gate.gateId, edited);
    ws.stopEditPlan();
    ws.setRejecting(false);
  };
  const edit = () => {
    if (gate.kind === 'plan') {
      if (ws.editingPlan) { ws.stopEditPlan(); return; }
      const md = runs.events(runId).filter((e) => e.type === 'plan.proposed').at(-1);
      ws.startEditPlan(md?.type === 'plan.proposed' ? planDraft(runs.planEditFormat, md.payload.markdown, md.payload.plan) : '');
    } else {
      const files = Object.keys(runs.events(runId).reduce<Record<string, true>>((m, e) => (e.type === 'file.changed' ? { ...m, [e.payload.path]: true } : m), {}));
      if (files[0]) ws.openFile(files[0]);
    }
  };
  const sendReject = () => {
    if (!reason.trim()) return;
    runs.reject(runId, gate.gateId, reason.trim());
    setReason('');
    ws.setRejecting(false);
    ws.stopEditPlan();
  };

  if (ws.rejecting && !compact) {
    return (
      <form className="w-full" onSubmit={(e) => { e.preventDefault(); sendReject(); }}>
        <label htmlFor="reject-reason" className="text-[13px] text-bone">Why? The {gate.kind === 'plan' ? 'Architect revises the plan' : 'crew reads this'} with your reason.</label>
        <textarea id="reject-reason" autoFocus rows={2} value={reason} onChange={(e) => setReason(e.target.value)} onKeyDown={(e) => { if (e.key === 'Escape') ws.setRejecting(false); if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); sendReject(); } }}
          placeholder="Use sessions instead of JWT…" className="mt-2 block w-full resize-none rounded-[10px] bg-graphite px-3 py-2 text-sm text-bone" />
        <div className="mt-2 flex gap-2">
          <Button size="sm" variant="primary" type="submit" disabled={!reason.trim()}>Send reason</Button>
          <Button size="sm" onClick={() => ws.setRejecting(false)}>Cancel</Button>
        </div>
      </form>
    );
  }

  const label = gate.kind === 'plan' ? 'Approve plan' : gate.kind === 'write' ? 'Approve write' : 'Approve changes';
  return (
    <div className="flex flex-wrap items-center gap-2">
      <Button size="sm" variant={compact ? 'secondary' : 'primary'} kbd="A" onClick={approve} aria-keyshortcuts="a">{ws.editingPlan && gate.kind === 'plan' ? 'Approve edited plan' : label}</Button>
      {gate.kind !== 'write' && <Button size="sm" kbd="E" onClick={edit} aria-keyshortcuts="e">{ws.editingPlan && gate.kind === 'plan' ? 'Stop editing' : 'Edit'}</Button>}
      <Button size="sm" kbd="R" onClick={() => { ws.setRejecting(true); ws.setNarrowPane('run'); }} aria-keyshortcuts="r">Reject</Button>
    </div>
  );
}

/** The approval gate, pinned at the top of the run panel: what is decided, the plan or diff, the cost. */
export function GateCard({ view }: { view: RunView }) {
  const gate = view.gate as OpenGate;
  const ws = useWorkspace();
  const excerpt = gate.kind === 'plan' && view.plan
    ? view.plan.markdown.split('\n').filter((l) => l.startsWith('- ')).slice(0, 4).join('\n')
    : '';
  return (
    <ParticleRim radius={12} as="section" aria-labelledby="gate-title" className="shrink-0 bg-graphite p-4" data-testid="gate-card">
      <div className="flex items-start gap-3">
        <ParticleSurface shape="handoff" as="span" aria-hidden="true" className="block h-14 w-[88px] shrink-0" />
        <div className="min-w-0 flex-1">
          <p className="m-0 font-mono text-[11px] uppercase text-mute">Needs you</p>
          <h3 id="gate-title" className="m-0 mt-0.5 font-sans text-[15px] font-semibold tracking-normal">{gate.title}</h3>
          <p className="m-0 mt-1 text-[13px] text-mute">{gate.detail}</p>
        </div>
      </div>
      {/* The Plan tab already shows the plan beside the card; on a phone the card carries the gist. */}
      {excerpt && <div className="mt-2 rounded-[10px] bg-ink px-3 py-1 min-[900px]:hidden"><Markdown source={excerpt} /></div>}
      {gate.kind === 'review' && view.review && (
        <ul className="m-0 mt-2 list-none space-y-0.5 rounded-[10px] bg-ink px-3 py-2">
          {view.review.files.map((f) => (
            <li key={f}><button type="button" onClick={() => ws.openFile(f, 'diff')} className="rounded font-mono text-[12px] text-bone underline underline-offset-4">{f}</button></li>
          ))}
        </ul>
      )}
      <p className="m-0 mt-2 text-[13px] text-bone">
        Estimated cost {money(gate.estimatedCost)} · so far {money(view.cost)}
        {gate.kind === 'plan' && <> · <button type="button" className="rounded underline underline-offset-4" onClick={() => ws.setTab('plan')}>Read the full plan</button></>}
      </p>
      <div className="mt-3">
        <GateActions runId={view.runId} gate={gate} />
      </div>
      <p className="m-0 mt-2 text-[12px] text-mute">Shortcuts: <Kbd>A</Kbd> approve{gate.kind !== 'write' && <>, <Kbd>E</Kbd> edit</>}, <Kbd>R</Kbd> reject.</p>
    </ParticleRim>
  );
}
