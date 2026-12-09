/**
 * mockRunEngine.ts — a deterministic simulator of one Krevu run.
 *
 * Plays the lifecycle from the UX plan with the crew from the contract:
 * Prompt optimizer → Architect's plan → approve gate → Developer builds (DB and
 * API developers in parallel, then the Test engineer) → QA runs the tests → one
 * failing test → heal (2 attempts) → pass → Security checks → review gate →
 * DevOps commits → finished. Every change goes out as a
 * RunEvent. The engine's position (phase + step) is saved after every step, so
 * a reload continues the run where it was.
 *
 * Supports pause, stop, reject with a reason (re-plans once), a gate before
 * each file write (Settings → Approvals), "healing exhausted" (Settings →
 * Developer), hand-back actions, edits by hand, steering and the cost cap.
 */

import { CONTRACT_VERSION, type GateKind, type RunEvent } from '../events.ts';
import { agentLabel } from '../types.ts';
import type { AgentId, Attachment, DeveloperSubagent, MentionRef, RunPhase, RunSummary, Settings, TestResult } from '../types.ts';
import { unifiedDiff } from '../../lib/diff.ts';
import {
  BUILD_WRITES, ESTIMATED_COST, FAILING_TEST, HEAL_PATH, PLAN, PLAN_FILES, SKILLS, TEST_NAMES, titleFromPrompt, planWaves,
  USERS_V1, USERS_V2, USERS_V3, planMarkdown,
} from './script.ts';
import { toProjectNotes } from './mockProjects.ts';
import { Emitter, uid, type KeyValueStore } from './storage.ts';
import { buildMockWebFiles } from './webShowcase.ts';

/** Epoch milliseconds as the contract's ISO 8601 time. */
const iso = (ms: number): string => new Date(ms).toISOString();

/**
 * Events saved in this browser before the contract had versions and ISO times
 * (at: epoch ms, no contractVersion) are upgraded when they are loaded.
 */
function upgradeEvent(e: RunEvent): RunEvent {
  const old = e as unknown as { at: unknown; contractVersion?: unknown };
  const fresh = typeof old.at === 'string' && old.contractVersion === CONTRACT_VERSION;
  const up = (fresh ? e : { ...e, contractVersion: CONTRACT_VERSION, at: typeof old.at === 'number' ? iso(old.at) : String(old.at) }) as RunEvent;
  const payload = up.payload as { agent?: string; subagent?: DeveloperSubagent };
  const renamed = payload.agent ? OLD_AGENTS[payload.agent] : undefined;
  return renamed ? ({ ...up, payload: { ...payload, ...renamed } } as RunEvent) : up;
}

/** The crew before Phase 1, and who does that work now. */
const OLD_AGENTS: Record<string, { agent: AgentId; subagent?: DeveloperSubagent }> = {
  apiDev: { agent: 'developer', subagent: 'api_backend' },
  dbDev: { agent: 'developer', subagent: 'db' },
  authDev: { agent: 'developer', subagent: 'api_backend' },
  tests: { agent: 'qa' },
};

export const MAX_HEAL = 5;

/** Persisted position of one run. */
export interface EngineState {
  runId: string;
  chatId: string;
  projectId: string;
  prompt: string;
  phase: RunPhase;
  /** Next step within the phase. */
  pc: number;
  planVersion: number;
  rejects: number;
  healAttempt: number;
  /** Set by "Retry with a hint" or a fix by hand: the next retest passes. */
  fixPending: 'hint' | 'hand' | null;
  hint?: string;
  paused: boolean;
  pauseRequested: 'user' | 'user-edit' | null;
  gate: { id: string; kind: GateKind; path?: string } | null;
  approvedWrites: string[];
  skippedWrites: string[];
  editedPaths: string[];
  /** Latest content of every file this run wrote (before = project base). */
  files: Record<string, string>;
  cost: number;
  tokens: number;
  extraCap: number;
  startedAt: number;
  finishedAt?: number;
}

export interface EngineDeps {
  store: KeyValueStore;
  settings: () => Settings;
  /** Read a file of the project as it was before this run (null if new). */
  baseFile: (projectId: string, path: string) => string | null;
  /** Post a crew message into the run's chat. */
  say: (chatId: string, text: string, at: number) => void;
  now?: () => number;
  /** Multiplies every step duration (Playwright sets 0.05 to run fast). */
  speed?: () => number;
  schedule?: (fn: () => void, ms: number) => unknown;
  cancel?: (h: unknown) => void;
}

interface Step {
  /** Duration before the step's effects appear, in ms at normal speed. */
  ms: number;
  run: () => void;
}

/** A prompt about a web page: the mock's run builds front-end files for the showcase and visual check. */
const WEB_PROMPT = /\b(web ?page|website|landing page|front ?end|frontend|home ?page|web ?app|portfolio|html)\b/i;

const ACTIVE: RunPhase[] = ['planning', 'building', 'testing', 'healing'];

