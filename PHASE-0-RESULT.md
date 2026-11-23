# Phase 0 result

Run on 2026-11-23 on Windows 11 with PowerShell. The old folders
(`D:\UPS_project`, `D:\UPS_workspace\devcrew-login`) were only read and
copied, never changed.

**Phase 0 is done.** Every old test passes in `D:\krevu`, `scripts\test-all.ps1`
is green, git holds no secrets or large data files, and the Docker and model
checks are written up. The model smoke test has not been run; that is yours,
see the end.

## Steps

| # | Step | Result | Commit |
|---|---|---|---|
| 1 | Look at both old folders | Done | (findings below) |
| 2 | Toolchain check | Done; 3 gaps, nothing installed | — |
| 3 | Create the repo `D:\krevu` | Done | `74fae6e` |
| 4 | Fix the workspace / forbidden-root contradiction | Done | `4d03721` |
| 5 | Rename DevCrew to Krevu in text only | Done | `2cb1e3a` |
| 6 | `scripts\test-all.ps1` | Done, green | `3568d19` |
| 7 | Model notes and smoke script (DeepSeek V4.1 Flash) | Done; script not run, as asked | `9d157ab` |
| 8 | Docker check | Done; all required checks pass | `834db4d` |

## Step 1: the old folders

| Question | Answer |
|---|---|
| Does the web app build? | Yes (`tsc -b && vite build`). Lint (oxlint) is clean. |
| Web tests | Vitest **71 passed** (6 files). Playwright **23 passed**. |
| Vault tests (93 expected) | **93 passed** (pytest, Python 3.13.13). |
| `registry.db` | 219,598,848 bytes (209 MiB) at `DevCrew-Vault\registry.db`. Ignored by git: yes (`.gitignore` line 2). |
| `DevCrew-Vault.zip` | 88,115,785 bytes (84 MiB). Ignored: yes (`*.zip`). |
| `.staging` | About 1.5 GB of cloned upstream repos. Ignored: yes (`.staging/`). |
| `DevCrew-Vault` folder | About 537 MB in 27,001 files, including `registry.db`. Committed in the old repo apart from `registry.db`. |

## Step 2: toolchain

| Tool | Wanted | Found | Status | Install command (not run) |
|---|---|---|---|---|
| .NET SDK | 10 | 10.0.401, 10.0.403 (also 11.0.100) | OK | — |
| Python | 3.12 | **3.13.13 only** | Missing 3.12 | `winget install -e --id Python.Python.3.12` |
| Node | current LTS | **v24.16.0** (Krypton, LTS) | One LTS behind: v26 "Lithium" is the newest LTS (nodejs.org, checked today) | `winget install -e --id OpenJS.NodeJS.LTS` |
| npm | — | 11.13.0 | OK | — |
| git | — | 2.54.0.windows.1 | OK | — |
| ripgrep | — | 14.1.1, **but not on the Windows PATH** (only inside Git Bash) | Missing for PowerShell and scripts | `winget install -e --id BurntSushi.ripgrep.MSVC` |
| Docker Desktop | running | Installed (engine 29.9.3, Linux containers, cgroup v2), **not running** at the check | Started it for step 8 (launching it, not installing) | — |

Everything passes on Python 3.13 and Node 24 today, so none of these blocks Phase 0.

## Step 3: the new layout

```
D:\krevu\            web/  api/  worker/  contracts/  sandbox/  vault-tools/  docs/  scripts/
D:\krevu-vault\      the vault data (copy of D:\UPS_project\DevCrew-Vault), outside the repo
D:\krevu-projects\   the workspace root (new, empty apart from .git)
```

