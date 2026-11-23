/**
 * Every change to a run arrives as a RunEvent. Screens build their state from
 * these events only (see features/workspace/runView.ts), so a mock and a real
 * backend are interchangeable.
 */

import type { AgentId, TestResult } from './types.ts';

interface Ev<T extends string, P> {
  type: T;
  runId: string;
  /** Epoch ms. */
  at: number;
  payload: P;
}

export type GateKind = 'plan' | 'write' | 'review';

export interface FailedTest {
  name: string;
  /** Plain words: what failed and why. */
  message: string;
  /** The failing line of output, quoted as is. */
  quote: string;
}

export interface RunSummaryStats {
  filesChanged: number;
  testsPassing: number;
  testsTotal: number;
  cost: number;
  durationMs: number;
}

export type RunEvent =
  | Ev<'run.started', { chatId: string; projectId: string; prompt: string }>
  | Ev<'plan.proposed', { version: number; markdown: string; estimatedCost: number; files: string[] }>
  | Ev<'gate.opened', { gateId: string; kind: GateKind; title: string; detail: string; estimatedCost: number; path?: string }>
  | Ev<'gate.resolved', { gateId: string; kind: GateKind; decision: 'approved' | 'rejected'; reason?: string; edited?: boolean }>
  | Ev<'agent.started', { agent: AgentId; step: string }>
  | Ev<'agent.progress', { agent: AgentId; message: string; tool?: string }>
  | Ev<'agent.finished', { agent: AgentId; summary: string }>
  | Ev<'log.line', { agent?: AgentId; stream: 'stdout' | 'stderr' | 'system'; text: string }>
  | Ev<'file.changed', { path: string; before: string | null; after: string; agent: AgentId | 'user' }>
  | Ev<'tests.started', { tests: string[] }>
  | Ev<'tests.failed', { failed: FailedTest; results: TestResult[] }>
  | Ev<'heal.attempt', { attempt: number; max: number; path: string; diff: string; hint?: string }>
  | Ev<'heal.exhausted', { attempts: number; path: string; lastDiff: string }>
  | Ev<'heal.stopped', { attempt: number }>
  | Ev<'tests.passed', { results: TestResult[] }>
  | Ev<'review.opened', { files: string[]; summary: string }>
  | Ev<'run.paused', { reason: 'user' | 'user-edit' | 'budget'; detail?: string }>
  | Ev<'run.resumed', { note?: string }>
  | Ev<'user.edited', { path: string }>
  | Ev<'steer.received', { text: string }>
  | Ev<'files.reverted', { paths: string[] }>
  | Ev<'budget.reached', { cost: number; cap: number }>
  | Ev<'run.finished', { stats: RunSummaryStats }>
  | Ev<'run.failed', { reason: 'stopped' | 'rejected' | 'rolled-back'; message: string }>
  | Ev<'cost.updated', { cost: number; tokens: number }>;

export type RunEventType = RunEvent['type'];

/** All event types, for docs and tests. */
export const RUN_EVENT_TYPES: ReadonlyArray<RunEventType> = [
  'run.started', 'plan.proposed', 'gate.opened', 'gate.resolved', 'agent.started', 'agent.progress',
  'agent.finished', 'log.line', 'file.changed', 'tests.started', 'tests.failed', 'heal.attempt',
  'heal.exhausted', 'heal.stopped', 'tests.passed', 'review.opened', 'run.paused', 'run.resumed',
  'user.edited', 'steer.received', 'files.reverted', 'budget.reached', 'run.finished', 'run.failed',
  'cost.updated',
];
