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
/// Decides every tool request and audits it. Phase 2 never runs a tool:
/// read-only tools on paths inside the workspace are allowed (and answered
/// "not executed"), anything that touches a path outside is denied, and
/// everything else needs approval.
/// </summary>
public sealed class ToolPolicy(IPathGuard paths)
{
    public static readonly HashSet<string> ReadOnlyTools = new(StringComparer.Ordinal) { "read_file", "list_files", "search" };

    /// <summary>Argument names that hold paths.</summary>
    private static readonly string[] PathArgs = ["path", "paths", "file", "files", "dir", "directory", "cwd", "target", "source", "destination"];

    public (ToolDecision Decision, string Reason) Decide(string tool, JsonObject arguments, string workspace)
    {
        foreach (var path in PathsIn(arguments))
        {
            var check = paths.Check(workspace, path);
            if (!check.Inside) return (ToolDecision.Denied, $"{path}: {check.Reason}");
        }
        return ReadOnlyTools.Contains(tool)
            ? (ToolDecision.Allowed, "A read-only tool on files inside the workspace.")
            : (ToolDecision.NeedsApproval, $"{tool} can change things; you decide.");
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

    /// <summary>Decide, audit, and answer one request. A needs-approval answer opens a tool gate.</summary>
    public async Task<ToolResponse> HandleAsync(ToolRequest req, string workspace, KrevuDb db, TimeProvider time, CancellationToken ct)
    {
        var (decision, reason) = Decide(req.Tool, req.Arguments, workspace);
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
                answer = new ToolResult
                {
                    ContractVersion = Contract.Version, RequestId = req.RequestId, RunId = req.RunId,
                    Result = new JsonObject { ["executed"] = false, ["note"] = "Allowed. Tools are not run in Phase 2." },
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

/// <summary>Step 3's path check: canonical full path, compared case-insensitively. Step 4 replaces it.</summary>
public sealed class SimplePathGuard : IPathGuard
{
    public PathCheck Check(string workspace, string path)
    {
        var root = Path.GetFullPath(workspace).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(root, path));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || full.Equals(root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            ? new PathCheck(true, "inside the workspace", full)
            : new PathCheck(false, "outside the workspace");
    }
}
