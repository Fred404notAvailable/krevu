import { VisualCheck } from './VisualCheck';
import { useState } from 'react';
import { useApi } from '../../api';
import { Button, Kbd } from '../../components/Button';
import { Markdown } from '../../components/Markdown';
import { ParticleRim, ParticleSurface } from '../../particles/ParticleSurface';
import { money } from '../../lib/format';
import type { OpenGate, RunView } from '../runs/runView';
import { GateGit } from './GateGit';
import { Counters, ReviewVerdict, SecurityFindings } from './GateReview';
import { blockingFindings, gitBlock, validAcks, type AckDraft, type GitAnswer } from './gateRules';
import type { DiffLineComment } from '../../api/types';
import type { Acknowledgement } from '../../api/generated/contracts';
import { InlineDiff } from './RunPanel';
import { planDraft, useWorkspace } from './store';

/** Approve, Edit and Reject. Shortcuts A, E and R work anywhere outside a text field. */
export function GateActions({ runId, gate, compact = false, approvedPaths, acknowledged, blocked, git, lineComments, onClearComments }: {
  runId: string; gate: OpenGate; compact?: boolean; approvedPaths?: string[]; acknowledged?: Acknowledgement[]; git?: GitAnswer;
  lineComments?: DiffLineComment[]; onClearComments?: () => void;
  /** Why Approve is disabled (an open critical finding), or nothing. */
  blocked?: string;
}) {
  const { runs } = useApi();
  const ws = useWorkspace();
  const [reason, setReason] = useState('');
  const [changing, setChanging] = useState(false);
  const [changes, setChanges] = useState('');
  const canRequest = gate.kind === 'review' && !!runs.requestChanges;
  const approve = () => {
    const edited = gate.kind === 'plan' && ws.editingPlan ? ws.planDraft : undefined;
    if (blocked) return;
    const commit = gate.kind === 'review' && git
      ? { choice: git.choice ?? undefined, author: git.name.trim() && git.email.trim() ? { name: git.name.trim(), email: git.email.trim() } : undefined }
      : undefined;
    runs.approve(runId, gate.gateId, edited, gate.kind === 'review' ? approvedPaths : undefined, gate.kind === 'review' ? acknowledged : undefined, commit);
    ws.stopEditPlan();
    ws.setRejecting(false);
  };
  const sendChanges = () => {
    if ((!changes.trim() && !(lineComments?.length)) || !runs.requestChanges) return;
    runs.requestChanges(runId, gate.gateId, changes.trim(), lineComments);
    setChanges('');
    setChanging(false);
    onClearComments?.();
  };
  const edit = () => {
    if (canRequest) { setChanging(true); return; }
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

  if (changing && !compact) {
    return (
      <form className="w-full" onSubmit={(e) => { e.preventDefault(); sendChanges(); }}>
        <label htmlFor="request-changes" className="text-[13px] text-bone">What should the crew change? The Developer works on it and the tests run again.</label>
        <textarea id="request-changes" autoFocus rows={2} value={changes} onChange={(e) => setChanges(e.target.value)} onKeyDown={(e) => { if (e.key === 'Escape') setChanging(false); if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); sendChanges(); } }}
          placeholder="Answer 410 for a user that was deleted…" className="mt-2 block w-full resize-none rounded-[10px] bg-graphite px-3 py-2 text-sm text-bone" />
        <div className="mt-2 flex gap-2">
          <Button size="sm" variant="primary" type="submit" disabled={!changes.trim() && !(lineComments?.length)}>Request changes{lineComments?.length ? ` (${lineComments.length} inline)` : ''}</Button>
          <Button size="sm" onClick={() => setChanging(false)}>Cancel</Button>
        </div>
      </form>
    );
  }

  const label = gate.kind === 'plan' ? 'Approve plan' : gate.kind === 'write' ? 'Approve write' : approvedPaths ? `Approve ${approvedPaths.length} file${approvedPaths.length === 1 ? '' : 's'}` : 'Approve changes';
  return (
    <div className="flex flex-wrap items-center gap-2">
      <Button size="sm" variant={compact ? 'secondary' : 'primary'} kbd="A" onClick={approve} aria-keyshortcuts="a" disabled={!!blocked}
        data-testid={gate.kind === 'review' && !compact ? 'gate-approve' : undefined} title={blocked}>{ws.editingPlan && gate.kind === 'plan' ? 'Approve edited plan' : label}</Button>
      {gate.kind !== 'write' && <Button size="sm" kbd="E" onClick={edit} aria-keyshortcuts="e">{ws.editingPlan && gate.kind === 'plan' ? 'Stop editing' : canRequest ? 'Request changes' : 'Edit'}</Button>}
      <Button size="sm" kbd="R" onClick={() => { ws.setRejecting(true); ws.setNarrowPane('run'); }} aria-keyshortcuts="r">Reject</Button>
    </div>
  );
}

