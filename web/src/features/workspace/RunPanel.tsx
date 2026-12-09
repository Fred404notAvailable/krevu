import { useMemo, useState, type ReactNode } from 'react';
import { CommitResult } from './GateReview';
import { useNavigate } from 'react-router';
import { agentLabel, useApi, useSettings, type AgentId, type ChatSummary } from '../../api';
import { Button } from '../../components/Button';
import { Pane } from '../../components/Pane';
import { toast } from '../../components/toast';
import { ParticleIcon, ParticleRim, StatusDot } from '../../particles/ParticleSurface';
import type { Tone } from '../../particles/surfaceEngine';
import { duration, money, when } from '../../lib/format';
import { LONG_CHAT_MESSAGES } from '../chats/constants';
import { isOpen, type RunView } from '../runs/runView';
import { buildFeed, type FeedEntry } from './feed';
import { GateCard } from './GateCard';
import { OpenFolderDialog } from './OpenFolderDialog';
import { PromptBox, StartBlocked } from './PromptBox';
import { ReplayRewindSection } from './ReplayRewindSection';
import { TemplatesDialog } from './TemplatesDialog';
import { CANNOT_VIEW_IMAGE_MESSAGE, formatAttachmentSize } from './attachments';
import { download, runReport, slug } from './report';
import { useWorkspace } from './store';
import { useStartRun, type StartPromptExtras } from './useStartRun';
import type { Current } from './useCurrent';

/**
 * A state card. Only the card that needs the human right now (hand-back, run
 * summary; the gate has its own) is `important` and gets a particle rim; every
 * other card is a plain graphite block (CLAUDE.md rule 1).
 */
function Card({ tone, title, children, testId, important = false }: { tone: Tone; title: ReactNode; children?: ReactNode; testId?: string; important?: boolean }) {
  const body = (
    <>
      <h3 className="m-0 flex items-center gap-2.5 text-[15px] font-semibold leading-[22px]" role={tone === 'fail' || tone === 'caution' ? 'alert' : 'status'}>
        <StatusDot tone={tone} />
        <span>{title}</span>
      </h3>
      {children && <div className="mt-2 text-[13px] leading-5 text-bone">{children}</div>}
    </>
  );
  return important
    ? <ParticleRim radius={12} as="section" className="shrink-0 bg-graphite p-4" data-testid={testId}>{body}</ParticleRim>
    : <section className="shrink-0 rounded-[12px] bg-graphite p-4" data-testid={testId}>{body}</section>;
}

/** A proposed patch, inline: added lines in pass, removed in fail, on solid ink. */
export function InlineDiff({ diff, max = 'max-h-36' }: { diff: string; max?: string }) {
  return (
    <pre className={`mt-2 overflow-auto rounded-[8px] bg-ink px-3 py-2 font-mono text-[12px] leading-[18px] ${max}`} aria-label="Proposed diff">
      {diff.split('\n').filter((l) => !l.startsWith('---') && !l.startsWith('+++')).map((l, i) => (
        <span key={i} className={`block ${l.startsWith('+') ? 'text-pass' : l.startsWith('-') ? 'text-fail' : 'text-mute'}`}>{l || ' '}</span>
      ))}
    </pre>
  );
}

function Stat({ label, value }: { label: string; value: string }) {
  return (
    <div>
      <dt className="text-[12px] leading-4 text-mute">{label}</dt>
      <dd className="m-0 mt-0.5 font-mono text-[15px] leading-[22px] text-bone">{value}</dd>
    </div>
  );
}

