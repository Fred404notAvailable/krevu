# The sandbox (Phase 4)

The Developer and QA never touch the user's project folder or the host. They work on a
**copy of the project inside one Docker container per run**. Every write, command and test
run goes through the API's tool gate (`/internal/tool`, docs/tool-policy.md), which checks
paths with `PathGuard`, records the call in ToolAudit, and talks to Docker through
`SandboxService`. Only an approved Gate 2 brings changes back to the project.

## What Docker on this machine can and cannot do

Checked by `sandbox\check-docker.ps1` in Phase 0 (PHASE-0-RESULT.md, Step 8) and again on
2026-12-03 for this phase: Docker Desktop 29.9.3, Linux containers, cgroup v2, 28 CPUs,
8 GB for the Docker VM.

| Fact | Result | Source |
|---|---|---|
| `--network none` cuts the container off (only `lo`, no DNS, no TCP) | Works | Phase 0, check 1 |
| Memory limit (`--memory`) | Works: a process over the limit is killed (`OOMKilled`), the container lives on | Phase 0, check 4a |
| Wall-clock limit | **Docker has none.** The host must kill the command. Inside, signals work only with `--init` | Phase 0, check 4b |
| npm, NuGet, PyPI reachable with the network on | Yes | Phase 0, check 5 |
| Bind mount of a D: folder | Works, but **16 times slower** on small files (9.6 s against 0.6 s for 2,000 files) | Phase 0, check 6 |
| `docker cp` in and out | Byte-for-byte, but **refused when the root filesystem is read-only**, even into a volume ("container rootfs is marked read-only") | Phase 0, check 3; 2026-12-03 |
| A tar stream through `docker exec -i ... tar -x` into a volume | Works with a read-only root, as the non-root user, names with spaces kept | 2026-12-03 |
| Each `docker exec` process leads its own process group | Yes: the host can kill a command and all its children with `kill -KILL -<pgid>` from a second exec | 2026-12-03 |
| A running container moved from `none` to an internal network and back (`docker network disconnect/connect`) | Works; on an `--internal` network the container has no route out and no public DNS | 2026-12-03 |
| An allow-list proxy on that internal network | Works: npm, NuGet and PyPI went through, `example.com` was refused with 403 | 2026-12-03 |
| `date +%s%N` in alpine (busybox) | No nanoseconds: the runner times commands with `/proc/uptime` | 2026-12-03 |

## Copy-in, not a mount

**Decision: copy-in.** On Create, the API streams the project as a tar archive into the
container through `docker exec -i <c> tar -x -C /workspace`. It does not use `docker cp`,
because `docker cp` refuses to write into a container with a read-only root filesystem, and
the read-only root is part of the policy. Copying out (Diff, Export) reads files through
`docker exec ... cat` and listings, so it works the same way.

Why not a bind mount:
- The project folder must not change while a run is in progress. A mount would let every
  write in the container reach the user's files at once.
- A mount of D: is 16 times slower on small files, which is what `npm ci`, `pip install`
  and `dotnet restore` produce.
- A mount exposes a host path to the container; copy-in exposes nothing.

What is copied: the project's files, except `.git`, `node_modules`, `.venv`, `venv`,
`__pycache__`, `bin`, `obj`, `dist`, `build`, `.vs`, `.idea`, `coverage` and files over 4 MiB.
Symlinks are not copied (a symlink in the project could point anywhere on the host).

A second, read-only copy goes to `/baseline` (owned by root, mode 0555/0444). `Diff` compares
`/workspace` against `/baseline`, so the diff is what the run changed, even if the person
edits their project folder meanwhile.

## The policy

Every sandbox container is started with exactly this:

| Rule | How |
|---|---|
| **No network by default** | `--network none`. Every command runs offline. |
| **Network only for a named install step** | Only `deps.install` (restore packages). For that one command the API disconnects the container from `none`, connects it to the internal network `krevu-egress-<instance>`, runs the install with `HTTPS_PROXY` pointing at the egress proxy, then disconnects it and puts it back on `none`, whatever the result. |
| **Only the registries Phase 0 proved reachable** | The internal network has no route out. The only way out is the egress proxy (`sandbox/egress/proxy.py`), which allows HTTPS `CONNECT` to `registry.npmjs.org`, `api.nuget.org`, `pypi.org` and `files.pythonhosted.org` (where PyPI serves its files) on port 443, and refuses everything else with 403. Every request is logged. |
| **Memory limit** | `--memory 2g --memory-swap 2g` (a .NET build needs about 1 GB). |
| **CPU limit** | `--cpus 2`. |
| **Process limit** | `--pids-limit 512`. |
| **Wall-clock limit per command, enforced by the host** | Each command has a timeout (default 120 s; `deps.install` 300 s; `test.run` 300 s). When it passes, the API kills the command's whole process group from the host (`docker exec -u 0 <c> kill -KILL -<pgid>`) and reports `timed out`. If that fails, the container is killed. |
| **`--init`** | Always, so signals reach the command. |
| **Non-root user** | Every image has user `krevu` (uid 1000); containers run with `-u 1000:1000`. Only the API's own housekeeping (ownership, kill) runs as root through `docker exec -u 0`. |
| **Read-only root filesystem** | `--read-only`. Writable: `/workspace` and `/home/krevu` (anonymous volumes, removed with the container) and `/tmp` (`--tmpfs`, 512 MB). |
| **No privileges** | No `--privileged`, `--cap-drop ALL`, `--security-opt no-new-privileges`. |
| **No host mounts** | None at all. The workspace arrives by copy-in. |
| **No secrets** | The container's environment is set by the API from a fixed list (`HOME`, `PATH`, `CI=1`, tool settings). The model key never enters it; a test checks the container's environment. |
| **One container per run** | Named `krevu-sbx-<runId>`, labelled `krevu.sandbox=1`, `krevu.run=<runId>` and `krevu.instance=<instance>` (a hash of the API's data folder, so two APIs never touch each other's containers). |
| **Removed when the run ends or is stopped** | `Destroy` (`docker rm -f -v`) runs on finish, failure, stop, reject and Gate 2 approval after Export. On API start, every container and network of this instance is removed (orphans of a crash). |

## Images

`sandbox/images/<stack>/Dockerfile`, base images pinned by digest:

| Stack | Image | Base |
|---|---|---|
| Node (React, Vite, TypeScript) | `krevu-sandbox-node:1` | `node:24-alpine` |
| .NET 10 | `krevu-sandbox-dotnet:1` | `mcr.microsoft.com/dotnet/sdk:10.0` |
| Python 3.12 | `krevu-sandbox-python:1` | `python:3.12.13-slim-bookworm` |

Each image has `/usr/local/bin/krevu-run`, which runs one command and returns its exit code,
stdout, stderr and duration, each output capped (64 KiB by default). The API builds the images
on first use (`docker build`, no registry push).

The stack is taken from the project: `.krevu/sandbox.json` if present, else `package.json`
(Node), a `*.csproj` or `*.sln` (.NET), or `requirements.txt` / `pyproject.toml` (Python).
`.krevu/sandbox.json` can also name the project's `check`, `test` and `install` commands.

## Restarts

**Decision: rebuild.** After an API or worker restart, orphan containers are removed (the API
removes its own containers when it shuts down, and every container of its instance when it
starts). A run that was in the middle of the Developer resumes from its last completed node
(the Developer is checkpointed after every wave) with a fresh container: the API copies the
project in again, and the first node that uses the sandbox writes back every file the run saved
(path, content and task are in the checkpoint) through `fs.write`, before it goes on. The
packages are installed again (`deps.install`) the same way. A worker restart without an API
restart finds the container still there; writing the same files again changes nothing.

A run whose sandbox cannot be rebuilt (its project folder is gone, a saved file is refused) ends
as interrupted (`run.failed`, reason `interrupted`) with the reason; it is never resumed on a
half-rebuilt sandbox.

## Stop, pause and the end of a run

- **Stop** sends `stop_run` to the worker and closes the run's sandbox at once: the container
  goes, so a command running in it (a test run, an install) is killed, and the worker's tool
  call returns instead of waiting for its time limit. A closed run never gets a sandbox again,
  whatever a late tool call asks. The run ends with `run.stopped`.
- **Pause** takes effect at the worker's next check, which comes before every model call and
  every tool call, so between tasks; the sandbox stays as it is until **Continue**.
- **The end of a run** (finished, stopped, rejected, failed) removes its container. A run that
  is only interrupted keeps it until the restart's cleanup.