export class MockRunEngine {
  private readonly d: Required<Omit<EngineDeps, 'baseFile' | 'say' | 'settings' | 'store'>> & EngineDeps;
  private states = new Map<string, EngineState>();
  private logs = new Map<string, RunEvent[]>();
  private timers = new Map<string, unknown>();
  private perRun = new Map<string, Emitter<[RunEvent]>>();
  readonly changed = new Emitter();
  /** While seeding demo data: timestamps advance with the steps instead of the clock. */
  private virtualNow: number | null = null;
  private current: EngineState | null = null;
  /** Simulator switches forced on while seeding demo data. */
  overrides: Partial<Settings['dev']> = {};

  private dev(): Settings['dev'] {
    return { ...this.d.settings().dev, ...this.overrides };
  }

  constructor(deps: EngineDeps) {
    this.d = {
      ...deps,
      now: deps.now ?? (() => Date.now()),
      speed: deps.speed ?? (() => 1),
      schedule: deps.schedule ?? ((fn, ms) => setTimeout(fn, ms)),
      cancel: deps.cancel ?? ((h) => clearTimeout(h as ReturnType<typeof setTimeout>)),
    };
    for (const id of this.d.store.get<string[]>('runs', [])) {
      const s = this.d.store.get<EngineState | null>(`run.${id}.state`, null);
      if (!s) continue;
      this.states.set(id, s);
      this.logs.set(id, this.d.store.get<RunEvent[]>(`run.${id}.events`, []).map(upgradeEvent));
    }
  }

  /** Continue every run that was moving when the page was closed. */
  resumeAll() {
    for (const s of this.states.values()) if (ACTIVE.includes(s.phase) && !s.paused) this.next(s.runId, 300);
  }

  /* ---------------- reads ---------------- */

  ids(): string[] { return [...this.states.keys()]; }
  state(runId: string): EngineState | undefined { return this.states.get(runId); }
  events(runId: string): RunEvent[] { return this.logs.get(runId) ?? []; }

  summary(runId: string): RunSummary | undefined {
    const s = this.states.get(runId);
    if (!s) return undefined;
    return {
      id: s.runId, chatId: s.chatId, projectId: s.projectId, prompt: s.prompt, phase: s.phase,
      paused: s.paused, startedAt: iso(s.startedAt), finishedAt: s.finishedAt === undefined ? undefined : iso(s.finishedAt), cost: s.cost,
    };
  }

  subscribe(runId: string, cb: (e: RunEvent) => void) {
    let em = this.perRun.get(runId);
    if (!em) { em = new Emitter(); this.perRun.set(runId, em); }
    return em.on(cb);
  }

  /* ---------------- lifecycle ---------------- */

  /** `at` back-dates the run (demo data). */
  start(p: { chatId: string; projectId: string; prompt: string; mentions?: MentionRef[]; attachments?: Attachment[] }, at?: number): string {
    const runId = uid('run');
    if (at !== undefined) this.virtualNow = at;
    const s: EngineState = {
      runId, chatId: p.chatId, projectId: p.projectId, prompt: p.prompt, phase: 'planning', pc: 0, planVersion: 1, rejects: 0, healAttempt: 0, fixPending: null,
      paused: false, pauseRequested: null, gate: null, approvedWrites: [], skippedWrites: [], editedPaths: [],
      files: {}, cost: 0, tokens: 0, extraCap: 0, startedAt: this.now(),
    };
    this.states.set(runId, s);
    this.logs.set(runId, []);
    this.d.store.set('runs', this.ids());
    const notesText = this.d.baseFile(p.projectId, 'KREVU.md');
    const notes = notesText !== null ? toProjectNotes(notesText) : null;
    this.emit(s, 'run.started', {
      chatId: p.chatId,
      projectId: p.projectId,
      prompt: p.prompt,
      ...(notes?.exists ? { projectNotes: { sizeBytes: notes.sizeBytes, preview: notes.preview, truncated: notes.truncated } } : {}),
      ...(p.mentions?.length ? { mentions: p.mentions } : {}),
    });
    for (const att of p.attachments ?? []) {
      this.emit(s, 'attachment.added', { attachment: att });
    }
    if (at !== undefined) { this.virtualNow = null; return runId; }
    this.next(runId, 200);
    return runId;
  }

  /** Remove every run (Reset demo data). */
  clear() {
    for (const id of this.ids()) {
      this.cancelTimer(id);
      this.d.store.remove(`run.${id}.state`);
      this.d.store.remove(`run.${id}.events`);
    }
    this.states.clear();
    this.logs.clear();
    this.d.store.set('runs', []);
    this.changed.emit();
  }

  /**
   * Play a run instantly, without timers, until `until` says stop (demo data).
   * Gates are answered by `answer`.
   */
  fastForward(runId: string, until: (s: EngineState) => boolean, answer: (s: EngineState) => 'approve' | 'wait' = () => 'approve', startAt?: number) {
    const s = this.states.get(runId);
    if (!s) return;
    this.cancelTimer(runId);
    this.virtualNow = startAt ?? this.now();
    for (let guard = 0; guard < 500 && !until(s); guard++) {
      if (s.gate) {
        if (answer(s) === 'wait') break;
        this.approve(runId, s.gate.id);
        this.cancelTimer(runId);
        continue;
      }
      if (!ACTIVE.includes(s.phase) || s.paused) break;
      const steps = this.steps(s);
      const step = steps[s.pc];
      this.virtualNow += step ? step.ms : 0;
      this.runStep(s, true);
      this.cancelTimer(runId);
    }
    this.virtualNow = null;
  }