function StateCards({ cur }: { cur: Current }) {
  const { runs } = useApi();
  const ws = useWorkspace();
  const v = cur.view as RunView;
  const [hint, setHint] = useState('');
  const [hinting, setHinting] = useState(false);
  const [saveTplOpen, setSaveTplOpen] = useState(false);
  const { startNew } = useStartRun();

  if (v.gate) return <GateCard view={v} />;

  if (v.status === 'healing' && v.failing) {
    return (
      <Card tone="caution" title={v.heal ? `Healing, attempt ${v.heal.attempt} of ${v.heal.max}` : `${v.failing.name} failed`} testId="heal-card">
        <p className="m-0"><span className="font-mono text-[12px] text-fail">{v.failing.name}</span> {v.failing.message.replace(`${v.failing.name} `, '')}</p>
        {v.heal && <><p className="m-0 mt-2 text-[12px] text-mute">Proposed patch to <span className="font-mono">{v.heal.path}</span>, also in the Diff tab:</p><InlineDiff diff={v.heal.diff} /></>}
        <div className="mt-3"><Button size="sm" onClick={() => cur.runId && runs.stopHealing(cur.runId)}>Stop healing</Button></div>
      </Card>
    );
  }

  if (v.status === 'handback' && v.handback?.reason === 'rounds') {
    return (
      <Card tone="fail" title={`Used all ${v.handback.attempts} Developer rounds.`} testId="rounds-card" important>
        {v.handback.detail && <p className="m-0 mb-2 text-mute">{v.handback.detail}</p>}
        <ol className="m-0 list-none p-0 text-[13px]" aria-label="Developer rounds">
          {(v.handback.history ?? []).map((r) => (
            <li key={r.round} className="flex gap-2"><span className="w-6 font-mono text-mute">{r.round}</span><span className="w-16 text-mute">{r.kind}</span><span>{r.summary}</span></li>
          ))}
        </ol>
        <div className="mt-3 flex flex-wrap gap-2">
          <Button size="sm" onClick={() => cur.runId && runs.rollBack(cur.runId)}>Roll back</Button>
        </div>
      </Card>
    );
  }

  if (v.status === 'handback' && v.handback) {
    const editedSince = v.userEdits.includes(v.handback.path);
    return (
      <Card tone="fail" title={v.handback.reason === 'exhausted' ? `Couldn't fix this in ${v.handback.attempts} attempts.` : v.handback.reason === 'stuck' ? 'Healing stopped early: the same failure kept coming back.' : 'Healing stopped.'} testId="handback-card" important>
        {v.handback.detail && <p className="m-0 mb-1 text-mute">{v.handback.detail}</p>}
        {v.failing && <p className="m-0"><span className="font-mono text-[12px] text-fail">{v.failing.name}</span> still fails. The last patch is in the Diff tab.</p>}
        <p className="m-0 mt-1 text-mute">Your files are safe. Choose what happens next.</p>
        {hinting ? (
          <form className="mt-3" onSubmit={(e) => { e.preventDefault(); if (hint.trim() && cur.runId) { runs.retryWithHint(cur.runId, hint.trim()); setHinting(false); setHint(''); } }}>
            <label htmlFor="hint" className="text-[13px]">Your hint for the Tests agent</label>
            <textarea id="hint" autoFocus rows={2} value={hint} onChange={(e) => setHint(e.target.value)} placeholder="Check that the user exists before reading its id." className="mt-1 block w-full resize-none rounded-[8px] bg-ink px-3 py-2 text-[13px] text-bone placeholder:text-mute" />
            <div className="mt-2 flex gap-2">
              <Button size="sm" variant="primary" type="submit" disabled={!hint.trim()}>Retry with this hint</Button>
              <Button size="sm" variant="ghost" onClick={() => setHinting(false)}>Cancel</Button>
            </div>
          </form>
        ) : (
          <div className="mt-3 flex flex-wrap gap-2">
            {editedSince
              ? <Button size="sm" variant="primary" onClick={() => cur.runId && runs.resume(cur.runId)}>Run tests again</Button>
              : <Button size="sm" variant="primary" onClick={() => ws.openFile(v.handback?.path ?? '')}>Edit by hand</Button>}
            <Button size="sm" onClick={() => setHinting(true)}>Retry with a hint</Button>
            <Button size="sm" onClick={() => cur.runId && runs.rollBack(cur.runId)}>Roll back</Button>
          </div>
        )}
        {editedSince && <p className="m-0 mt-2 text-mute">You edited {v.handback.path}. Run the tests again to continue.</p>}
      </Card>
    );
  }

  if (v.status === 'budget' && v.budget) {
    return (
      <Card tone="caution" title="Budget reached" testId="budget-card">
        <p className="m-0">Paused at your cost cap of {money(v.budget.cap)}. Cost so far {money(v.budget.cost)}.</p>
        <div className="mt-3 flex flex-wrap gap-2">
          <Button size="sm" variant="primary" onClick={() => cur.runId && runs.raiseCap(cur.runId, 1)}>Raise the cap by $1.00</Button>
          <Button size="sm" variant="ghost" onClick={() => cur.runId && runs.stop(cur.runId)}>Stop the run</Button>
        </div>
      </Card>
    );
  }

  if (v.status === 'paused') {
    return (
      <Card tone="caution" title="Paused" testId="paused-card">
        <p className="m-0">{v.pausedDetail || 'Paused by you.'} {v.pausedReason === 'user-edit' ? 'Resume continues from your edit.' : ''}</p>
        <div className="mt-3"><Button size="sm" variant="primary" onClick={() => cur.runId && runs.resume(cur.runId)}>Resume</Button></div>
      </Card>
    );
  }

  if (v.status === 'done' && v.finished) {
    const s = v.finished;
    return (
      <Card tone={v.outcome?.outcome === 'completed_with_errors' ? 'fail' : 'pass'} title={v.outcome?.outcome === 'completed_with_errors' ? 'Done, with errors' : 'Done'} testId="finished-card" important>
        <dl className="m-0 mt-1 grid grid-cols-2 gap-x-4 gap-y-3">
          <Stat label="Files changed" value={String(s.filesChanged)} />
          <Stat label="Tests passing" value={`${s.testsPassing} of ${s.testsTotal}`} />
          <Stat label="Cost" value={money(s.cost)} />
          <Stat label="Time" value={duration(s.durationMs)} />
        </dl>
        {v.commit && <CommitResult commit={v.commit} />}
        {v.outcome?.detail && <p className="m-0 mt-2 text-[13px] text-mute" data-testid="finished-detail">{v.outcome.detail}</p>}
        <div className="mt-4 flex flex-wrap items-center gap-2">
          <Button size="md" variant="primary" onClick={() => ws.setTab('diff')}>Open diff</Button>
          <Button size="md" variant="ghost" onClick={() => ws.setTab('preview')}>Open preview</Button>
          <Button size="md" variant="ghost" onClick={() => setSaveTplOpen(true)}>Save template</Button>
          <Button size="md" variant="ghost" onClick={() => { if (cur.chat) { download(`krevu-${slug(cur.chat.title)}.md`, runReport(cur.chat, v)); toast({ tone: 'pass', text: 'Report exported.', detail: 'Saved as a Markdown file.' }); } }}>Export</Button>
          {runs.undoRun && v.commit?.sha && cur.runId && (
            <Button size="md" variant="ghost" onClick={() => {
              runs.undoRun!(cur.runId as string)
                .then((r) => toast({ tone: 'pass', text: `Created undo branch ${r.branch}.` }))
                .catch((e: unknown) => toast({ tone: 'fail', text: e instanceof Error ? e.message : 'Undo failed.' }));
            }}>Undo run</Button>
          )}
          <Button size="md" variant="ghost" onClick={() => { if (cur.project) ws.setChat(cur.project.id, null); }}>New run</Button>
        </div>
        <TemplatesDialog
          open={saveTplOpen}
          onClose={() => setSaveTplOpen(false)}
          initialCustomBody={v.prompt || cur.chat?.title || ''}
          onPickPrompt={(prompt) => { ws.setDraft(prompt); if (cur.project) ws.setChat(cur.project.id, null); }}
        />
      </Card>
    );
  }

  if (v.status === 'failed' && v.failure) {
    return (
      <Card tone="fail" title={v.failure.reason === 'stopped' ? 'Stopped' : v.failure.reason === 'rolled-back' ? 'Rolled back' : v.failure.reason === 'interrupted' ? 'Interrupted' : 'Rejected'} testId="failed-card" important>
        <p className="m-0">{v.failure.message}</p>
        <div className="mt-3 flex flex-wrap gap-2">
          {/* The real backend can continue these from the run's checkpoint. */}
          {v.failure.reason === 'interrupted' && runs.recover && cur.runId && (
            <Button size="sm" variant="primary" onClick={() => runs.recover?.(cur.runId as string)}>Resume from the last step</Button>
          )}
          {v.stopped === 'cost_cap' && cur.runId && (
            <Button size="sm" variant="primary" onClick={() => runs.raiseCap(cur.runId as string, 1)}>Raise the cap by $1.00</Button>
          )}
          <Button size="sm" variant={v.failure.reason === 'interrupted' && runs.recover ? 'ghost' : 'primary'} onClick={() => void startNew(v.prompt)}>Run again</Button>
          <Button size="sm" variant="ghost" onClick={() => { if (cur.project) ws.setChat(cur.project.id, null); }}>New run</Button>
        </div>
      </Card>
    );
  }
  return null;
}