/** The approval gate, pinned at the top of the run panel: what is decided, the plan or diff, the cost. */
export function GateCard({ view }: { view: RunView }) {
  const gate = view.gate as OpenGate;
  const { runs } = useApi();
  const ws = useWorkspace();
  // Gate 2 with the real diff: every changed file is kept unless the person unticks it.
  const [dropped, setDropped] = useState<string[]>([]);
  const [acked, setAcked] = useState<AckDraft>({});
  const [lineComments, setLineComments] = useState<DiffLineComment[]>([]);
  const [commentLine, setCommentLine] = useState<Record<string, string>>({});
  const [commentBody, setCommentBody] = useState<Record<string, string>>({});
  const acks = validAcks(acked);
  const onAck = (id: string, reason: string | null) => setAcked((x) => {
    const next = { ...x };
    if (reason === null) delete next[id]; else next[id] = reason;
    return next;
  });
  const [git, setGit] = useState<GitAnswer>({ choice: null, name: '', email: '' });
  const diff = gate.kind === 'review' ? view.review?.diff : undefined;
  const kept = diff ? diff.map((d) => d.path).filter((p) => !dropped.includes(p)) : undefined;
  const blocking = gate.kind === 'review' ? blockingFindings(view.findings, kept, acks.map((a) => a.id)) : [];
  const blocked = blocking.length
    ? `Acknowledge ${blocking.length === 1 ? 'the critical finding' : `the ${blocking.length} critical findings`}, with a reason, first, or leave ${blocking.length === 1 ? 'its file' : 'their files'} out.`
    : gate.kind === 'review' ? gitBlock(view, kept, git) : undefined;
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
      {gate.kind === 'review' && view.review && !diff && (
        <ul className="m-0 mt-2 list-none space-y-0.5 rounded-[10px] bg-ink px-3 py-2">
          {view.review.files.map((f) => (
            <li key={f}><button type="button" onClick={() => ws.openFile(f, 'diff')} className="rounded font-mono text-[12px] text-bone underline underline-offset-4">{f}</button></li>
          ))}
        </ul>
      )}
      {gate.kind === 'review' && view.review && !diff && (
        <div className="mt-2 rounded-[10px] bg-ink px-3 py-2" data-testid="review-summary">
          <Counters counters={view.review.counters} />
          <SecurityFindings view={view} acked={acked} onAck={onAck} />
          <ReviewVerdict view={view} onCite={(f) => ws.openFile(f, 'diff')} />
        </div>
      )}
      {gate.kind === 'review' && <VisualCheck view={view} />}
      {gate.kind === 'review' && view.review && diff && (
        <div className="mt-2 rounded-[10px] bg-ink px-3 py-2" data-testid="review-diff">
          <p className="m-0 text-[13px] text-bone">{view.review.summary}</p>
          {view.review.tests && (
            <p className="m-0 mt-1 text-[12px] text-mute">
              Tests: {view.review.tests.total - view.review.tests.failed} of {view.review.tests.total} pass
              {view.review.tests.skipped ? `, ${view.review.tests.skipped} skipped` : ''}
              {view.review.healAttempts ? ` · ${view.review.healAttempts} heal attempt${view.review.healAttempts === 1 ? '' : 's'}` : ''}
              {view.review.round && view.review.round > 1 ? ` · review ${view.review.round}` : ''}
            </p>
          )}
          <Counters counters={view.review.counters} />
          {!!view.review.flaggedTests?.length && (
            <div className="mt-2 rounded-[8px] border border-caution/40 px-2 py-1 text-[12px] text-caution" role="note" data-testid="flagged-tests">
              <p className="m-0 font-semibold">Tests removed or skipped during the run:</p>
              <ul className="m-0 list-disc pl-4">{view.review.flaggedTests.map((t) => <li key={t}>{t}</li>)}</ul>
            </div>
          )}
          <SecurityFindings view={view} acked={acked} onAck={onAck} />
          <ReviewVerdict view={view} onCite={(f) => ws.openFile(f, 'diff')} />
          <GateGit view={view} kept={kept} answer={git} onChange={setGit} />
          <p className="m-0 mt-2 text-[12px] font-semibold text-bone" data-testid="export-list">
            Approving copies {kept?.length ?? 0} of {diff.length} file{diff.length === 1 ? '' : 's'} into your project{kept && kept.length ? `: ${kept.join(', ')}` : ''}.
          </p>
          <ul className="m-0 mt-1 list-none space-y-1 p-0" aria-label="Changed files">
            {diff.map((d) => (
              <li key={d.path} data-file={d.path}>
                <details>
                  <summary className="flex cursor-pointer items-center gap-2 text-[12px]">
                    <input type="checkbox" aria-label={`Keep ${d.path}`} checked={!dropped.includes(d.path)} onClick={(e) => e.stopPropagation()}
                      onChange={(e) => setDropped((x) => (e.target.checked ? x.filter((p) => p !== d.path) : [...x, d.path]))} />
                    <span className="font-mono text-bone">{d.path}</span>
                    <span className="text-mute">{d.status}</span>
                    <span className="ml-auto font-mono"><span className="text-pass">+{d.added}</span> <span className="text-fail">-{d.removed}</span></span>
                  </summary>
                  {d.binary ? <p className="m-0 mt-1 text-[12px] text-mute">A binary file.</p> : <InlineDiff diff={d.diff} max="max-h-64" />}
                  {d.truncated && <p className="m-0 mt-1 text-[12px] text-mute">The diff is cut here; open the file for the rest.</p>}
                  {runs.requestChanges && (
                    <div className="mt-2 flex flex-wrap items-center gap-1.5" data-testid={`inline-comment-form-${d.path}`}>
                      <input
                        type="number"
                        min={1}
                        aria-label={`Line in ${d.path}`}
                        value={commentLine[d.path] ?? '1'}
                        onChange={(e) => setCommentLine((m) => ({ ...m, [d.path]: e.target.value }))}
                        className="h-7 w-16 rounded-[6px] bg-graphite px-2 font-mono text-[11px] text-bone"
                      />
                      <input
                        type="text"
                        aria-label={`Comment on ${d.path}`}
                        placeholder="Add inline comment…"
                        value={commentBody[d.path] ?? ''}
                        onChange={(e) => setCommentBody((m) => ({ ...m, [d.path]: e.target.value }))}
                        className="h-7 min-w-36 flex-1 rounded-[6px] bg-graphite px-2 text-[11px] text-bone"
                      />
                      <Button
                        size="sm"
                        onClick={() => {
                          const body = (commentBody[d.path] ?? '').trim();
                          if (!body) return;
                          const line = Math.max(1, Number.parseInt(commentLine[d.path] ?? '1', 10) || 1);
                          setLineComments((xs) => [...xs, { path: d.path, line, body }]);
                          setCommentBody((m) => ({ ...m, [d.path]: '' }));
                        }}
                      >
                        Add comment
                      </Button>
                    </div>
                  )}
                </details>
              </li>
            ))}
          </ul>
          {lineComments.length > 0 && (
            <div className="mt-2 rounded-[8px] border border-line px-2 py-1.5 text-[11px]" data-testid="draft-line-comments">
              <p className="m-0 font-semibold text-bone">{lineComments.length} inline comment{lineComments.length === 1 ? '' : 's'} queued (sent as one round):</p>
              <ul className="m-0 mt-1 list-none space-y-0.5 p-0">
                {lineComments.map((c, idx) => (
                  <li key={`${c.path}:${c.line}:${idx}`} className="flex items-center gap-2 text-mute">
                    <span className="font-mono text-bone">{c.path}:{c.line}</span>
                    <span className="flex-1 truncate">{c.body}</span>
                    <button type="button" aria-label={`Remove comment ${idx + 1}`} onClick={() => setLineComments((xs) => xs.filter((_, i) => i !== idx))} className="text-mute hover:text-bone">×</button>
                  </li>
                ))}
              </ul>
            </div>
          )}
        </div>
      )}
      <p className="m-0 mt-2 text-[13px] text-bone">
        {gate.kind === 'review' ? <>Run cost {money(view.review?.cost ?? view.cost)}</> : <>Estimated cost {money(gate.estimatedCost)} · so far {money(view.cost)}</>}
        {gate.kind === 'plan' && <> · <button type="button" className="rounded underline underline-offset-4" onClick={() => ws.setTab('plan')}>Read the full plan</button></>}
      </p>
      <div className="mt-3">
        {blocked && <p className="m-0 mb-2 text-[12px] text-fail" role="status" data-testid="approve-blocked">{blocked}</p>}
        <GateActions runId={view.runId} gate={gate} approvedPaths={kept && kept.length < (diff?.length ?? 0) ? kept : undefined} acknowledged={acks.length ? acks : undefined} blocked={blocked} git={git} lineComments={lineComments} onClearComments={() => setLineComments([])} />
      </div>
      <p className="m-0 mt-2 text-[12px] text-mute">Shortcuts: <Kbd>A</Kbd> approve{gate.kind !== 'write' && <>, <Kbd>E</Kbd> edit</>}, <Kbd>R</Kbd> reject.</p>
    </ParticleRim>
  );
}