  /* ---------------- user actions ---------------- */

  approve(runId: string, gateId: string, editedPlan?: string) {
    const s = this.states.get(runId);
    if (!s?.gate || s.gate.id !== gateId) return;
    const g = s.gate;
    s.gate = null;
    this.emit(s, 'gate.resolved', { gateId, kind: g.kind, decision: 'approved', edited: !!editedPlan });
    if (g.kind === 'plan') {
      if (editedPlan) this.emit(s, 'agent.progress', { agent: 'architect', message: 'Using your edited plan.' });
      this.say(s, 'Plan approved. The crew is building.');
      this.go(s, 'building');
    } else if (g.kind === 'write') {
      if (g.path) s.approvedWrites.push(g.path);
      this.go(s, 'building', s.pc);
    } else {
      this.emit(s, 'agent.finished', { agent: 'review', summary: 'You approved the changes.' });
      this.emit(s, 'agent.started', { agent: 'devops', step: 'Committing the change' });
      this.emit(s, 'agent.progress', { agent: 'devops', message: `Committed ${Object.keys(s.files).length} files to the run branch`, tool: 'git commit' });
      this.emit(s, 'commit.created', { sha: commitSha(s.runId), message: titleFromPrompt(s.prompt), branch: `krevu/${s.runId}`, files: Object.keys(s.files) });
      this.emit(s, 'agent.finished', { agent: 'devops', summary: 'Change committed.' });
      this.finish(s);
      return;
    }
    this.next(runId, 400);
  }

  reject(runId: string, gateId: string, reason: string) {
    const s = this.states.get(runId);
    if (!s?.gate || s.gate.id !== gateId) return;
    const g = s.gate;
    s.gate = null;
    this.emit(s, 'gate.resolved', { gateId, kind: g.kind, decision: 'rejected', reason });
    if (g.kind === 'plan' && s.rejects === 0) {
      s.rejects = 1;
      s.planVersion = 2;
      this.say(s, `Plan rejected: "${reason}". The Architect is revising it.`);
      this.go(s, 'planning');
      this.next(runId, 400);
    } else if (g.kind === 'write' && g.path) {
      s.skippedWrites.push(g.path);
      this.emit(s, 'agent.progress', { agent: 'developer', subagent: BUILD_WRITES[writeKey(g.path)]?.subagent ?? 'api_backend', message: `Skipped writing ${g.path}, as you asked.` });
      this.go(s, 'building', s.pc + 1);
      this.next(runId, 400);
    } else {
      this.fail(s, 'rejected', g.kind === 'review' ? 'You rejected the changes at review. Nothing was kept.' : 'You rejected the revised plan. The run has stopped.');
    }
  }

  pause(runId: string) {
    const s = this.states.get(runId);
    if (!s || !ACTIVE.includes(s.phase) || s.paused) return;
    s.pauseRequested = 'user';
    this.save(s);
    this.changed.emit();
  }

  resume(runId: string) {
    const s = this.states.get(runId);
    if (!s) return;
    if (s.pauseRequested && !s.paused) { s.pauseRequested = null; this.save(s); this.changed.emit(); return; }
    if (!s.paused) {
      // Hand-back after an edit by hand: run the tests again with your fix.
      if (s.phase === 'handback' && s.fixPending === 'hand') {
        this.emit(s, 'run.resumed', { note: `Running the tests again with your edit to ${s.editedPaths.at(-1) ?? HEAL_PATH}.` });
        this.go(s, 'testing');
        this.next(runId, 300);
      }
      return;
    }
    s.paused = false;
    const edited = s.editedPaths.at(-1);
    this.emit(s, 'run.resumed', { note: edited ? `Continuing from your edit to ${edited}.` : undefined });
    this.next(runId, 300);
  }

  stop(runId: string) {
    const s = this.states.get(runId);
    if (!s || s.phase === 'done' || s.phase === 'failed') return;
    s.gate = null;
    this.end(s);
    this.emit(s, 'run.stopped', { reason: 'user', detail: 'You stopped the run.' });
    this.say(s, 'You stopped the run.');
  }

  stopHealing(runId: string) {
    const s = this.states.get(runId);
    if (!s || s.phase !== 'healing') return;
    this.cancelTimer(runId);
    this.emit(s, 'heal.stopped', { attempt: s.healAttempt });
    this.go(s, 'handback');
    this.say(s, 'Healing stopped. Edit by hand, retry with a hint, or roll back.');
  }

