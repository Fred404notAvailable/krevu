/**
 * Every change to a run arrives as a RunEvent. Screens build their state from
 * these events only (see features/runs/runView.ts), so a mock and a real
 * backend are interchangeable.
 *
 * The types are generated from contracts/schema (see generated/contracts.ts);
 * this file only re-exports them and adds runtime values.
 */

import type { RunEvent, RunEventType } from './generated/contracts.ts';

export type {
  ContractVersion, FailedTest, GateKind, RunEvent, RunEventType, RunFailReason, RunSummaryStats, Timestamp,
} from './generated/contracts.ts';

/** The contract version this web app writes and expects (contracts/schema/common.schema.json). */
export const CONTRACT_VERSION = 1 as const;

/** The payload of one event type. */
export type PayloadOf<T extends RunEventType> = Extract<RunEvent, { type: T }>['payload'];

/**
 * Every event type, keyed by the generated union so the compiler refuses a list
 * that misses one or names one the contract does not have.
 */
const EVENT_TYPES: Record<RunEventType, true> = {
  'run.started': true, 'plan.proposed': true, 'gate.opened': true, 'gate.resolved': true, 'agent.started': true,
  'agent.progress': true, 'agent.finished': true, 'log.line': true, 'file.changed': true, 'tests.started': true,
  'tests.failed': true, 'heal.attempt': true, 'heal.exhausted': true, 'heal.stopped': true, 'tests.passed': true,
  'review.opened': true, 'run.paused': true, 'run.resumed': true, 'user.edited': true, 'steer.received': true,
  'files.reverted': true, 'budget.reached': true, 'run.finished': true, 'run.failed': true, 'cost.updated': true,
  'skills.selected': true, 'tool.requested': true, 'tool.decided': true, 'tool.result': true, 'attachment.added': true,
  'security.findings': true, 'review.verdict': true, 'commit.created': true, 'run.stopped': true, 'rounds.exhausted': true,
  'visual.started': true, 'visual.finished': true,
};

/** All event types, for docs and tests. */
export const RUN_EVENT_TYPES: ReadonlyArray<RunEventType> = Object.keys(EVENT_TYPES) as RunEventType[];
