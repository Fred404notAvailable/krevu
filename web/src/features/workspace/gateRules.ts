import type { SecurityFinding } from '../../api/generated/contracts';
import type { RunView } from '../runs/runView';

/** Gate 2's rules for Approve, shared by the gate card and its tests. */

/** The critical findings that keep Approve disabled: open, in a kept file (or none), not acknowledged. */
export function blockingFindings(findings: SecurityFinding[] | null, kept: string[] | undefined, acked: string[]): SecurityFinding[] {
  return (findings ?? []).filter((f) => f.severity === 'critical' && (f.state ?? 'open') === 'open'
    && (!kept || !f.file || kept.includes(f.file)) && !acked.includes(f.id));
}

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