- Not copied into the repo: `registry.db`, `DevCrew-Vault.zip`, `.staging`, `node_modules`, build output, virtual environments. `.gitignore` excludes them and `.env*`, `*.key`, `*.pem`, run data, logs and Docker volumes. Git pack: 10.7 MB; largest file `docs/vault/reports/validation-report.json` (1.2 MB).
- **The vault data folder** is a config value, `vault.data_dir` in `vault-tools/devcrew.config.yaml` (default `D:/krevu-vault`, override `KREVU_VAULT_DIR`), documented in `docs/layout.md`. Every hard-coded `DevCrew-Vault/...` path in the tools and tests now goes through `vault_dir()`; generated reports go to `docs/vault/reports` through `reports_dir_for()`. Without these the old tests read `DevCrew-Vault/registry.db` from the current folder and could not pass in the new layout.
- I copied the vault data to `D:\krevu-vault` rather than pointing at `D:\UPS_project\DevCrew-Vault`, because some tests write into the vault (MCP configs) and the old folders had to stay untouched.

## Step 4: workspace and forbidden roots

- Workspace root: `D:/krevu-projects` (`mcp.workspace_root`, default in code too), never inside the repo.
- Forbidden roots: `D:/krevu`, `D:/krevu-vault`, `D:/UPS_project`, `D:/UPS_workspace`. The loader always adds the repo and the vault data folder, even if the config drops them.
- The approvals and master MCP reports now show the configured workspace as the filesystem server's `args`; the old text named `d:\UPS_project`. The two stored reports in `docs/vault/reports/` were corrected and marked as corrected.
- Found and fixed on the way: `validate_workspace` created the folder *before* checking it (a rejected path inside the repo would have been created), and both checks compared paths case-sensitively, so `d:/KREVU/web` passed for a forbidden `D:/krevu`.
- New tests (`vault-tools/tests/test_workspace_safety.py`, 8): a generated report or MCP config never names a forbidden root as a server argument (it failed on the old report text before the fix), and a workspace equal to, inside or containing a forbidden root is rejected.
- `D:\krevu-projects` is a git repo (`git init`): the git MCP server refuses a workspace without `.git`, and one old test checks it. See decisions.

## Step 5: rename

Text only: 45 files, 92 lines (titles, headings, docs, report text, comments,
help text, log messages). `docs/rename-references.md` lists every path and
identifier that still says DevCrew, with what it is tied to;
`python scripts\rename_scan.py` regenerates it. The two that matter most:

- `registry.db` stores 4,189 skill paths as `DevCrew-Vault\skills\...` (relative to the old project root), so the vault folder cannot be renamed without a data migration.
- `BAM-DevCrew` is a real third-party MCP server in the registry. It must never be renamed.

The web app's own rule and checks that "DevCrew" must not appear were left as they are.

## Step 6: test counts, before and after

| Suite | Old folders | `D:\krevu` |
|---|---:|---:|
| Vault (pytest) | 93 passed | **101 passed** (the same 93 + 8 new workspace-safety tests) |
| Web typecheck | pass | pass |
| Web lint (oxlint) | pass | pass |
| Vitest | 71 passed | **71 passed** |
| Playwright | 23 passed | **23 passed** |

`powershell -ExecutionPolicy Bypass -File scripts\test-all.ps1` ran green in
180 s (Playwright 172 s). A forced failure at the lint step stopped the run,
printed `FAILED at step: Web lint` and exited 1 without running Vitest or
Playwright.

## Step 7: model

`docs/model.md`, from DeepSeek's API docs (eight pages, each cited):

- Model ID **`deepseek-flash`** (confirmed), version `DeepSeek-V4.1-Flash-1017`; base URL `https://api.deepseek.com`.
- 1M context, 384K max output. Thinking mode on by default.
- Per 1M tokens, peak / off-peak: input cache hit $0.006 / $0.003, cache miss $0.30 / $0.15, output $1.20 / $0.60.
- Tool calls in the OpenAI `tools` format; JSON mode `response_format: {"type": "json_object"}`; images up to 32 MiB inline, 600 per request, at most 1,024 tokens each.
- **PDF: yes, but only via the Files API** (upload, parse, reference by `file_id`; $0.225 per 1,000 pages).
- Marked unconfirmed: whether `reasoning_tokens` sit inside `completion_tokens`; the holiday calendar for off-peak; the Chat Completions block shape for a document.

`scripts/model-smoke.py` (standard library only) makes a text call, a
tool-call call and a 64×64 image call, and prints the model ID returned, the
tokens and the estimated cost. Without the key it stops and sends nothing
(checked).

