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
public sealed class ToolPolicy(IPathGuard paths, ReadOnlyTools tools, WorkTools work)
{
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
        }
        if (ReadOnly.Contains(tool) || Legacy.Contains(tool)) return (ToolDecision.Allowed, "A read-only tool on files inside the workspace.");
        return (ToolDecision.Denied, $"{tool} is not a Krevu tool. The tools are: {string.Join(", ", ReadOnly.Concat(WorkTools.Names))}.");
    }

    /// <summary>Decide any request: the read-only rules, then the write and run rules for the run.</summary>
    public (ToolDecision Decision, string Reason) Decide(ToolRequest req, string workspace, RunWork? run)
    {
        if (!WorkTools.Names.Contains(req.Tool)) return Decide(req.Tool, req.Arguments, workspace);
        // Write and run tools name sandbox paths (relative, checked by SandboxPath and inside the container).
        return WorkTools.Decide(req.Tool, req.Arguments, run!, req.Subagent is { } s ? Wire.Enum(s) : null);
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

    /// <summary>Decide, run (when allowed), audit, and answer one request.</summary>
    public async Task<ToolResponse> HandleAsync(ToolRequest req, string workspace, KrevuDb db, TimeProvider time, CancellationToken ct)
    {
        var run = WorkTools.Names.Contains(req.Tool) ? await RunWork.LoadAsync(db, req.RunId, workspace, ct) : null;
        var (decision, reason) = Decide(req, workspace, run);
        var now = Clock.Now(time);
        db.ToolAudit.Add(new ToolAuditRow
        {
            At = now, RunId = req.RunId, RequestId = req.RequestId, Agent = Wire.Enum(req.Agent), Subagent = req.Subagent is { } s ? Wire.Enum(s) : null,
            Tool = req.Tool, ArgumentsJson = Redactor.Json(req.Arguments.ToJsonString()),
            Decision = decision switch { ToolDecision.Allowed => "allowed", ToolDecision.Denied => "denied", _ => "needs_approval" },
            Reason = Redactor.Text(reason),
        });
        ToolResponse answer;
        switch (decision)
        {
            case ToolDecision.Allowed:
                var outcome = run is not null
                    ? await work.RunAsync(req.Tool, req.Arguments, run, db, ct)
                    : await work.ReadAsync(req.Tool, req.Arguments, req.RunId, ct) ?? Run(req.Tool, req.Arguments, workspace);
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