/** One agent's steps: a header line with the latest action; expanded, every step and tool call. */
function Group({ entry, running }: { entry: Extract<FeedEntry, { kind: 'group' }>; running: boolean }) {
  const [userOpen, setUserOpen] = useState<boolean | null>(null);
  const open = userOpen ?? running;
  const latest = entry.items[entry.items.length - 1];
  const steps = entry.items.length;
  return (
    <li className="rounded-[10px]">
      <button type="button" onClick={() => setUserOpen(!open)} aria-expanded={open} className="flex w-full items-start gap-2 rounded-[8px] px-1 py-0.5 text-left hover:bg-graphite">
        <ParticleIcon name="chevron" className={`mt-0.5 h-3.5 w-3.5 shrink-0 ${open ? '' : '-rotate-90'}`} />
        <span className="min-w-0 flex-1">
          <span className="block text-[12px] leading-4 text-mute">
            <span className="text-bone">{agentLabel(entry.agent, entry.subagent)}</span> · {steps} step{steps === 1 ? '' : 's'} · <span className="font-mono text-[11px]">{when(entry.at)}</span>
          </span>
          {!open && <span className="block truncate text-[13px] leading-5 text-bone">{latest.text}</span>}
        </span>
      </button>
      {open && (
        <ol className="m-0 mt-1 list-none space-y-1.5 border-l border-line pl-3 ml-[11px] p-0">
          {entry.items.map((a) => (
            <li key={a.id} className="text-[13px] leading-5 text-bone">
              {a.text}
              {a.tool && <span className="ml-2 rounded bg-graphite px-1.5 py-px font-mono text-[11px] text-mute">{a.tool}</span>}
            </li>
          ))}
        </ol>
      )}
    </li>
  );
}

