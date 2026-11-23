# Repo layout

```
D:\krevu\            this repo (code, specs, tests). Never a workspace.
  web/               the React web app (was D:\UPS_workspace\devcrew-login)
  api/               C# ASP.NET Core backend (empty)
  worker/            Python LangGraph crew (empty)
  contracts/         event and message schemas shared by web, api and worker (empty)
  sandbox/           Dockerfiles, test runners, check-docker.ps1
  vault-tools/       the vault's Python tooling and its tests (was D:\UPS_project)
  docs/              this folder
  scripts/           test-all.ps1, model-smoke.py

D:\krevu-vault\      the vault data folder (outside the repo, never in git)
D:\krevu-projects\   the workspace root: the user's projects that agents build in
```

## The vault data folder

The vault's data (`catalog.yaml`, `registry.db`, `skills/`, `_quarantine/`,
`mcp/`, `mcp-registry/`, `map/` ...) is about 540 MB in 27,000 files, so it
stays out of the repo.

- Config value: `vault.data_dir` in `vault-tools/devcrew.config.yaml`. Default `D:/krevu-vault`.
- Override: the environment variable `KREVU_VAULT_DIR` (only takes effect when the config sets `data_dir`, so temporary test projects never reach the real vault).
- The other `vault.*` paths in the config (`skills_dir`, `quarantine_dir`, `staging_dir`, `db_path`) are relative to `data_dir`.
- In code, always go through `vault_dir()` in `vault-tools/tools/config.py` (or `config["_vault_dir"]` after `load_config()`); never write `DevCrew-Vault/...` by hand.
- Generated reports go to `reports_dir` from the same config file (`../docs/vault/reports`), through `reports_dir_for()`.

Phase 0 copied `D:\UPS_project\DevCrew-Vault` to `D:\krevu-vault` (the old
folder stays untouched until Phase 0 is verified). `registry.db` (210 MB),
`DevCrew-Vault.zip` (85 MB) and `.staging` (1.5 GB of cloned upstream repos)
were not copied into the repo; `.staging` was not copied at all (it is
rebuilt by `sync_skills.py` and its path, `vault.staging_dir`, now sits under
the vault data folder).

## Workspace root and forbidden roots

See "Workspace and forbidden roots" below (Step 4 of Phase 0).