  retryWithHint(runId: string, hint: string) {
    const s = this.states.get(runId);
    if (!s || s.phase !== 'handback') return;
    // The attempt count goes on, as with the real backend: a retry after the limit is attempt 6.
    s.fixPending = 'hint';
    s.hint = hint;
    this.emit(s, 'agent.progress', { agent: 'qa', message: `Retrying with your hint: "${hint}"` });
    this.go(s, 'healing');
    this.next(runId, 300);
  }

  rollBack(runId: string) {
    const s = this.states.get(runId);
    if (!s || s.phase === 'done' || s.phase === 'failed') return;
    // Every file goes back to the project's own version; files the run created disappear.
    const paths = Object.keys(s.files);
    s.files = {};
    this.emit(s, 'files.reverted', { paths });
    this.fail(s, 'rolled-back', 'Rolled back. Your files are as they were before this run.');
  }

  /** A change by hand: recorded now; a moving run pauses at the next safe step. */
  userEdit(runId: string, path: string, content: string) {
    const s = this.states.get(runId);
    if (!s || s.phase === 'done' || s.phase === 'failed') return;
    const before = s.files[path] ?? this.d.baseFile(s.projectId, path);
    if (before === content) return;
    s.files[path] = content;
    const first = !s.editedPaths.includes(path) || s.editedPaths.at(-1) !== path;
    if (!s.editedPaths.includes(path)) s.editedPaths.push(path);
    else { s.editedPaths = s.editedPaths.filter((p) => p !== path); s.editedPaths.push(path); }
    this.emit(s, 'file.changed', { path, before, after: content, agent: 'user' });
    if (first) this.emit(s, 'user.edited', { path });
    if (s.phase === 'handback') s.fixPending = 'hand';
    if (ACTIVE.includes(s.phase) && !s.paused && !s.pauseRequested) s.pauseRequested = 'user-edit';
    this.save(s);
  }

  steer(runId: string, text: string) {
    const s = this.states.get(runId);
    if (!s) return;
    this.emit(s, 'steer.received', { text });
    this.say(s, 'Noted. The crew will use this from the next step.');
  }

  raiseCap(runId: string, by: number) {
    const s = this.states.get(runId);
    if (!s) return;
    s.extraCap += by;
    if (s.paused) this.resume(runId);
    else this.save(s);
  }

  /* ---------------- the script ---------------- */