function Feed({ cur }: { cur: Current }) {
  const selected = useWorkspace((s) => s.selectedAgent);
  const collapsed = useWorkspace((s) => s.feedCollapsed);
  const setCollapsed = useWorkspace((s) => s.setFeedCollapsed);
  const entries = useMemo(() => buildFeed(cur.chat?.messages ?? [], cur.view?.activity ?? [], selected), [cur.chat?.messages, cur.view?.activity, selected]);
  const runningAgents = useMemo(() => new Set(Object.entries(cur.view?.nodes ?? {}).filter(([, s]) => s === 'running').map(([a]) => a as AgentId)), [cur.view?.nodes]);
  // Only the last group of each running agent opens by itself.
  const lastOf = useMemo(() => {
    const m = new Map<AgentId, string>();
    for (const e of entries) if (e.kind === 'group') m.set(e.agent, e.key);
    return m;
  }, [entries]);

  return (
    <section aria-label="Activity" className="flex flex-col gap-2">
      <button type="button" onClick={() => setCollapsed(!collapsed)} aria-expanded={!collapsed} className="flex items-center gap-2 self-start rounded px-1 text-left">
        <ParticleIcon name="chevron" className={`h-3.5 w-3.5 ${collapsed ? '-rotate-90' : ''}`} />
        <span className="pane-label">Activity</span>
        <span className="font-mono text-[11px] text-mute">{entries.length}</span>
      </button>
      {selected && <p className="m-0 px-1 text-[12px] text-mute">Showing {agentLabel(selected)} only.</p>}
      {!collapsed && (
        <ol aria-label="Activity" className="m-0 flex list-none flex-col gap-3 p-0">
          {entries.map((e) => {
            if (e.kind === 'user') return <li key={e.key} className="rounded-[10px] bg-graphite px-3 py-2 text-[13px] leading-5 text-bone">{e.text}</li>;
            if (e.kind === 'system') return <li key={e.key} className="text-center text-[12px] leading-4 text-mute">{e.text}</li>;
            return <Group key={e.key} entry={e} running={runningAgents.has(e.agent) && lastOf.get(e.agent) === e.key} />;
          })}
        </ol>
      )}
    </section>
  );
}

