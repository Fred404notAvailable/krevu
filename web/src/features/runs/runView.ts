/**
 * runView.ts — everything a screen shows about a run, built from its events
 * only. `reduceRun(view, event)` is pure, so replaying a run's history after a
 * reload restores exactly what was on screen.
 */

import { AGENTS, agentLabel } from '../../api';
import type { RunCounters, ScannerNotRun, SecurityFinding, VisualFinishedPayload } from '../../api/generated/contracts';
import type { AgentId, Attachment, RunFailReason, DeveloperSubagent, FailedTest, GateKind, MentionRef, PayloadOf, ProjectNotesSummary, RunEvent, RunSummaryStats, TestResult } from '../../api';

export type NodeState = 'waiting' | 'running' | 'done' | 'gate' | 'failed';

export interface ActivityItem {
  id: number;
  at: number;
  kind: 'tool' | 'message' | 'user' | 'gate' | 'test' | 'system';
  agent?: AgentId | 'user';
  /** For the Developer: which subagent. */
  subagent?: DeveloperSubagent;
  text: string;
  tool?: string;
}

export interface LogLine {
  id: number;
  at: number;
  agent?: AgentId;
  subagent?: DeveloperSubagent;
  stream: 'stdout' | 'stderr' | 'system';
  text: string;
  /** Which test run the line belongs to (index into RunView.testRuns), if any. */
  testRun?: number;
}

export interface TestRun {
  /** "First test run" or "Attempt 2 of 5". */
  label: string;
  outcome: 'running' | 'failed' | 'passed';
  /** A later attempt replaced it: the terminal folds its lines. */
  superseded: boolean;
}

export interface FileState {
  /** Content before this run touched it (null: the run created it). */
  original: string | null;
  /** The version before the latest change (for the Diff tab). */
  previous: string | null;
  current: string;
  changedBy: AgentId | 'user';
  changedBySubagent?: DeveloperSubagent;
  changedAt: number;
  /** The crew changed this file at some point in the run. */
  crewChanged: boolean;
}

export interface OpenGate {
  gateId: string;
  kind: GateKind;
  title: string;
  detail: string;
  estimatedCost: number;
  path?: string;
}

export type RunStatus =
  | 'starting' | 'planning' | 'waiting' | 'building' | 'testing' | 'healing' | 'handback'
  | 'paused' | 'budget' | 'done' | 'failed';

export interface RunView {
  runId: string;
  chatId: string;
  prompt: string;
  status: RunStatus;
  /** What the run is doing, in words ("Auth dev is writing the JWT check"). */
  doing: string;
  nodes: Record<AgentId, NodeState>;
  /** The Developer's subagents that have started; the Developer node is done when all of them are. */
  subagents: Partial<Record<DeveloperSubagent, NodeState>>;
  /** The file each subagent wrote last: the live file activity under the Developer. */
  subagentFiles: Partial<Record<DeveloperSubagent, string>>;
  /** A step that failed: its node scatters until the tests pass. */
  failedNode: AgentId | null;
  plan: { version: number; markdown: string; estimatedCost: number; structured: unknown } | null;
  gate: OpenGate | null;
  files: Record<string, FileState>;
  logs: LogLine[];
  /** Every test run so far, oldest first. */
  testRuns: TestRun[];
  tests: TestResult[];
  failing: FailedTest | null;
  heal: { attempt: number; max: number; path: string; diff: string; hint?: string } | null;
  handback: { attempts: number; path: string; lastDiff: string; reason: 'exhausted' | 'stuck' | 'stopped' | 'rounds'; detail?: string; failing?: string[];
    history?: { round: number; kind: string; summary: string }[] } | null;
  activity: ActivityItem[];
  cost: number;
  tokens: number;
  pausedReason: 'user' | 'user-edit' | 'budget' | null;
  pausedDetail: string;
  budget: { cost: number; cap: number } | null;
  userEdits: string[];
  /** Gate 2: the files, and with the real backend the diff, the tests, heal attempts and flagged tests. */
  review: PayloadOf<'review.opened'> | null;
  /** Vault skills the Prompt optimizer picked. */
  skills: Array<{ name: string; reason: string }>;
  /** The Security agent's latest findings (empty: it found nothing); null before it ran. */
  findings: SecurityFinding[] | null;
  /** The latest scan: scanners that did not run, the OSV database date, the round. */
  scan: { notRun: ScannerNotRun[]; osvDbDate?: string; round: number; scanned?: number } | null;
  /** The Review agent's verdict (acceptance checks with cited lines, comments), before the person's review gate. */
  verdict: PayloadOf<'review.verdict'> | null;
  /** The commit DevOps made after approval. */
  commit: { sha: string; branch: string; message: string; merge?: string; created?: boolean; initialized?: boolean } | null;
  /** The visual check (Phase 7): the latest visual.finished, and whether a check is under way. */
  visual: (VisualFinishedPayload & { running?: boolean }) | null;
  /** Critical findings the person accepted at Gate 2, each with their reason (gate.resolved). */
  acknowledgements: { id: string; reason: string }[];
  /** How the run ended after Export: completed_with_errors when the commit failed, and what to do. */
  outcome: { outcome: 'completed' | 'completed_with_errors'; detail?: string } | null;
  /** The four loop counters and the Developer rounds, as the run reports them (Gate 2, a hand-back), kept current as rounds happen. */
  counters: RunCounters | null;
  /** Why the run was stopped, if it was. */
  stopped: 'user' | 'cost_cap' | null;
  /** Project notes (KREVU.md) used by this run, when present. */
  projectNotes: ProjectNotesSummary | null;
  /** @-mentioned file/folder references stored with this run. */
  mentions: MentionRef[];
  /** File attachments included with this run. */
  attachments: Attachment[];
  finished: RunSummaryStats | null;
  failure: { reason: RunFailReason; message: string } | null;
  startedAt: number;
  lastAt: number;
}

