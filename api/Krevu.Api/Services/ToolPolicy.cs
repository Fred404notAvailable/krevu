using Microsoft.EntityFrameworkCore;
using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Api.Logging;
using Krevu.Contracts;

namespace Krevu.Api.Services;

/// <summary>Whether a path may be touched by a run in a workspace.</summary>
public interface IPathGuard
{
    PathCheck Check(string workspace, string path);
}

public readonly record struct PathCheck(bool Inside, string Reason, string? FullPath = null);

public enum ToolDecision { Allowed, Denied, NeedsApproval }

/// <summary>
/// Decides every tool request, runs the allowed ones and audits all of them (docs/tool-policy.md).
/// Read-only tools: fs.list and fs.read inside the workspace (through PathGuard; the sandbox's copy
/// once the run has one), vault.search_skills and vault.read_skill. Write and run tools (WorkTools):
/// fs.write, fs.patch and fs.delete for the calling task's files only, shell.run, check.run,
/// deps.install and test.run, all in the run's sandbox, never on the project folder or the host.
/// Anything else is denied, whatever a model or a file asks for.
/// </summary>
public sealed class ToolPolicy(IPathGuard paths, ReadOnlyTools tools, WorkTools work, GitTools? git = null, Sandbox.SandboxService? sandbox = null,
    Mcp.McpHost? mcp = null, Mcp.RunFiles? files = null, ApprovalRuleService? approvalRules = null, HookService? hooks = null,
    CrewProfileService? crew = null)
{
    /// <summary>Phase 7: the one MCP tool (docs/mcp-host.md). Its server, tool and arguments are inside it.</summary>
    public const string McpCall = "mcp.call";

    /// <summary>
    /// mcp.call: only after Gate 1, only with a sandbox (the server runs beside it), then McpGatePolicy: the registry
    /// gate, Krevu's tool list, the agent's policy and every argument. The port is the project's dev server's.
    /// </summary>
    public (ToolDecision Decision, string Reason, Mcp.McpGatePolicy.Checked? Call) DecideMcp(ToolRequest req, RunWork? run)
    {
        if (mcp is null || files is null || sandbox is null) return (ToolDecision.Denied, "MCP is not set up in this API.", null);
        if (run is null) return (ToolDecision.Denied, "The run is not known.", null);
        if (!run.PlanApproved) return (ToolDecision.Denied, "MCP tools are not used before you approve the plan at Gate 1.", null);
        if (sandbox.SpecOf(req.RunId) is not { } spec) return (ToolDecision.Denied, "The run has no sandbox, so there is nothing to look at.", null);
        return Mcp.McpGatePolicy.Decide(mcp, req.Arguments, Wire.Enum(req.Agent), spec.Port ?? Sandbox.SandboxSpec.DefaultPort);
    }

    /// <summary>The tools Phase 3 runs.</summary>
    public static readonly HashSet<string> ReadOnly = new(StringComparer.Ordinal) { "fs.list", "fs.read", "vault.search_skills", "vault.read_skill" };

    /// <summary>The Phase 2 scripted worker's names: allowed but not run (KREVU_WORKER_ENGINE=fake).</summary>
    public static readonly HashSet<string> Legacy = new(StringComparer.Ordinal) { "read_file", "list_files", "search" };

    /// <summary>Argument names that hold paths.</summary>
    private static readonly string[] PathArgs = ["path", "paths", "file", "files", "dir", "directory", "cwd", "target", "source", "destination"];

    public (ToolDecision Decision, string Reason) Decide(string tool, JsonObject arguments, string workspace)
    {
        foreach (var path in PathsIn(arguments))
        {
            var check = paths.Check(workspace, path);
            if (!check.Inside) return (ToolDecision.Denied, $"{path}: {check.Reason}");
            if (tool == "fs.read" && MentionService.IsSecretPath(path))
                return (ToolDecision.Denied, $"{path}: reading secret-like files is not allowed");
        }
        if (ReadOnly.Contains(tool) || Legacy.Contains(tool)) return (ToolDecision.Allowed, "A read-only tool on files inside the workspace.");
        return (ToolDecision.Denied, $"{tool} is not a Krevu tool. The tools are: {string.Join(", ", ReadOnly.Concat(WorkTools.Names).Concat(GitTools.Names).Append(McpCall))}.");
    }

    /// <summary>Decide any request: the read-only rules, then the write and run rules for the run.</summary>
    public (ToolDecision Decision, string Reason) Decide(ToolRequest req, string workspace, RunWork? run)
    {
        if (GitTools.Names.Contains(req.Tool)) return DecideGit(req.Tool, run!, Wire.Enum(req.Agent));
        if (!WorkTools.Names.Contains(req.Tool)) return Decide(req.Tool, req.Arguments, workspace);
        // Write and run tools name sandbox paths (relative, checked by SandboxPath and inside the container).
        return WorkTools.Decide(req.Tool, req.Arguments, run!, req.Subagent is { } s ? Wire.Enum(s) : null);
    }

    /// <summary>git.preflight reads the project's git state once the plan is approved; git.commit, only DevOps after Gate 2.</summary>
    public static (ToolDecision Decision, string Reason) DecideGit(string tool, RunWork run, string agent)
    {
        if (!run.PlanApproved) return (ToolDecision.Denied, "git is not used before you approve the plan at Gate 1");
        if (tool == "git.preflight") return (ToolDecision.Allowed, "Reads the project folder's git state (no change to it).");
        if (agent != "devops") return (ToolDecision.Denied, "only the DevOps agent commits");
        return run.ReviewApproved
            ? (ToolDecision.Allowed, "You approved the changes at Gate 2: the exported files are committed on the run's own branch.")
            : (ToolDecision.Denied, "nothing is committed before you approve the changes at Gate 2");
    }

    /// <summary>Run git.preflight or git.commit. The paths are the run's changed files only, whatever the caller names.</summary>
    public async Task<ToolOutcome> RunGitAsync(string tool, JsonObject args, RunWork run, KrevuDb db, CancellationToken ct)
    {
        string? Str(string name) => args[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (git is null || sandbox is null) return ToolOutcome.Error("failed", "git is not set up in this API.");
        try
        {
            var changed = sandbox.Exists(run.RunId)
                ? (await sandbox.DiffAsync(run.RunId, ct)).Select(d => d.Path).ToHashSet(StringComparer.Ordinal)
                : [];
            var asked = args["paths"] is JsonArray a ? a.Select(p => p is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").ToList() : [.. changed];
            if (asked.FirstOrDefault(p => !changed.Contains(p)) is { } other)
                return ToolOutcome.Error("denied", $"{other} is not a file this run changed: only the run's changes are committed.");
            var row = await db.Settings.AsNoTracking().FirstOrDefaultAsync(r => r.Key == "settings", ct);
            var author = row is null ? null : KrevuJson.Read<Settings>(row.Json).GitAuthor;
            if (tool == "git.preflight")
            {
                var pre = await git.PreflightAsync(run.ProjectFolder, run.RunId, asked, ct);
                var json = pre.ToJson();
                json["authorSet"] = author is not null;
                return ToolOutcome.Ok(json);
            }
            if (author is null) return ToolOutcome.Error("denied", "Krevu's settings do not name the commit's author: set it at Gate 2 or in Settings.");
            var r = await git.CommitAsync(run.ProjectFolder, run.RunId, asked, Str("subject") ?? "", Str("body") ?? "", (author.Name, author.Email),
                args["init"] is JsonValue iv && iv.TryGetValue<bool>(out var init) && init, ct);
            return ToolOutcome.Ok(new JsonObject
            {
                ["sha"] = r.Sha, ["branch"] = r.Branch, ["created"] = r.Created, ["initialized"] = r.Initialized, ["checkedOut"] = r.CheckedOut,
                ["merge"] = r.CheckedOut ? null : $"git merge {r.Branch}",
            });
        }
        catch (GitException e)
        {
            return ToolOutcome.Error(e.Code, e.Message);
        }
        catch (Sandbox.SandboxException e)
        {
            return ToolOutcome.Error(e.Code, e.Message);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return ToolOutcome.Error("failed", $"git could not run: {e.Message}");
        }
    }

    private static IEnumerable<string> PathsIn(JsonObject args)
    {
        foreach (var name in PathArgs)
            switch (args[name])
            {
                case JsonValue v when v.TryGetValue<string>(out var s): yield return s; break;
                case JsonArray a:
                    foreach (var item in a)
                        if (item is JsonValue iv && iv.TryGetValue<string>(out var s2)) yield return s2;
                    break;
            }
    }

    /// <summary>Run an allowed tool. Never throws for a bad argument or an unreadable file: those are tool errors.</summary>
    public ToolOutcome Run(string tool, JsonObject args, string workspace)
    {
        string? Str(string name) => args[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        int? Int(string name) => args[name] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
        try
        {
            switch (tool)
            {
                case "fs.list":
                case "fs.read":
                    var shown = Str("path") ?? (tool == "fs.list" ? "." : null);
                    if (shown is null) return ToolOutcome.Error("invalid_arguments", "fs.read needs a path.");
                    var check = paths.Check(workspace, shown);
                    if (!check.Inside || check.FullPath is null) return ToolOutcome.Error("denied", $"{shown}: {check.Reason}");
                    return tool == "fs.list" ? ReadOnlyTools.FsList(check.FullPath, shown) : ReadOnlyTools.FsRead(check.FullPath, shown, Int("startLine"), Int("endLine"));
                case "vault.search_skills":
                    return Str("query") is { } q ? tools.SearchSkills(q) : ToolOutcome.Error("invalid_arguments", "vault.search_skills needs a query.");
                case "vault.read_skill":
                    return Str("name") is { } n ? tools.ReadSkill(n) : ToolOutcome.Error("invalid_arguments", "vault.read_skill needs a name.");
                default:
                    return ToolOutcome.Ok(new JsonObject { ["executed"] = false, ["note"] = "Allowed; the scripted worker's tools are not run." });
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            return ToolOutcome.Error("failed", $"{tool} could not be completed ({e.GetType().Name}).");
        }
    }

    /// <summary>Runs an allowed mcp.call: the host calls the server; the result is capped and its images stored as run files.</summary>
    private async Task<ToolOutcome> RunMcpAsync(string runId, Mcp.McpGatePolicy.Checked call, ToolAuditRow audit, CancellationToken ct)
    {
        var port = sandbox!.SpecOf(runId)?.Port ?? Sandbox.SandboxSpec.DefaultPort;
        try
        {
            var raw = await mcp!.CallAsync(runId, call.Spec.Key, call.Tool.Name, call.Arguments, port, ct);
            var (result, summary) = await Mcp.McpGatePolicy.StoreAsync(runId, raw, files!, ct);
            audit.ResultSummary = Redactor.Text(summary);
            return ToolOutcome.Ok(result);
        }
        catch (Mcp.McpHostException e)
        {
            audit.ResultSummary = Redactor.Text("failed; " + e.Message);
            return ToolOutcome.Error(e.Message.Contains("did not answer", StringComparison.Ordinal) ? "timeout" : "failed", e.Message);
        }
        catch (Sandbox.SandboxException e)
        {
            audit.ResultSummary = Redactor.Text("failed; " + e.Message);
            return ToolOutcome.Error("failed", e.Message);
        }
    }

    /// <summary>Decide, run (when allowed), audit, and answer one request.</summary>
    public async Task<ToolResponse> HandleAsync(ToolRequest req, string workspace, KrevuDb db, TimeProvider time, CancellationToken ct)
    {
        var run = WorkTools.Names.Contains(req.Tool) || GitTools.Names.Contains(req.Tool) || req.Tool == McpCall ? await RunWork.LoadAsync(db, req.RunId, workspace, ct) : null;
        Mcp.McpGatePolicy.Checked? mcpCall = null;
        ToolDecision decision;
        string reason;
        if (crew is not null && !crew.IsToolAllowedForRun(req.RunId, Wire.Enum(req.Agent), req.Tool))
        {
            decision = ToolDecision.Denied;
            reason = $"{req.Tool} was removed from agent '{Wire.Enum(req.Agent)}' by the active crew profile.";
        }
        else if (req.Tool == McpCall) (decision, reason, mcpCall) = DecideMcp(req, run);
        else (decision, reason) = Decide(req, workspace, run);
        string? appliedRuleId = null;

        // If Settings "Approve each file write" is on, allowed writes pause for approval unless a project rule matches.
        if (decision == ToolDecision.Allowed && WorkTools.Writes.Contains(req.Tool))
        {
            var settingsRow = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == "settings", ct);
            if (settingsRow is not null && KrevuJson.Read<Settings>(settingsRow.Json).Approvals.GateBeforeWrite)
            {
                decision = ToolDecision.NeedsApproval;
                reason = $"{req.Tool} requires approval before writing when GateBeforeWrite is enabled.";
            }
        }

        // Security invariant: approval rules ONLY apply when the base decision is NeedsApproval (never override Denied).
        if (decision == ToolDecision.NeedsApproval && approvalRules is not null)
        {
            var projectId = await db.Runs.AsNoTracking().Where(r => r.Id == req.RunId).Select(r => r.ProjectId).FirstOrDefaultAsync(ct);
            if (projectId is not null && await approvalRules.MatchAsync(projectId, req.Tool, req.Arguments, ct) is { } matched)
            {
                decision = ToolDecision.Allowed;
                appliedRuleId = matched.Id;
                reason = $"{reason} Auto-approved by rule {matched.Id}.";
            }
        }

        var now = Clock.Now(time);
        var audit = new ToolAuditRow
        {
            At = now, RunId = req.RunId, RequestId = req.RequestId, Agent = Wire.Enum(req.Agent), Subagent = req.Subagent is { } s ? Wire.Enum(s) : null,
            Tool = req.Tool, ArgumentsJson = Redactor.Json(req.Arguments.ToJsonString()),
            Decision = decision switch { ToolDecision.Allowed => "allowed", ToolDecision.Denied => "denied", _ => "needs_approval" },
            Reason = Redactor.Text(reason),
            RuleId = appliedRuleId,
        };
        db.ToolAudit.Add(audit);
        ToolResponse answer;
        switch (decision)
        {
            case ToolDecision.Allowed:
                if (hooks is not null) await hooks.RunPhaseAsync(sandbox, req.RunId, "pre", req.Tool, ct);
                var outcome = mcpCall is not null
                    ? await RunMcpAsync(req.RunId, mcpCall, audit, ct)
                    : run is not null && GitTools.Names.Contains(req.Tool)
                    ? await RunGitAsync(req.Tool, req.Arguments, run, db, ct)
                    : run is not null
                    ? await work.RunAsync(req.Tool, req.Arguments, run, db, ct)
                    : await work.ReadAsync(req.Tool, req.Arguments, req.RunId, ct) ?? Run(req.Tool, req.Arguments, workspace);
                if (hooks is not null) await hooks.RunPhaseAsync(sandbox, req.RunId, "post", req.Tool, ct);
                // Content the worker gets back never carries a secret's value (SecretMask).
                if (outcome.Result is { } r0) SecretMask.Json(r0);
                answer = outcome.Result is { } result
                    ? new ToolResult { ContractVersion = Contract.Version, RequestId = req.RequestId, RunId = req.RunId, Result = result }
                    : new ToolError
                    {
                        ContractVersion = Contract.Version, RequestId = req.RequestId, RunId = req.RunId,
                        Code = Wire.ParseEnum<ToolErrorCode>(outcome.Code!), Message = SecretMask.Text(outcome.Message!),
                    };
                break;
            case ToolDecision.Denied:
                answer = new ToolError { ContractVersion = Contract.Version, RequestId = req.RequestId, RunId = req.RunId, Code = ToolErrorCode.Denied, Message = reason };
                break;
            default:
                var gateId = Wire.NewId("gate");
                db.Gates.Add(new GateRow { Id = gateId, RunId = req.RunId, Kind = "tool", OpenedAt = now, RequestId = req.RequestId });
                answer = new ToolNeedsApproval { ContractVersion = Contract.Version, RequestId = req.RequestId, RunId = req.RunId, GateId = gateId, Reason = reason };
                break;
        }
        await db.SaveChangesAsync(ct);
        return answer;
    }
}