function Banners({ chat }: { chat: ChatSummary }) {
  const api = useApi();
  const navigate = useNavigate();
  const ws = useWorkspace();
  const [locate, setLocate] = useState(false);
  return (
    <>
      {chat.folderMissing && (
        <Card tone="caution" title="Folder not found." testId="folder-missing">
          <p className="m-0">This chat is read-only. Its full history is here; locate the folder to edit and run again.</p>
          <div className="mt-3 flex flex-wrap gap-2">
            <Button size="sm" variant="primary" onClick={() => setLocate(true)}>Locate folder</Button>
            <Button size="sm" variant="ghost" onClick={() => { api.chats.remove(chat.id); ws.setChat(chat.projectId, null); navigate('/'); toast({ tone: 'pass', text: 'Chat removed.', ms: 6000, action: { label: 'Undo', run: () => api.chats.restore(chat.id) } }); }}>Remove chat</Button>
          </div>
          <OpenFolderDialog open={locate} onClose={() => setLocate(false)} locateId={chat.projectId} />
        </Card>
      )}
      {chat.messages.length > LONG_CHAT_MESSAGES && (
        <Card tone="signal" title="This chat is long." testId="long-chat">
          <p className="m-0">{chat.messages.length} messages. Summarise it to keep the crew focused.</p>
          <div className="mt-3 flex flex-wrap gap-2">
            <Button size="sm" onClick={() => void api.chats.summarize(chat.id, 'continue')}>Summarise and continue</Button>
            <Button size="sm" variant="ghost" onClick={() => { void api.chats.summarize(chat.id, 'new').then((c) => ws.setChat(chat.projectId, c.id)); }}>New chat with the summary</Button>
          </div>
        </Card>
      )}
    </>
  );
}

