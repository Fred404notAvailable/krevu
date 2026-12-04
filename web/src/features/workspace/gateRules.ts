import type { Acknowledgement, SecurityFinding } from '../../api/generated/contracts';
import type { RunView } from '../runs/runView';

/** Gate 2's rules for Approve, shared by the gate card and its tests. */

/** The critical findings that keep Approve disabled: open, in a kept file (or none), not acknowledged. */
export function blockingFindings(findings: SecurityFinding[] | null, kept: string[] | undefined, acked: string[]): SecurityFinding[] {
  return (findings ?? []).filter((f) => f.severity === 'critical' && (f.state ?? 'open') === 'open'
    && (!kept || !f.file || kept.includes(f.file)) && !acked.includes(f.id));
}

/** The person's acknowledgements as they type them: finding ID to reason (a ticked box with no reason yet is ''). */
export type AckDraft = Record<string, string>;

/** Why an acknowledgement's reason is not good enough yet, or nothing (the API's rule: one line, 3 to 200 characters). */
export function ackReasonProblem(reason: string): string | undefined {
  const r = reason.trim();
  if (!r) return 'Say why you accept the risk.';
  if (r.length < 3) return 'The reason needs at least 3 characters.';
  if (r.length > 200) return 'The reason can be at most 200 characters.';
  if (/[\r\n]/.test(r)) return 'The reason must be one line.';
  return undefined;
}

/** The acknowledgements that count: ticked, with a good reason. */
export function validAcks(draft: AckDraft): Acknowledgement[] {
  return Object.entries(draft).filter(([, r]) => !ackReasonProblem(r)).map(([id, r]) => ({ id, reason: r.trim() }));
}

/** Gate 2 shows the scan's database age; past this many days it warns (never blocks). */
export const SCAN_DB_MAX_AGE_DAYS = 30;
export const REBUILD_SCAN_COMMAND = 'powershell -ExecutionPolicy Bypass -File scripts\\rebuild-scan-image.ps1';

/** The vulnerability database's age in whole days, or null when unknown. */
export function scanDbAgeDays(osvDbDate: string | undefined, now: Date = new Date()): number | null {
  if (!osvDbDate) return null;
  const t = Date.parse(osvDbDate);
  if (Number.isNaN(t)) return null;
  return Math.max(0, Math.floor((now.getTime() - t) / 86_400_000));
}

/** True when the database is older than the threshold: Gate 2 then shows a warning with the rebuild command. */
export function scanDbIsOld(osvDbDate: string | undefined, now: Date = new Date()): boolean {
  const age = scanDbAgeDays(osvDbDate, now);
  return age !== null && age > SCAN_DB_MAX_AGE_DAYS;
}

/** The command the person runs to take a committed run's changes (DevOps never merges). */
export const mergeCommand = (branch: string) => `git merge ${branch}`;

export type CommitChoice = 'create_repository' | 'skip';
export interface GitAnswer { choice: CommitChoice | null; name: string; email: string }

const EMAIL = /^[^\s<>@]+@[^\s<>@]+$/;

/** Why Approve must wait for the git part of Gate 2, or nothing (docs/security-review-devops.md, "The rules"). */
export function gitBlock(view: RunView, kept: string[] | undefined, a: GitAnswer): string | undefined {
  const git = view.review?.git;
  if (!git || git.error) return undefined;
  if (!git.repository && !a.choice) return 'Choose what happens to the commit first.';
  const dirty = git.dirty.filter((p) => !kept || kept.includes(p));
  if (git.repository && dirty.length) return `Commit or stash your changes to ${dirty.join(', ')} first, or leave ${dirty.length === 1 ? 'it' : 'them'} out.`;
  const committing = git.repository || a.choice === 'create_repository';
  if (committing && !git.authorSet && (!a.name.trim() || !EMAIL.test(a.email.trim()))) return 'Say who the commit is by: a name and an email.';
  return undefined;
}