## Step 8: Docker results

`sandbox\check-docker.ps1`, run on Docker Desktop 29.9.3 (Linux, cgroup v2):

| Check | Result |
|---|---|
| 1. `--network none` | PASS. Only `lo`; HTTPS blocked, DNS fails, raw TCP to 1.1.1.1:443 fails. |
| 2. Mount a folder on D: | PASS. The container read the host's file, the host read the container's file, a 256 KB binary has the same SHA-256 both sides. |
| 3. `docker cp` in and back | PASS. 4 files (1 MB binary, nested folders, a name with a space), SHA-256 identical. |
| 4a. Memory 256 MB | PASS. The cgroup limit is 268,435,456 bytes; a process holding 600 MB was killed (SIGKILL, `OOMKilled: true`). Only that process dies; the container's shell carries on. |
| 4b. Time 10 s | PASS. Docker has no wall-clock limit of its own; the host killed a 600 s job after 10.5 s. Inside the container, `timeout 10` works only with `--init`: without it the job runs as PID 1, ignores SIGTERM and ran the full 600 s (seen in the first run). |
| 5. Registries, network on | npm (`registry.npmjs.org`) 200, NuGet (`api.nuget.org`) 200, PyPI (`pypi.org`) 200, each in under 1 s. |
| 6. 2,000 small files | D: mount **9.6 s**, container disk **0.6 s**: the mount is **16 times slower**. |

**What this means for Phase 4 (mount or copy):** both work and are safe.
Mounting costs a lot on small files, which is exactly what `npm install`,
`pip install` and `dotnet restore` produce. Copying in with `docker cp`, or
mounting only the source and keeping dependencies and build output in a
Docker volume, avoids that. Your call; see decisions.

## Needs your decision

1. **Mount or copy in Phase 4.** I recommend copying the project in (or mounting the source with `node_modules`, `.venv`, `bin/obj` in named volumes), because of the 16 times slowdown on mounted small files.
2. **Time limits in the sandbox:** enforce them from the host (proven), and always start containers with `--init` so signals inside work.
3. **Network in the sandbox:** npm, NuGet and PyPI are reachable when the network is on. Phase 4 needs a policy: network off by default, on only for the install step, or an allow-list proxy.
4. **Python 3.12:** install it, or make 3.13 the target (everything passes on 3.13).
5. **Node:** move from 24 to 26 (the newest LTS) now or later.
6. **ripgrep** on the Windows PATH (install command above), if scripts outside Git Bash should use it.
7. **Workspace root as a git repo:** `D:\krevu-projects` has `.git` so the git MCP server can start. In Phase 4 each project may want its own repo instead; then the git server should point at a project, not the root.
8. **Vault data location:** `D:\krevu-vault` (a 540 MB copy). When Phase 0 is accepted, decide when to retire `D:\UPS_project` and `D:\UPS_workspace`. They are still listed as forbidden roots.
9. **Renames still to do** (`docs/rename-references.md`), starting with a migration of the 4,189 `DevCrew-Vault\...` paths in `registry.db`.
10. No MCP server, licence or catalog entry was approved or changed. The open approvals in `docs/vault/reports/MCP-APPROVALS-NEEDED.md` are still yours.

## Commands for you

Set the key for this PowerShell window only (it is not saved anywhere):

```powershell
$env:KREVU_DEEPSEEK_API_KEY = "<your DeepSeek key>"
```

Or keep it for your user account (stored as a user environment variable, not in any file):

```powershell
[Environment]::SetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY", "<your DeepSeek key>", "User")
```

Run the smoke test (about $0.001; add `--thinking` to try thinking mode):

```powershell
cd D:\krevu
python scripts\model-smoke.py
```

Run every test, and the Docker check (Docker Desktop running):

```powershell
powershell -ExecutionPolicy Bypass -File D:\krevu\scripts\test-all.ps1
powershell -ExecutionPolicy Bypass -File D:\krevu\sandbox\check-docker.ps1
```

Housekeeping: `D:\krevu-test-all.log` is a log from my first `test-all` run. My
tool was not allowed to delete files at the drive root, so please delete it yourself.
