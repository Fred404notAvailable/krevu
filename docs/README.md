# Krevu Documentation

- [architecture.md](architecture.md): End-to-end system architecture, LangGraph pipeline, single-agent stack specialization, multi-user RBAC, guardrails, sandboxing, concurrency queue, and API endpoints.
- [devsecops-jenkins-trivy.md](devsecops-jenkins-trivy.md): Jenkins CI/CD 7-stage pipeline (`Jenkinsfile`), Build #8 report, Trivy image/filesystem/IaC scan results, and Prometheus/Grafana alerts.
- [agents.md](agents.md): Agent roles, wave execution, heal/security/review loops, and hand-back rules.
- [model.md](model.md): Model configuration (`scripted`, `groq`, and `deepseek`).
- [sandbox.md](sandbox.md) & [tool-policy.md](tool-policy.md): Container isolation, stack auto-detection, and tool/path policy.
- [user-guide.md](user-guide.md): First run, templates, console showcase, approval gates, costs, IDE, and Crew Builder.
- [operator-guide.md](operator-guide.md): Data directory, environment profiles, logs, backups/restore, retention, and upgrading.
- [security-review-final.md](security-review-final.md) & [security-review-devops.md](security-review-devops.md): Trust boundaries, security controls, and self-scan results.
- [contracts.md](contracts.md) & [tracing.md](tracing.md): Shared JSON Schema contracts and run diagnostics/tracing.
- [decisions.md](decisions.md) & [licences.md](licences.md): Architecture decision records and third-party licences.
- [layout.md](layout.md): Repository structure, vault data paths, and forbidden workspace roots.
- [../deploy/ec2/README.md](../deploy/ec2/README.md): AWS EC2 setup, instance sizing, security groups, and Kubernetes deployment.
- `vault/`: Vault tooling specs (`mcp_loader_spec.md`, `mcp_servers.md`), prompts, and past reports.
- `../web/docs/` & `../web/CLAUDE.md`: Frontend UI architecture, design tokens, and reference specs.