const AGENT_IDS: AgentId[] = AGENTS.map((a) => a.id);

/** The name in "doing" lines: "The Architect", "API developer", "QA". */
const agentName = (a: AgentId, subagent?: DeveloperSubagent): string => (a === 'architect' ? 'The Architect' : agentLabel(a, subagent));

export function emptyRun(runId: string): RunView {
  return {
    runId, chatId: '', prompt: '', status: 'starting', doing: 'Starting the run',
    nodes: Object.fromEntries(AGENT_IDS.map((a) => [a, 'waiting'])) as Record<AgentId, NodeState>, subagents: {}, subagentFiles: {},
    failedNode: null, plan: null, gate: null, files: {}, logs: [], testRuns: [], tests: [], failing: null, heal: null,
    handback: null, activity: [], cost: 0, tokens: 0, pausedReason: null, pausedDetail: '', budget: null,
    userEdits: [], review: null, skills: [], findings: null, scan: null, verdict: null, commit: null, visual: null, acknowledgements: [], outcome: null, counters: null, stopped: null,
    projectNotes: null, mentions: [], attachments: [], finished: null, failure: null, startedAt: 0, lastAt: 0,
  };
}

const MAX_LOG = 400;

/** Apply one event. Returns a new object; never mutates the input. */
export function reduceRun(v: RunView, e: RunEvent): RunView {
  // Events carry ISO 8601 times; the view keeps epoch milliseconds for the screens.
  const at = Date.parse(e.at);
  const n: RunView = { ...v, lastAt: at };
  let seq = v.activity.length + v.logs.length;
  const act = (item: Omit<ActivityItem, 'id' | 'at'>) => { n.activity = [...n.activity, { ...item, id: ++seq, at }]; };
  const node = (a: AgentId, s: NodeState) => { n.nodes = { ...n.nodes, [a]: s }; };
  const startTestRun = (label: string) => {
    // Earlier failed runs are now superseded: the terminal folds them.
    n.testRuns = [...v.testRuns.map((r) => (r.outcome === 'failed' ? { ...r, superseded: true } : r)), { label, outcome: 'running', superseded: false }];
  };
  const endTestRun = (outcome: 'failed' | 'passed') => {
    const runs = [...n.testRuns];
    const last = runs.length - 1;
    if (last >= 0) runs[last] = { ...runs[last], outcome };
    if (outcome === 'passed') for (let i = 0; i < last; i++) if (runs[i].outcome === 'failed') runs[i] = { ...runs[i], superseded: true };
    n.testRuns = runs;
  };

  switch (e.type) {
    case 'run.started':
      n.chatId = e.payload.chatId;
      n.prompt = e.payload.prompt;
      n.projectNotes = e.payload.projectNotes ?? null;
      n.mentions = e.payload.mentions ?? [];
      n.startedAt = at;
      n.status = 'planning';
      act({ kind: 'system', text: e.payload.projectNotes ? `Run started · Project notes used (${e.payload.projectNotes.sizeBytes} B).` : 'Run started.' });
      break;
    case 'agent.started': {
      const { agent, subagent } = e.payload;
      if (agent === 'developer' && subagent) n.subagents = { ...n.subagents, [subagent]: 'running' };
      node(agent, agent === 'review' ? 'gate' : 'running');
      n.doing = `${agentName(agent, subagent)}: ${e.payload.step}`;
      if (agent === 'architect' || agent === 'prompt_optimizer') n.status = 'planning';
      else if (agent === 'qa') n.status = n.status === 'healing' ? 'healing' : 'testing';
      else if (agent === 'developer') n.status = n.status === 'healing' ? 'healing' : 'building';
      else if (agent === 'security') n.status = 'testing';
      act({ kind: 'message', agent, subagent, text: e.payload.step });
      break;
    }
    case 'agent.progress':
      n.doing = `${agentName(e.payload.agent, e.payload.subagent)}: ${e.payload.message}`;
      act({ kind: e.payload.tool ? 'tool' : 'message', agent: e.payload.agent, subagent: e.payload.subagent, text: e.payload.message, tool: e.payload.tool });
      break;
    case 'agent.finished': {
      const { agent, subagent } = e.payload;
      if (agent === 'developer' && subagent) {
        n.subagents = { ...n.subagents, [subagent]: 'done' };
        // The Developer is done when every subagent it started is.
        node('developer', Object.values(n.subagents).every((x) => x === 'done') ? 'done' : 'running');
      } else node(agent, 'done');
      act({ kind: 'message', agent, subagent, text: e.payload.summary });
      break;
    }
    case 'log.line': {
      const inTests = e.payload.agent === 'qa' && n.testRuns.length > 0 && n.testRuns[n.testRuns.length - 1].outcome === 'running';
      n.logs = [...n.logs, { id: ++seq, at, agent: e.payload.agent, subagent: e.payload.subagent, stream: e.payload.stream, text: e.payload.text, testRun: inTests ? n.testRuns.length - 1 : undefined }].slice(-MAX_LOG);
      break;
    }
    case 'plan.proposed':
      n.plan = { version: e.payload.version, markdown: e.payload.markdown, estimatedCost: e.payload.estimatedCost, structured: e.payload.plan };
      break;
    case 'gate.opened':
      n.gate = { ...e.payload };
      n.status = 'waiting';
      n.doing = e.payload.title;
      if (e.payload.kind === 'plan') node('architect', 'gate');
      act({ kind: 'gate', text: e.payload.title });
      break;
    case 'gate.resolved':
      n.gate = null;
      if (e.payload.decision === 'changes_requested') {
        // Gate 2: the person asked for changes; the Developer works on them and the gate opens again.
        n.review = null;
        n.status = 'building';
        n.doing = 'The Developer is making the changes you asked for';
        node('review', 'waiting');
        act({ kind: 'user', agent: 'user', text: `You asked for changes: "${e.payload.reason ?? ''}"` });
        break;
      }
      if (e.payload.kind === 'plan') node('architect', 'done');
      if (e.payload.kind === 'review' && e.payload.decision === 'approved') node('review', 'done');
      if (e.payload.acknowledged?.length) {
        n.acknowledgements = e.payload.acknowledged.map((a) => ({ id: a.id, reason: a.reason }));
        for (const a of e.payload.acknowledged) act({ kind: 'user', agent: 'user', text: `You accepted finding ${a.id}: "${a.reason}"` });
      }
      act({ kind: 'user', agent: 'user', text: e.payload.decision === 'approved' ? (e.payload.edited ? 'You approved your edited plan.' : 'You approved.') : `You rejected: "${e.payload.reason ?? ''}"` });
      if (e.payload.decision === 'approved') n.status = e.payload.kind === 'review' ? n.status : 'building';
      break;
    case 'file.changed': {
      const prev = v.files[e.payload.path];
      n.files = {
        ...n.files,
        [e.payload.path]: {
          original: prev ? prev.original : e.payload.before,
          previous: prev ? prev.current : e.payload.before,
          current: e.payload.after,
          changedBy: e.payload.agent,
          changedBySubagent: e.payload.subagent,
          changedAt: at,
          crewChanged: (prev?.crewChanged ?? false) || e.payload.agent !== 'user',
        },
      };
      if (e.payload.subagent) n.subagentFiles = { ...n.subagentFiles, [e.payload.subagent]: e.payload.path };
      break;
    }
    case 'user.edited':
      n.userEdits = [...n.userEdits, e.payload.path];
      act({ kind: 'user', agent: 'user', text: `You edited ${e.payload.path.split('/').pop()}` });
      break;
    case 'tests.started':
      startTestRun(v.testRuns.length ? 'Test run' : 'First test run');
      n.tests = e.payload.tests.map((name) => ({ name, status: 'pending' }));
      if (n.status !== 'healing') n.status = 'testing';
      act({ kind: 'test', agent: 'qa', text: `Running ${e.payload.tests.length} tests` });
      break;
    case 'tests.failed':
      endTestRun('failed');
      n.tests = e.payload.results;
      n.failing = e.payload.failed;
      n.failedNode = 'qa';
      node('qa', 'failed');
      n.status = 'healing';
      n.doing = `${e.payload.failed.name} failed`;
      act({ kind: 'test', agent: 'qa', text: `${e.payload.failed.name} failed: ${e.payload.failed.message}` });
      break;
    case 'heal.attempt':
      startTestRun(`Attempt ${e.payload.attempt} of ${e.payload.max}`);
      n.heal = { ...e.payload };
      n.status = 'healing';
      n.handback = null;
      n.doing = `Healing, attempt ${e.payload.attempt} of ${e.payload.max}`;
      break;
    case 'heal.exhausted':
      n.status = 'handback';
      n.handback = {
        attempts: e.payload.attempts, path: e.payload.path, lastDiff: e.payload.lastDiff,
        reason: e.payload.reason === 'stuck' ? 'stuck' : 'exhausted', detail: e.payload.detail, failing: e.payload.failing,
      };
      n.doing = e.payload.reason === 'stuck' ? 'Healing stopped early: the same failure kept coming back.' : `Couldn't fix this in ${e.payload.attempts} attempts.`;
      break;
    case 'heal.stopped':
      n.status = 'handback';
      n.handback = { attempts: e.payload.attempt, path: v.heal?.path ?? '', lastDiff: v.heal?.diff ?? '', reason: 'stopped', failing: e.payload.failing };
      n.doing = 'Healing stopped.';
      act({ kind: 'user', agent: 'user', text: 'You stopped healing.' });
      break;
    case 'visual.started':
      n.visual = { round: e.payload.round, shots: [], failures: [], open: [], running: true };
      n.doing = 'Looking at the page at 390, 768 and 1280 px';
      act({ kind: 'tool', agent: 'qa', text: 'Opened the page in the browser sandbox', tool: 'mcp playwright' });
      break;
    case 'visual.finished':
      n.visual = { ...e.payload };
      if (e.payload.skipped) act({ kind: 'system', text: `Visual check skipped: ${e.payload.skipped}` });
      else act({ kind: 'tool', agent: 'qa', tool: 'mcp playwright', text: e.payload.failures.length
        ? `The visual check found ${e.payload.failures.length} problem${e.payload.failures.length === 1 ? '' : 's'}`
        : 'The page looks right at 390, 768 and 1280 px' });
      break;
    case 'rounds.exhausted':
      n.counters = { ...e.payload.counters };
      n.status = 'handback';
      n.handback = { attempts: e.payload.counters.developer, path: v.heal?.path ?? '', lastDiff: v.heal?.diff ?? '', reason: 'rounds',
        detail: e.payload.detail, history: e.payload.history };
      n.doing = `Used all ${e.payload.counters.developerCap} Developer rounds.`;
      act({ kind: 'system', text: e.payload.detail });
      break;
    case 'tests.passed':
      endTestRun('passed');
      n.tests = e.payload.results;
      n.failing = null;
      n.failedNode = null;
      n.handback = null;
      node('qa', 'done');
      act({ kind: 'test', agent: 'qa', text: `All ${e.payload.results.length} tests pass` });
      break;
    case 'review.opened':
      n.review = { ...e.payload };
      if (e.payload.counters) n.counters = { ...e.payload.counters };
      break;
    case 'run.paused':
      n.status = e.payload.reason === 'budget' ? 'budget' : 'paused';
      n.pausedReason = e.payload.reason;
      n.pausedDetail = e.payload.detail ?? '';
      act({ kind: 'system', text: e.payload.detail ?? 'Paused.' });
      break;
    case 'run.resumed':
      n.pausedReason = null;
      n.pausedDetail = '';
      n.budget = null;
      n.status = v.heal && !v.failing ? 'building' : v.failing ? 'healing' : 'building';
      act({ kind: 'system', text: e.payload.note ?? 'Resumed.' });
      break;
    case 'budget.reached':
      n.budget = { ...e.payload };
      break;
    case 'steer.received':
      act({ kind: 'user', agent: 'user', text: e.payload.text });
      break;
    case 'files.reverted': {
      const files = { ...n.files };
      for (const p of e.payload.paths) delete files[p];
      n.files = files;
      act({ kind: 'system', text: `Rolled back ${e.payload.paths.length} files.` });
      break;
    }
    case 'run.finished':
      n.status = 'done';
      n.finished = e.payload.stats;
      n.outcome = { outcome: e.payload.outcome ?? 'completed', detail: e.payload.detail };
      n.gate = null;
      n.doing = e.payload.outcome === 'completed_with_errors' ? 'Done, but the commit failed' : 'Done';
      act({ kind: 'system', text: 'Run finished.' });
      break;
    case 'run.failed':
      n.status = 'failed';
      n.failure = { ...e.payload };
      n.gate = null;
      n.doing = e.payload.message;
      for (const a of AGENT_IDS) if (n.nodes[a] === 'running' || n.nodes[a] === 'gate') node(a, 'waiting');
      break;
    case 'skills.selected':
      n.skills = e.payload.skills.map((k) => ({ name: k.name, reason: k.reason }));
      act({ kind: 'message', agent: 'prompt_optimizer', text: `Picked ${e.payload.skills.length} skill${e.payload.skills.length === 1 ? '' : 's'}: ${e.payload.skills.map((k) => k.name).join(', ')}` });
      break;
    case 'tool.requested':
      // The step that follows says what happened; only refusals and approvals are worth a line.
      break;
    case 'tool.decided':
      if (e.payload.decision !== 'allowed') {
        act({ kind: 'system', text: e.payload.decision === 'denied'
          ? `A tool call was refused${e.payload.reason ? `: ${e.payload.reason}` : '.'}`
          : `A tool call needs your approval${e.payload.reason ? `: ${e.payload.reason}` : '.'}` });
      }
      break;
    case 'tool.result':
      if (!e.payload.ok) act({ kind: 'system', text: `A tool call failed${e.payload.error ? `: ${e.payload.error}` : '.'}` });
      break;
    case 'attachment.added': {
      const att = { ...e.payload.attachment };
      const idx = n.attachments.findIndex((a) => a.id === att.id);
      n.attachments = idx >= 0
        ? n.attachments.map((a, i) => (i === idx ? att : a))
        : [...n.attachments, att];
      if (idx < 0) act({ kind: 'user', agent: 'user', text: `Attached ${att.name}` });
      break;
    }
    case 'security.findings':
      n.findings = e.payload.findings;
      if (n.counters && e.payload.round !== undefined) n.counters = { ...n.counters, security: Math.max(n.counters.security, e.payload.round) };
      n.scan = { notRun: e.payload.notRun ?? [], osvDbDate: e.payload.osvDbDate, round: e.payload.round ?? 0, scanned: e.payload.scanned };
      if (e.payload.findings.length) {
        act({ kind: 'message', agent: 'security', text: `${e.payload.findings.length} finding${e.payload.findings.length === 1 ? '' : 's'}: ${e.payload.findings.map((f) => `${f.title} (${f.severity})`).join('; ')}` });
      }
      break;
    case 'review.verdict':
      n.verdict = { ...e.payload };
      if (n.counters && e.payload.round !== undefined) n.counters = { ...n.counters, review: Math.max(n.counters.review, e.payload.round) };
      act({ kind: 'message', agent: 'review', text: `${e.payload.verdict === 'approve' ? 'Approves' : 'Asks for changes'}: ${e.payload.summary}` });
      break;
    case 'commit.created':
      n.commit = { sha: e.payload.sha, branch: e.payload.branch, message: e.payload.message, merge: e.payload.merge, created: e.payload.created, initialized: e.payload.initialized };
      act({ kind: 'tool', agent: 'devops', text: `Committed ${e.payload.sha} to ${e.payload.branch}`, tool: 'git commit' });
      break;
    case 'run.stopped':
      // The run's last event (runs stored before Phase 3 also have a run.failed after it).
      n.stopped = e.payload.reason;
      n.status = 'failed';
      n.failure = { reason: 'stopped', message: e.payload.detail ?? (e.payload.reason === 'cost_cap' ? 'Stopped at your cost cap.' : 'You stopped the run.') };
      n.gate = null;
      n.doing = n.failure.message;
      for (const a of AGENT_IDS) if (n.nodes[a] === 'running' || n.nodes[a] === 'gate') node(a, 'waiting');
      break;
    case 'cost.updated':
      n.cost = e.payload.cost;
      n.tokens = e.payload.tokens;
      break;
  }
  return n;
}

