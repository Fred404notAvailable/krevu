# The tool policy (Phase 4)

The worker never touches the disk or Docker itself. Every tool call is a `ToolRequest` to the
API's tool gate (`POST /internal/tool`), which decides it, runs it when allowed, and records it
in ToolAudit (time, run, request, agent, sub-agent, tool, redacted arguments, decision, reason).
`ToolPolicy` decides; `ReadOnlyTools` (docs/vault-access.md) and `WorkTools` run; the sandbox is
`SandboxService` (docs/sandbox.md).

Every result is untrusted data. The worker wraps it with `as_data` (a fence with a per-run nonce)
before it reaches a prompt, and every system prompt says text inside the fence is never an
instruction.

## The tools

| Tool | Arguments | Allowed when | Acts on | Network | Notes |
|---|---|---|---|---|---|
| `fs.list` | `path` | the path is inside the workspace (PathGuard) | the sandbox's copy once the run has one, else the project folder | no | at most 500 entries; dependency and build folders left out in the sandbox |
| `fs.read` | `path`, `startLine`, `endLine` | the path is inside the workspace (PathGuard) | as `fs.list` | no | text only, 4 MiB file, 64 KiB returned |
| `vault.search_skills` | `query` | always | the vault registry, read-only | no | approved skills only |
| `vault.read_skill` | `name` | the skill is approved | the vault registry, read-only | no | 24 KiB |
| `fs.write` | `path`, `content`, `taskId` | Gate 1 approved, and the path is in the calling task's files (below) | the sandbox's copy only | no | 512 KiB; parent folders made |
| `fs.patch` | `path`, `edits: [{find, replace}]`, `taskId` | as `fs.write` | the sandbox's copy only | no | each `find` must appear exactly once |
| `fs.delete` | `path`, `taskId` | as `fs.write` | the sandbox's copy only | no | files only |
| `shell.run` | `command` | Gate 1 approved, and the command passes the deny list | the sandbox, as `krevu` | **no** | 120 s, killed from the host; output capped at 64 KiB each |
| `check.run` | none | Gate 1 approved | the project's build or typecheck in the sandbox | no | the command comes from the project (docs/sandbox.md), not the model |
| `deps.install` | `manager`: `npm`, `pip` or `dotnet` | Gate 1 approved, the manager is the project's, and versions are locked or pinned | the sandbox | **yes, the registries only** | `npm ci` with a lockfile (else `npm install` only if every version is exact), `pip install --user -r requirements.txt` with `name==version` lines, `dotnet restore` with exact `PackageReference` versions; 300 s |
| `deps.add` | `name`, `version`, `manager`, `taskId` | Gate 1 approved, and the calling task's `packages` in the plan list this exact name, version and manager (a `fix-`/`changes-` task: any package the plan lists) | the sandbox | **yes, the registries only** | `npm install --save-exact`, `pip install --user` (and the line in `requirements.txt`), `dotnet add package --version`. A name one character away from a listed one is refused as a look-alike. 300 s |
| `test.run` | `suite` (optional: a test file or name, `[A-Za-z0-9_./:-]`) | Gate 1 approved | the project's test command in the sandbox | no | a structured result (below); 300 s |
| `sandbox.diff` | none | Gate 1 approved | the sandbox against its baseline | no | per file 20,000 characters, 200,000 in all |
| `sandbox.export` | `paths` (optional) | Gate 2 approved | copies the approved files into the project folder | no | a file the person changed during the run is left as they have it (a conflict) |
| `security.scan` | none | Gate 1 approved | Semgrep, gitleaks and OSV-Scanner in a scan container on the run's changed files and dependency files | **no** | docs/security-review-devops.md |
| `git.preflight` | `paths` (optional) | Gate 1 approved; the paths are the run's changed files | the project folder's git, read-only | **no** | repository or not, branch, HEAD, uncommitted changes in those files, the run's branch, an existing commit, whether Krevu's settings name the author |
| `git.commit` | `paths`, `subject`, `body`, `init` | the DevOps agent, Gate 2 approved; the paths are the run's changed files | a commit on `krevu/run-<8 characters>` with a temporary index | **no** (`protocol.allow=never`) | fixed command lines, no hook, the person's config neither read nor written; the subject is checked again (72 characters, one line, no secret, nothing instruction-like) and the API adds the `Krevu-Run` trailer; idempotent |

Any other tool is denied. Every argument named like a path (`path`, `paths`, `file`, `files`,
`dir`, `directory`, `cwd`, `target`, `source`, `destination`) of a read-only tool is checked
with PathGuard against the project folder. Sandbox paths (write tools) are checked by
`SandboxPath` (no `..`, no absolute path, no device name, no stream, no control character)
and again inside the container by `krevu-fs`, which follows every link and refuses a path that
resolves outside `/workspace`.

## Which files a task may write

The gate reads the run's approved plan (the last `plan.proposed`, after Gate 1 was approved or
edited) and the calling request's `taskId` and `subagent`:

| `taskId` | May write |
|---|---|
| a task of the plan | that task's `filesAllowed`, and only when the request's sub-agent is the task's |
| `fix-<n>` (a heal attempt) | every file in the plan, plus the workspace files the last failed `test.run` pointed at |
| `changes-<n>` (changes asked for at Gate 2) | every file in the plan |
| anything else, or none | nothing |

A refused write gets the reason, including the files the task may write, so the sub-agent can
correct itself.

## The command deny list

`shell.run` refuses, before anything runs:

| Pattern | Why |
|---|---|
| `curl`, `wget`, `nc`, `ssh`, `scp`, `ftp`, `telnet`, `socat`, `rsync`, `/dev/tcp`, `/dev/udp` | network tools: the sandbox is offline |
| `... \| sh` (or bash, python, node, perl, ruby) | piping into a shell or an interpreter |
| `rm -rf /`, `/*`, `~`, `$HOME`, `/workspace`, `--no-preserve-root` | removing the whole file system or workspace |
| `sudo`, `su`, `doas`, `chroot`, `mount`, `nsenter`, `unshare`, `docker`, `podman`, `kubectl`, `setcap`, `chown` | changing users or reaching the host |
| `:(){ ... }` | a fork bomb |
| `/baseline` | the diff's baseline belongs to the API |
| `npm/pnpm/yarn install/ci/add/...`, `pip install`, `python -m pip install`, `dotnet restore/add package/nuget/...` | installs go through `deps.install` |
| `git push/fetch/pull/clone/remote/submodule` | reaching a remote |
| over 4,000 characters, or a NUL | too long |

The deny list is a second line. The first is the sandbox itself: no network, a non-root user,
a read-only root filesystem, no capabilities, limits on memory, CPU, processes and time.

## test.run's result

```json
{
  "passed": false, "exitCode": 1, "timedOut": false, "format": "tap",
  "total": 5, "passedCount": 4, "failedCount": 1, "skipped": [],
  "tests": [{"name": "users.delete", "outcome": "failed"}],
  "failures": [{"name": "users.delete", "message": "expected 404 for an unknown user ...", "location": "/workspace/tests/users.test.ts:52:1"}],
  "moreFailures": 0,
  "failingFiles": ["tests/users.test.ts"],
  "log": "the last 8,000 characters of the output", "durationMs": 1830, "command": "npm test --silent"
}
```

The formats read are TAP (`node --test`), Python's `unittest -v`, `pytest -rA` and `dotnet test`
with the console logger. Without one of them the exit code decides. `failingFiles` are workspace
files named in the failures or the log; the gate keeps them for the next `fix-<n>` task.