  private steps(s: EngineState): Step[] {
    const slow = this.dev().slowMode;
    const st = (ms: number, run: () => void): Step => ({ ms: ms * (slow ? 3 : 1), run });
    const prog = (agent: AgentId, message: string, tool?: string, subagent?: DeveloperSubagent) => this.emit(s, 'agent.progress', { agent, subagent, message, tool });
    const log = (text: string, agent?: AgentId, stream: 'stdout' | 'stderr' | 'system' = 'stdout', subagent?: DeveloperSubagent) => this.emit(s, 'log.line', { agent, subagent, stream, text });
    const dev = (subagent: DeveloperSubagent, step: string) => this.emit(s, 'agent.started', { agent: 'developer', subagent, step });
    const devDone = (subagent: DeveloperSubagent, summary: string) => this.emit(s, 'agent.finished', { agent: 'developer', subagent, summary });

    switch (s.phase) {
      case 'planning':
        return [
          ...(s.planVersion === 1 ? [
            st(500, () => this.emit(s, 'agent.started', { agent: 'prompt_optimizer', step: 'Reading your prompt' })),
            st(900, () => {
              prog('prompt_optimizer', 'Matched the prompt to skills in the vault', 'vault.search');
              this.emit(s, 'skills.selected', { skills: SKILLS });
              this.cost(s, 0.01, 1200);
              this.emit(s, 'agent.finished', { agent: 'prompt_optimizer', summary: 'Prompt ready for the Architect.' });
            }),
          ] : []),
          st(600, () => {
            this.emit(s, 'agent.started', { agent: 'architect', step: s.planVersion > 1 ? 'Revising the plan' : 'Reading the project' });
            log(`$ krevu plan ${s.planVersion > 1 ? '--revise ' : ''}"${s.prompt}"`, 'architect', 'system');
          }),
          st(1200, () => { prog('architect', 'Read package.json and src/server.ts', 'read_file'); log('Found Node 24 and no dependencies; no auth and no users yet.', 'architect'); this.cost(s, 0.03, 3400); }),
          st(1400, () => { prog('architect', 'Searched the project for existing routes', 'search "router"'); log('1 route: GET /health', 'architect'); this.cost(s, 0.02, 2100); }),
          st(1200, () => {
            const reason = s.rejects ? this.lastRejectReason(s) : undefined;
            const md = planMarkdown(s.prompt, s.planVersion, this.d.settings().costCap + s.extraCap, reason);
            this.emit(s, 'plan.proposed', { version: s.planVersion, markdown: md, estimatedCost: ESTIMATED_COST, files: PLAN_FILES, plan: PLAN });
            this.emit(s, 'agent.finished', { agent: 'architect', summary: `Plan version ${s.planVersion} is ready.` });
            this.cost(s, 0.04, 5200);
            this.say(s, s.planVersion > 1 ? 'Revised plan ready for your review.' : 'Plan ready for your review.');
            this.openGate(s, 'plan', s.planVersion > 1 ? 'Approve the revised plan?' : 'Approve the plan?', `The Architect proposes ${PLAN_FILES.length} files. The crew writes no code until you approve.`, ESTIMATED_COST);
          }),
        ];
      case 'building': {
        const write = (key: string) => (): void => {
          const w = BUILD_WRITES[key];
          if (s.skippedWrites.includes(w.path)) return;
          if (this.d.settings().approvals.gateBeforeWrite && !s.approvedWrites.includes(w.path)) {
            this.openGate(s, 'write', `Write ${w.path}?`, `${agentLabel(w.agent, w.subagent)} wants to ${w.before === null ? 'create' : 'change'} ${w.path}.`, 0.02, w.path);
            return;
          }
          if (s.editedPaths.includes(w.path)) { prog(w.agent, `Kept your version of ${w.path}.`, undefined, w.subagent); return; }
          const requestId = uid('req');
          const [tool] = w.tool.split(' ');
          this.emit(s, 'tool.requested', { requestId, agent: w.agent, subagent: w.subagent, tool, arguments: { path: w.path } });
          this.emit(s, 'tool.decided', { requestId, decision: 'allowed', reason: 'The plan lets this task write this file.' });
          this.writeFile(s, w.agent, w.path, w.after, w.subagent);
          this.emit(s, 'tool.result', { requestId, ok: true, summary: `${w.before === null ? 'Created' : 'Changed'} ${w.path}` });
          prog(w.agent, w.before === null ? `Created ${w.path}` : `Changed ${w.path}`, w.tool, w.subagent);
          this.cost(s, 0.03, 3900);
        };
        return [
          st(700, () => {
            dev('api_backend', 'Writing the auth and the routes');
            dev('db', 'Writing the schema');
            log('$ krevu build --parallel 2', undefined, 'system');
          }),
          st(1400, write('db')),
          st(1200, write('users')),
          st(1300, write('auth')),
          st(1100, () => { prog('developer', 'Ran the migration in the sandbox', 'sandbox_exec npm run migrate', 'db'); log('migrate: created table users (id, email, password_hash)', 'developer', 'stdout', 'db'); this.cost(s, 0.02, 1800); }),
          st(1200, write('server')),
          st(800, () => devDone('db', 'Schema and queries written.')),
          st(1200, () => { prog('developer', 'Set tokens to expire after 15 minutes', undefined, 'api_backend'); log('auth: signToken expiresIn=15m', 'developer', 'stdout', 'api_backend'); this.cost(s, 0.02, 2200); }),
          ...(WEB_PROMPT.test(s.prompt) ? [
            st(900, () => {
              dev('frontend', 'Writing index.html, styles.css and interactive script');
              for (const f of buildMockWebFiles(s.prompt)) {
                if (s.skippedWrites.includes(f.path)) continue;
                if (s.editedPaths.includes(f.path)) {
                  prog('developer', `Kept your version of ${f.path}.`, undefined, 'frontend');
                  continue;
                }
                const requestId = uid('req');
                this.emit(s, 'tool.requested', { requestId, agent: 'developer', subagent: 'frontend', tool: 'write_file', arguments: { path: f.path } });
                this.emit(s, 'tool.decided', { requestId, decision: 'allowed', reason: 'The plan lets this task write this file.' });
                this.writeFile(s, 'developer', f.path, f.content, 'frontend');
                this.emit(s, 'tool.result', { requestId, ok: true, summary: `Created ${f.path}` });
                prog('developer', `Created ${f.path}`, `write_file ${f.path}`, 'frontend');
              }
              devDone('frontend', 'HTML, CSS and interactive script written.');
              this.cost(s, 0.03, 3500);
            }),
          ] : []),
          st(900, () => {
            devDone('api_backend', 'Auth and routes written and wired in.');
            this.go(s, 'testing', -1);
          }),
        ];
      }
      case 'testing':
        return [
          st(700, () => {
            if (!s.files['tests/users.test.ts']) {
              dev('test_engineer', 'Writing the tests');
              this.writeFile(s, 'developer', 'tests/users.test.ts', BUILD_WRITES.tests.after, 'test_engineer');
              prog('developer', 'Created tests/users.test.ts', BUILD_WRITES.tests.tool, 'test_engineer');
              devDone('test_engineer', '5 tests written.');
            }
            this.emit(s, 'agent.started', { agent: 'qa', step: s.healAttempt || s.fixPending ? 'Running the tests again' : 'Running the tests' });
            this.emit(s, 'tests.started', { tests: TEST_NAMES });
            log('$ npm test', 'qa', 'system');
          }),
          st(1600, () => {
            for (const t of TEST_NAMES.filter((n) => n !== FAILING_TEST.name)) log(`  ✓ ${t}`, 'qa');
            this.cost(s, 0.01, 900);
            this.retestOutcome(s, 0);
          }),
        ];
      case 'healing':
        return [
          st(1500, () => {
            s.healAttempt += 1;
            const before = s.files[HEAL_PATH] ?? USERS_V1;
            const exhaust = this.dev().healingExhausted && s.fixPending !== 'hint';
            const after = s.fixPending === 'hint' || (!exhaust && s.healAttempt >= 2) ? USERS_V3 : USERS_V2;
            const diff = unifiedDiff(HEAL_PATH, before, after);
            if (before !== after) this.writeFile(s, 'developer', HEAL_PATH, after, 'api_backend');
            this.emit(s, 'heal.attempt', { attempt: s.healAttempt, max: MAX_HEAL, path: HEAL_PATH, diff, hint: s.fixPending === 'hint' ? s.hint : undefined });
            prog('developer', `Patched ${HEAL_PATH} (attempt ${s.healAttempt} of ${MAX_HEAL})`, `edit_file ${HEAL_PATH}`, 'api_backend');
            this.cost(s, 0.03, 3100);
          }),
          st(1300, () => {
            log(`$ npm test -- users.delete   # attempt ${s.healAttempt} of ${MAX_HEAL}`, 'qa', 'system');
            this.retestOutcome(s, s.healAttempt);
          }),
        ];
      default:
        return [];
    }
  }

