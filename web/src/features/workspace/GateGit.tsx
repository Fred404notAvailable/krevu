import type { RunView } from '../runs/runView';
import type { GitAnswer } from './gateRules';

/** What Gate 2 says about the commit: where it goes, and what Krevu needs from the person first. */
export function GateGit({ view, kept, answer, onChange }: { view: RunView; kept: string[] | undefined; answer: GitAnswer; onChange: (a: GitAnswer) => void }) {
  const git = view.review?.git;
  if (!git) return null;
  const dirty = git.dirty.filter((p) => !kept || kept.includes(p));
  const committing = git.repository || answer.choice === 'create_repository';
  return (
    <section aria-label="Commit" className="mt-2 text-[12px]" data-testid="gate-git">
      {git.error && <p className="m-0 text-caution">Krevu could not ask git about the project: {git.error}</p>}
      {git.repository && (
        <p className="m-0 text-mute">
          The commit goes on a new branch, <span className="font-mono text-bone">{git.runBranch}</span>{git.branch ? <>; your branch <span className="font-mono">{git.branch}</span> stays as it is</> : null}.
        </p>
      )}
      {!git.repository && !git.error && (
        <fieldset className="m-0 border-0 p-0">
          <legend className="text-bone">This folder is not a git repository.</legend>
          <label className="mt-1 flex items-center gap-1.5">
            <input type="radio" name="commit-choice" checked={answer.choice === 'create_repository'} onChange={() => onChange({ ...answer, choice: 'create_repository' })} />
            Create a repository here and commit
          </label>
          <label className="flex items-center gap-1.5">
            <input type="radio" name="commit-choice" checked={answer.choice === 'skip'} onChange={() => onChange({ ...answer, choice: 'skip' })} />
            Skip the commit (the files still go into the project)
          </label>
        </fieldset>
      )}
      {git.repository && dirty.length > 0 && (
        <p className="m-0 mt-1 text-fail" role="note" data-testid="dirty-files">
          You have uncommitted changes in {dirty.join(', ')}. Commit or stash them, or leave {dirty.length === 1 ? 'that file' : 'those files'} out.
        </p>
      )}
      {committing && !git.authorSet && (
        <div className="mt-1 flex flex-wrap gap-2" data-testid="git-author">
          <label className="flex flex-col">Commit author
            <input value={answer.name} onChange={(e) => onChange({ ...answer, name: e.target.value })} placeholder="Your name" autoComplete="name"
              className="mt-0.5 rounded-[8px] bg-graphite px-2 py-1 text-bone placeholder:text-mute" />
          </label>
          <label className="flex flex-col">Email
            <input value={answer.email} onChange={(e) => onChange({ ...answer, email: e.target.value })} placeholder="you@example.com" type="email" autoComplete="email"
              className="mt-0.5 rounded-[8px] bg-graphite px-2 py-1 text-bone placeholder:text-mute" />
          </label>
        </div>
      )}
    </section>
  );
}