/** The run panel: the card that needs you on top, then the grouped activity feed, then the prompt box. */
export function RunPanel({ cur, headerActions }: { cur: Current; headerActions?: ReactNode }) {
  const { runs, chats } = useApi();
  const settings = useSettings();
  const blocked = useWorkspace((s) => s.blocked);
  const { followUp } = useStartRun();
  const v = cur.view;
  const running = isOpen(v);
  const canViewImages = settings.modelImages === true;

  // The next message steers a run that is still going, or starts a follow-up run in this chat.
  const send = async (text: string, extras?: StartPromptExtras) => {
    if (!cur.chat) return false;
    if (v && cur.runId && running) {
      chats.append(cur.chat.id, { role: 'user', text });
      runs.steer(cur.runId, text);
      return true;
    }
    return followUp(cur.chat.id, text, extras);
  };

  return (
    <Pane title="Run" actions={headerActions}>
      <div className="flex min-h-0 flex-1 flex-col gap-4 overflow-y-auto p-4 min-[1600px]:p-5">
        {cur.chat && <Banners chat={cur.chat} />}
        {v?.projectNotes && (
          <section className="shrink-0 rounded-[10px] bg-graphite px-3.5 py-2.5 text-[12px] leading-4 text-bone" data-testid="project-notes-used">
            <div className="flex items-center justify-between gap-2">
              <span className="font-semibold text-bone">Project notes used</span>
              <span className="font-mono text-[11px] text-mute">
                KREVU.md · {v.projectNotes.sizeBytes < 1024 ? `${v.projectNotes.sizeBytes} B` : `${(v.projectNotes.sizeBytes / 1024).toFixed(1)} KB`}
                {v.projectNotes.truncated ? ' (capped)' : ''}
              </span>
            </div>
            {v.projectNotes.preview && (
              <pre className="m-0 mt-1.5 whitespace-pre-wrap font-mono text-[11px] leading-4 text-mute">{v.projectNotes.preview}</pre>
            )}
          </section>
        )}
        {v && v.mentions.length > 0 && (
          <section className="shrink-0 rounded-[10px] bg-graphite px-3.5 py-2 text-[12px] leading-4 text-bone" data-testid="run-mentions">
            <span className="font-semibold text-bone">Mentioned paths</span>
            <ul className="m-0 mt-1.5 flex list-none flex-wrap gap-1.5 p-0">
              {v.mentions.map((m) => (
                <li key={m.path} className="rounded bg-ink px-2 py-0.5 font-mono text-[11px] text-bone">
                  @{m.path}{m.kind === 'folder' ? '/' : ''}
                </li>
              ))}
            </ul>
          </section>
        )}
        {v && v.attachments.length > 0 && (
          <section className="shrink-0 rounded-[10px] bg-graphite px-3.5 py-2 text-[12px] leading-4 text-bone" data-testid="run-attachments">
            <span className="font-semibold text-bone">Attachments</span>
            <ul className="m-0 mt-1.5 flex list-none flex-col gap-1 p-0">
              {v.attachments.map((a) => (
                <li key={a.id} className="flex flex-wrap items-baseline justify-between gap-2 rounded bg-ink px-2.5 py-1 text-[11px]">
                  <span className="font-mono text-bone">{a.name}</span>
                  <span className="text-mute">
                    {a.mediaType} · {formatAttachmentSize(a.sizeBytes)} · <span className="font-medium text-bone">{a.extractionStatus}</span>
                  </span>
                  {a.extractionStatus === 'failed' && a.error && (
                    <span className="w-full text-fail">{a.error}</span>
                  )}
                  {a.extractionStatus === 'image' && !canViewImages && (
                    <span className="w-full text-mute">{CANNOT_VIEW_IMAGE_MESSAGE}</span>
                  )}
                </li>
              ))}
            </ul>
          </section>
        )}
        {v && <StateCards cur={cur} />}
        {cur.runId && (v || runs.snapshots) && <ReplayRewindSection cur={cur} />}
        <Feed cur={cur} />
      </div>
      <div className="shrink-0 border-t border-line/60 p-3">
        {blocked && <div className="mb-2"><StartBlocked reason={blocked} onRetry={() => {}} /></div>}
        <PromptBox
          id="run-prompt"
          label={running ? 'Steer the crew' : 'Continue this chat'}
          placeholder={running ? 'Steer or ask the crew…' : 'Continue this chat…'}
          submitLabel={running ? 'Send' : 'Start'}
          disabled={cur.readOnly}
          allowAttachments={!running}
          onSubmit={send}
        />
      </div>
    </Pane>
  );
}
