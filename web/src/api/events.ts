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

/** All event types, for docs and tests. */
export const RUN_EVENT_TYPES: ReadonlyArray<RunEventType> = [
  'run.started', 'plan.proposed', 'gate.opened', 'gate.resolved', 'agent.started', 'agent.progress',
  'agent.finished', 'log.line', 'file.changed', 'tests.started', 'tests.failed', 'heal.attempt',
  'heal.exhausted', 'heal.stopped', 'tests.passed', 'review.opened', 'run.paused', 'run.resumed',
  'user.edited', 'steer.received', 'files.reverted', 'budget.reached', 'run.finished', 'run.failed',
  'cost.updated',
];