  /** After a test run: fail (and heal), hand back, or pass and open the review. */
  private retestOutcome(s: EngineState, attempt: number) {
    const exhausted = this.dev().healingExhausted;
    const passes = s.fixPending !== null || (attempt >= 2 && !exhausted);
    const results = (failing: boolean): TestResult[] => TEST_NAMES.map((name) => ({
      name, status: failing && name === FAILING_TEST.name ? 'fail' : 'pass', ms: name.length * 3,
    }));
    if (passes) {
      this.emit(s, 'log.line', { agent: 'qa', stream: 'stdout', text: `  ✓ ${FAILING_TEST.name}` });
      this.emit(s, 'log.line', { agent: 'qa', stream: 'stdout', text: `Tests: ${TEST_NAMES.length} passed, ${TEST_NAMES.length} total` });
      this.emit(s, 'tests.passed', { results: results(false) });
      this.emit(s, 'agent.finished', { agent: 'qa', summary: attempt ? `All tests pass after ${attempt} heal attempt${attempt > 1 ? 's' : ''}.` : 'All tests pass.' });
      // Phase 7: the visual check runs only for a web front end. The demo is an API, so it says why it skips;
      // a prompt about a web page gets the check the real crew runs, with stand-in screenshots.
      if (WEB_PROMPT.test(s.prompt)) this.visualCheck(s);
      else this.emit(s, 'visual.finished', { round: 0, skipped: 'The project has no web front end: .krevu/sandbox.json names no serve command and the plan has no frontend task.', shots: [], failures: [], open: [] });
      this.emit(s, 'agent.started', { agent: 'security', step: 'Checking the change' });
      this.emit(s, 'agent.progress', { agent: 'security', message: `Checked ${Object.keys(s.files).length} changed files for secrets, injection and auth gaps`, tool: 'security.scan' });
      this.emit(s, 'security.findings', { findings: [], round: 0, scanned: Object.keys(s.files).length });
      this.emit(s, 'agent.finished', { agent: 'security', summary: 'No security issues found.' });
      s.fixPending = null;
      this.say(s, attempt ? `Tests pass after ${attempt} heal attempt${attempt > 1 ? 's' : ''}.` : 'Tests pass.');
      this.openReview(s);
      return;
    }
    this.emit(s, 'log.line', { agent: 'qa', stream: 'stderr', text: `  ✗ ${FAILING_TEST.name}\n${FAILING_TEST.quote}` });
    this.emit(s, 'log.line', { agent: 'qa', stream: 'stdout', text: `Tests: 1 failed, ${TEST_NAMES.length - 1} passed, ${TEST_NAMES.length} total` });
    this.emit(s, 'tests.failed', { failed: FAILING_TEST, results: results(true) });
    if (attempt >= MAX_HEAL) {
      this.emit(s, 'heal.exhausted', { attempts: attempt, path: HEAL_PATH, lastDiff: unifiedDiff(HEAL_PATH, USERS_V1, s.files[HEAL_PATH] ?? USERS_V1) });
      this.go(s, 'handback');
      this.say(s, `Couldn't fix this in ${MAX_HEAL} attempts.`);
      return;
    }
    if (attempt === 0) this.say(s, `${FAILING_TEST.name} failed. Healing.`);
    this.go(s, 'healing', -1);
  }

