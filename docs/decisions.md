# Architecture & product decisions

Recorded defaults chosen for open product/architecture questions (editable by the user at any time):

1. **Login / Authentication (Part D scope):**
   - Optional **local passcode**, off by default for a single local user. The API still binds exclusively to `127.0.0.1`.
   - Full multi-user accounts and external identity providers are **out of scope** for Krevu's local single-operator design (would require user management, RBAC, TLS termination, and multi-tenant data partitioning).

2. **Terminal access:**
   - Only inside a run's isolated `--network none` sandbox container; never a shell on the host machine.

3. **IDE language servers priority (Part B):**
   - C# and TypeScript first, then Python, sourced from Open VSX only with pinned non-Microsoft permissive packages.

4. **Skill swaps and pending MCP servers:**
   - **Listed, not applied:** The 20 `selected` (pending) MCP servers in the vault registry and candidate skill swaps remain human-approval decisions and are never auto-approved.

5. **Embedded IDE transport (Part A spike):**
   - Use `coder/code-server` (`v4.146.0`, MIT) over `gitpod-io/openvscode-server` (`v1.109.5`, last released 2026-02-20) behind `IdeProxy` tunneling HTTP + WebSockets through `docker exec -i krevu-ide-bridge` into the `--network none` container so zero host ports are exposed.
