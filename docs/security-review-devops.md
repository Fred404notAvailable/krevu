# Security, Review and DevOps (Phase 5)

The last three agents of a run. This page is the policy; the code enforces it. Facts about
the scanners were checked on 2026-12-04.

## Security

### The scanners

All of them run **inside a scan container** (`sandbox/images/scan`, base image pinned by
digest), started for the scan and removed after it, with **no network** (`--network none`), a
read-only root, the sandbox user, and the same memory, process and time limits as the run's
sandbox (docs/sandbox.md). Nothing is downloaded when a scan runs: every rule set and database
is baked into the image when it is built.

| Scanner | Version (pinned) | What it scans | Rules and data | Offline |
|---|---|---|---|---|
| **Semgrep** | `semgrep==1.188.0` (pip, in the image) | The run's changed files | Krevu's own rule set, vendored in the repository (`sandbox/scan/rules`), copied into the image. JavaScript and TypeScript, Python and C# | Yes: `--metrics=off --disable-version-check`, local rules only |
| **gitleaks** | v8.30.1 (release binary, SHA-256 checked at build) | The run's changed files | gitleaks' default rules, built into the binary | Yes: `--no-git`, no network use |
| **OSV-Scanner** | v2.7.1 (release binary, SHA-256 checked at build) | The project's dependency files: `package-lock.json`, `requirements.txt`, `packages.lock.json` | OSV databases for npm, PyPI and NuGet, downloaded **when the image is built**; their date is in the image (`/opt/osv/DB_DATE`) and in every scan's result | Yes: `--offline-vulnerabilities`, no download at scan time |

A scanner that cannot run (its database is missing, it crashed, it timed out) is reported as
**not run** in the scan result and at Gate 2, with the reason. It is never skipped silently,
and it never counts as clean.

Why Krevu's own Semgrep rules: Semgrep's community rules are under the Semgrep Rules License,
which limits how they may be used. Vendoring them is a decision for you (PHASE-5-RESULT.md);
until then Krevu ships a small rule set of its own, written for the three stacks.

### What is scanned

The files the run changed or added (the sandbox diff), plus the project's dependency files.
Deleted files are not scanned. The scanners never see the API's or the user's environment.

### Severity

The scanner decides the severity, through this table. **The model never sets or changes a
severity**: it only groups duplicates, explains each finding in plain words and suggests a fix.