export function replay(runId: string, events: ReadonlyArray<RunEvent>): RunView {
  return latestAttempts(events).reduce(reduceRun, emptyRun(runId));
}

/**
 * A worker step that did not finish (a worker or API restart) runs again from its start as a
 * new attempt, tagged in each event's `origin`. The stored history keeps every attempt; the
 * screens show only the latest attempt of each step, so nothing appears twice.
 */
export function latestAttempts(events: ReadonlyArray<RunEvent>): ReadonlyArray<RunEvent> {
  const latest = new Map<string, number>();
  for (const e of events) {
    if (!e.origin) continue;
    const key = `${e.origin.node}#${e.origin.step}`;
    latest.set(key, Math.max(latest.get(key) ?? 0, e.origin.attempt));
  }
  if (![...latest.values()].some((a) => a > 1)) return events;
  return events.filter((e) => !e.origin || e.origin.attempt === latest.get(`${e.origin.node}#${e.origin.step}`));
}

/** True when an event starts a later attempt of a step: the view must be built again from the history. */
export function supersedes(e: RunEvent): boolean {
  return !!e.origin && e.origin.attempt > 1;
}

/** The status word and tone the top bar chip shows. */
export function statusChip(v: RunView | null): { word: string; tone: 'signal' | 'pass' | 'caution' | 'fail' | null } {
  if (!v) return { word: 'No run', tone: null };
  switch (v.status) {
    case 'waiting': return { word: 'Needs you', tone: 'signal' };
    case 'handback': return { word: 'Needs you', tone: 'fail' };
    case 'budget': return { word: 'Budget reached', tone: 'caution' };
    case 'paused': return { word: 'Paused', tone: 'caution' };
    case 'healing': return { word: 'Healing', tone: 'caution' };
    case 'done': return { word: 'Done', tone: 'pass' };
    case 'failed': return { word: 'Failed', tone: 'fail' };
    default: return { word: 'Running', tone: 'caution' };
  }
}

/** True while the crew is moving (Pause and Stop make sense). */
export function isActive(v: RunView | null): boolean {
  return !!v && ['starting', 'planning', 'building', 'testing', 'healing'].includes(v.status);
}

export function isOpen(v: RunView | null): boolean {
  return !!v && v.status !== 'done' && v.status !== 'failed';
}