  private openReview(s: EngineState) {
    this.emit(s, 'agent.started', { agent: 'review', step: 'Waiting for your review' });
    const files = Object.keys(s.files);
    const acceptance = PLAN.tasks.flatMap((t) => t.acceptance.map((check) => ({ task: t.id, check, status: 'met' as const, file: t.filesAllowed[0], line: 1 })));
    this.emit(s, 'review.verdict', { verdict: 'approve', summary: `The change does what the plan says; ${files.length} files reviewed.`, comments: [], acceptance, round: 0 });
    const developer = planWaves(PLAN) + s.healAttempt;
    this.emit(s, 'review.opened', {
      files, summary: `${files.length} files changed, all ${TEST_NAMES.length} tests pass.`,
      tests: { passed: true, total: TEST_NAMES.length, failed: 0, skipped: 0 }, healAttempts: s.healAttempt, flaggedTests: [], round: 1,
      counters: { heal: s.healAttempt, security: 0, review: 0, changes: 0, visual: 0, developer, developerCap: 12 }, cost: s.cost, blocking: [],
    });
    this.say(s, 'Changes ready for your review.');
    this.openGate(s, 'review', 'Approve the changes?', `${files.length} files changed and all ${TEST_NAMES.length} tests pass. Approving keeps the changes in your project.`, 0);
  }

  private finish(s: EngineState) {
    const files = Object.keys(s.files).length;
    s.phase = 'done';
    s.finishedAt = this.now();
    this.emit(s, 'run.finished', { stats: { filesChanged: files, testsPassing: TEST_NAMES.length, testsTotal: TEST_NAMES.length, cost: s.cost, durationMs: s.finishedAt - s.startedAt } });
    this.say(s, `Done. ${files} files changed, ${TEST_NAMES.length} tests passing, $${s.cost.toFixed(2)}.`);
    this.save(s);
  }

  /** The run is over without finishing (the caller emits the last event). */
  private end(s: EngineState) {
    this.cancelTimer(s.runId);
    s.phase = 'failed';
    s.paused = false;
    s.pauseRequested = null;
    s.finishedAt = this.now();
  }

  private fail(s: EngineState, reason: 'rejected' | 'rolled-back', message: string) {
    this.end(s);
    this.emit(s, 'run.failed', { reason, message });
    this.say(s, message);
    this.save(s);
  }

  /* ---------------- machinery ---------------- */

  private openGate(s: EngineState, kind: GateKind, title: string, detail: string, estimatedCost: number, path?: string) {
    const id = uid('gate');
    s.gate = { id, kind, path };
    s.phase = kind === 'plan' ? 'plan-gate' : kind === 'write' ? 'write-gate' : 'review-gate';
    this.emit(s, 'gate.opened', { gateId: id, kind, title, detail, estimatedCost, path });
  }

  private writeFile(s: EngineState, agent: AgentId, path: string, after: string, subagent?: DeveloperSubagent) {
    const before = s.files[path] ?? this.d.baseFile(s.projectId, path);
    s.files[path] = after;
    this.emit(s, 'file.changed', { path, before, after, agent, subagent });
  }

  private cost(s: EngineState, usd: number, tokens: number) {
    s.cost = Math.round((s.cost + usd) * 100) / 100;
    s.tokens += tokens;
    const cap = this.d.settings().costCap + s.extraCap;
    this.emit(s, 'cost.updated', { cost: s.cost, tokens: s.tokens, cap, remaining: Math.round((cap - s.cost) * 100) / 100 });
    if (s.cost >= cap && !s.paused) {
      this.emit(s, 'budget.reached', { cost: s.cost, cap });
      s.pauseRequested = null;
      s.paused = true;
      this.emit(s, 'run.paused', { reason: 'budget', detail: `Paused at your cost cap of $${cap.toFixed(2)}.` });
    }
  }

  private lastRejectReason(s: EngineState): string | undefined {
    const log = this.events(s.runId);
    for (let i = log.length - 1; i >= 0; i--) {
      const e = log[i];
      if (e.type === 'gate.resolved' && e.payload.decision === 'rejected') return e.payload.reason;
    }
    return undefined;
  }

  /** Move to a phase. pc -1 means "start of the phase, after this step" (set before the step's pc++). */
  private go(s: EngineState, phase: RunPhase, pc = 0) {
    s.phase = phase;
    s.pc = pc;
    this.save(s);
  }

  private runStep(s: EngineState, sync = false) {
    if (s.gate || !ACTIVE.includes(s.phase)) return;
    if (s.paused) return;
    const steps = this.steps(s);
    const step = steps[s.pc];
    if (!step) return;
    const phase = s.phase, pc = s.pc;
    this.current = s;
    step.run();
    this.current = null;
    // The step may have moved the run (gate, new phase). Only advance if it did not.
    if (s.phase === phase && s.pc === pc && !s.gate) s.pc += 1;
    else if (s.pc === -1) s.pc = 0;
    // A safe point: honour a pause request now.
    if (s.pauseRequested && ACTIVE.includes(s.phase) && !s.gate) {
      const reason = s.pauseRequested;
      s.pauseRequested = null;
      s.paused = true;
      const edited = s.editedPaths.at(-1);
      this.emit(s, 'run.paused', { reason, detail: reason === 'user-edit' && edited ? `Paused because you edited ${edited}.` : 'Paused by you.' });
    }
    this.save(s);
    if (!sync) this.next(s.runId);
  }

  private next(runId: string, ms?: number) {
    const s = this.states.get(runId);
    if (!s || s.gate || s.paused || !ACTIVE.includes(s.phase)) return;
    this.cancelTimer(runId);
    const step = this.steps(s)[s.pc];
    const wait = (ms ?? step?.ms ?? 600) * this.d.speed();
    this.timers.set(runId, this.d.schedule(() => {
      this.timers.delete(runId);
      this.runStep(s);
    }, wait));
  }