| Source | Critical | High | Medium | Low |
|---|---|---|---|---|
| gitleaks (a leaked secret) | **always** | | | |
| Semgrep (Krevu's rules) | rule metadata `krevu-severity: critical` | `ERROR` | `WARNING` | `INFO` |
| OSV-Scanner | CVSS 9.0 and above | 7.0 to 8.9 | 4.0 to 6.9, or no score | below 4.0 |

### What blocks

- **Critical and high** findings go back to the Developer as a fix task: one **security round**
  each time, at most **3 rounds**, counted apart from QA heal attempts. QA runs again after each
  fix, then Security scans again.
- After round 3, the run goes on to Review and Gate 2 with the findings that are still open
  marked **unresolved**.
- **Approve is disabled while a critical finding is open and not acknowledged.** The person
  acknowledges each critical finding at Gate 2, one by one, and says why in one line of 3 to 200
  characters (Phase 6). The reason is required: the API answers 400 without one. It is recorded
  in `gate.resolved`, shown in the run's report and in the audit export. Open high findings are
  shown as unresolved but do not disable Approve.
- **The vulnerability database's age** is shown at Gate 2. Past 30 days Gate 2 warns, with the
  command that rebuilds the scan image (`scripts
ebuild-scan-image.ps1`); the warning never
  blocks, and nothing rebuilds the image on a schedule.
- Medium and low findings are shown; they never block.
- Every finding has a state: `open`, `fixed` (gone in a later scan) or `acknowledged`.

### Leaked secrets

A gitleaks finding is always critical. **Its value is never shown, logged, stored or put in a
prompt**: gitleaks runs with `--redact`, and Krevu keeps only the file, the line and the rule. The
model sees the rule's name and where the secret is, never the secret.

## Review

The Review agent runs after Security. Thinking mode is on for this agent only.

- **Input:** the plan (each task's `acceptance[]`), the diff, the QA result, the Security
  findings, and the selected skills trimmed to a budget. All of it is fenced as data.
- **Output** (validated JSON): for every acceptance check, a status (`met`, `not_met`, `unclear`)
  with the file and line that show it; review comments (file, line, severity, text); and a
  verdict, `approve` or `changes_requested`.
- **Citations are checked against the real diff.** A check marked `met` must cite a file the
  run changed and a line inside the diff's changed lines of that file. A comment that cites a
  file and line must cite them too. An answer that cites something that is not there is
  rejected, and the exact problem is fed back. At most 2 retries; then the run fails with
  `agent-failed`.
- **The verdict** is Krevu's, whatever the model says (since the first real run, 2026-12-06):
  `changes_requested` when a check is `not_met` or a comment is a `blocker` or `major`, and
  `approve` otherwise. An `unclear` check (often one about a file the run did not change, which
  the diff cannot show) and `minor` comments or `nit`s never start a review round on their own:
  no Developer change could settle them. They are shown at Gate 2 for the person to judge, and
  the summary says that Krevu, not the reviewer, decided to approve.
- `changes_requested` goes to the Developer once, as a **review round**; then QA, Security and
  Review run again. At most **2 review rounds**; after that Gate 2 shows the open comments.
- The model's verdict never changes a scanner's severity, and nothing in the files or the diff
  can change the verdict rules above.

## The loops and their limits

Four counters, separate from one another, all shown at Gate 2:

| Counter | Limit | What a round is |
|---|---|---|
| QA heal attempts | `maxHealAttempts` (5) | a fix after failing tests |
| Security rounds | 3 | a fix for critical or high findings |
| Review rounds | 2 | a fix for the Review agent's requested changes |
| Requested changes (Gate 2) | 3 | a fix for the person's comment at Gate 2 |

And one overall cap: **12 Developer rounds per run** (every wave of the plan, every fix of any
kind). When it is reached the run hands back to the person, with the full history of rounds.
It is `maxDeveloperRounds` in the run's settings. A route into another round goes to the
`roundcap` node instead, which emits `rounds.exhausted` (the four counters, the cap and the
history) and waits: the person can roll back or stop. Retry with a hint is refused there.
Gate 2's `review.opened` carries the same `counters`.

## DevOps and the commit

After Gate 2 is approved and Export has copied the approved files into the project folder,
DevOps commits them. Its only model call writes the commit message's subject.

### How git is run

- Only through the API's `git.*` tools (`git.preflight`, `git.commit`); the worker never runs
  git. The tools run fixed command lines, never a command the model or the worker wrote.
- The host's git, with: `core.hooksPath` pointing at an empty folder (no hook runs),
  `GIT_CONFIG_GLOBAL` and `GIT_CONFIG_SYSTEM` pointing at an empty file and
  `GIT_CONFIG_NOSYSTEM=1` (neither config is read or written), `GIT_TERMINAL_PROMPT=0`,
  `protocol.allow=never` (no transport, so no network), `commit.gpgsign=false`.
- Never push, fetch, pull, merge, rebase, reset, stash, force, delete a branch, or touch any
  branch other than the run's own.

### The rules

- **Not a git repository:** Krevu does not create one silently. Gate 2 asks: **Create a
  repository here**, or **Skip the commit**. Skipping ends the run as completed without a
  commit, and says so; the files stay in the project. Creating runs `git init -b main` and then
  commits as below.
- **A repository, with uncommitted changes in a file to be exported:** refused before Export,
  at Gate 2: the gate names the files, and Approve stays disabled until they are committed or
  stashed by the person (or left out of the export).
- **A repository, clean for those files:** Krevu builds the commit with git's plumbing and a
  temporary index (it never switches branches and never touches the person's index):
  the files' new contents become a tree on top of the current `HEAD`, committed as a new branch
  **`krevu/run-<8 characters of the run ID>`** (created only if it does not exist). Then the
  exported files in the working tree go back to `HEAD`, so the person's branch and working tree
  are exactly as before the run; the change is on the run's branch. The result says which branch
  holds the commit and how to merge it: `git merge krevu/run-<id>`.
- **A repository Krevu just created** has no `HEAD` yet: the commit is the repository's first,
  on `krevu/run-<id>`, and that branch is checked out, so the files stay where they are.
- **The author** is the name and email set once in Krevu's settings, never git's global config.
  Without them, Gate 2 asks for them before the first commit.
- **Idempotent:** the branch name comes from the run ID, and the commit carries a
  `Krevu-Run: <run ID>` trailer. If the run's commit already exists (a restart, a second call),
  DevOps reports it and makes no second commit.
- **If Export succeeded but the commit failed,** the run ends `completed_with_errors`: the files
  stay in the project, and the message says what happened and what to do.
- `commit.created` carries the branch, the short hash and the files.

### Your working tree after the commit

Krevu keeps the run's changes on its own branch and leaves your work alone. After the commit,
the run's changes live only on `krevu/run-<id>`: your current branch, your index and your
working tree are exactly as they were before the run, so nothing shows up as uncommitted and
nothing you were working on is touched. Krevu never merges. When you want the changes, run this
yourself in the project folder, on the branch you want them in:

```
git merge krevu/run-<id>
```

The finished card shows this command with the run's real branch name. (A repository Krevu
created for the run is the exception: its first commit is on the run's branch, which is checked
out, so there is nothing to merge.)

### The commit message

- **Subject:** written by the model from the plan's summary and the diff (fenced as data), then
  checked: one line, at most 72 characters, no secret-like text, nothing instruction-like
  (requests to ignore rules, run commands, URLs, code fences, the data fence). A rejected subject
  is regenerated once with the reason; if it is rejected again, Krevu uses a plain one built from
  the plan's summary.
- **Body:** built by Krevu, not the model: the plan's summary, the files, each agent's verdict
  (QA, Security, Review, the person), and the trailer `Krevu-Run: <run ID>`.