  private cancelTimer(runId: string) {
    const h = this.timers.get(runId);
    if (h !== undefined) this.d.cancel(h);
    this.timers.delete(runId);
  }

  private say(s: EngineState, text: string) {
    this.d.say(s.chatId, text, this.now());
  }

  private now() {
    return this.virtualNow ?? this.d.now();
  }

  /** The mock's visual check: the MCP calls the QA agent makes through the tool gate, and three screenshots that pass. */
  private visualCheck(s: EngineState) {
    const widths = [390, 768, 1280];
    this.emit(s, 'agent.started', { agent: 'qa', step: 'Looking at the page' });
    this.emit(s, 'visual.started', { round: 0, widths });
    const mcp = (tool: string, args: Record<string, unknown> = {}) => {
      const requestId = uid('req');
      this.emit(s, 'tool.requested', { requestId, agent: 'qa', tool: 'mcp.call', arguments: { server: 'playwright', tool, arguments: args } });
      this.emit(s, 'tool.decided', { requestId, decision: 'allowed', reason: 'An approved server, a Krevu tool, the project page.' });
      this.emit(s, 'tool.result', { requestId, ok: true, summary: `playwright ${tool}` });
    };
    mcp('browser_navigate', { url: 'http://localhost:4173/' });
    for (const width of widths) {
      mcp('browser_resize', { width, height: 900 });
      mcp('browser_evaluate', { function: 'page-facts' });
      mcp('browser_take_screenshot', { type: 'png', fullPage: true });
    }
    mcp('browser_console_messages', { level: 'error' });
    mcp('browser_network_requests', {});
    mcp('browser_close');
    this.emit(s, 'visual.finished', {
      round: 0,
      shots: widths.map((width) => ({ width, fileId: `f_${'0'.repeat(16)}${width.toString(16).padStart(4, '0')}.png` })),
      facts: { status: 200, title: titleFromPrompt(s.prompt), consoleErrors: [], failedRequests: [], blank: false, horizontalScroll390: false, missingAlt: ['/img/hero.png'] },
      failures: [], open: [],
      observations: ['The heading wraps to three lines at 390 px; a shorter heading may read better on phones.'],
    });
    this.emit(s, 'agent.finished', { agent: 'qa', summary: 'The page loads at 390, 768 and 1280 px with no console errors.' });
  }

  private emit<T extends RunEvent['type']>(s: EngineState, type: T, payload: Extract<RunEvent, { type: T }>['payload']) {
    const e = { contractVersion: CONTRACT_VERSION, type, runId: s.runId, at: iso(this.now()), payload } as RunEvent;
    const log = this.logs.get(s.runId) ?? [];
    log.push(e);
    this.logs.set(s.runId, log);
    this.d.store.set(`run.${s.runId}.events`, log);
    this.perRun.get(s.runId)?.emit(e);
    if (this.current !== s) this.save(s);
    this.changed.emit();
  }

  private save(s: EngineState) {
    this.d.store.set(`run.${s.runId}.state`, s);
  }

  /** Populate per-call token split (`call`) on stored cost.updated events for recent demo runs without changing golden runs. */
  enrichTokenSplit(runId: string) {
    const log = this.logs.get(runId);
    if (!log) return;
    let prevTokens = 0;
    const enriched = log.map((e) => {
      if (e.type !== 'cost.updated') return e;
      const dt = Math.max(0, e.payload.tokens - prevTokens);
      prevTokens = Math.max(prevTokens, e.payload.tokens);
      const output = Math.round(dt * 0.25);
      const input = Math.max(0, dt - output);
      const cached = Math.round(input * 0.4);
      return { ...e, payload: { ...e.payload, call: { input, cached, output } } };
    });
    this.logs.set(runId, enriched);
    this.d.store.set(`run.${runId}.events`, enriched);
    this.changed.emit();
  }

  /** Test/demo helper: remove per-call token split (`call`) from stored cost.updated events to model pre-Phase-6 runs. */
  stripTokenSplit(runId: string) {
    const log = this.logs.get(runId);
    if (!log) return;
    const stripped = log.map((e) => {
      if (e.type !== 'cost.updated') return e;
      const { call: _dropped, ...rest } = e.payload;
      return { ...e, payload: rest };
    });
    this.logs.set(runId, stripped);
    this.d.store.set(`run.${runId}.events`, stripped);
    this.changed.emit();
  }
}

function writeKey(path: string): string {
  return Object.keys(BUILD_WRITES).find((k) => BUILD_WRITES[k].path === path) ?? 'users';
}

/** A stable short commit id for a run (the mock does not run git). */
function commitSha(runId: string): string {
  let h = 2166136261;
  for (const c of runId) h = Math.imul(h ^ c.charCodeAt(0), 16777619) >>> 0;
  return h.toString(16).padStart(8, '0').slice(0, 7);
}
