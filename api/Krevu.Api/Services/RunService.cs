using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Api.Worker;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

public sealed class RunService(KrevuDb db, EventHub hub, IWorkerCommands worker, WorkerLink link, SettingsStore settings,
    ChatService chats, ProjectService projects, KrevuOptions options, TimeProvider time, ILogger<RunService> log, Sandbox.SandboxService sandbox, GitTools git,
    ProjectNotesService? projectNotes = null, MentionService? mentions = null, AttachmentService? attachments = null,
    ApprovalLearningService? learning = null, CrewProfileService? crew = null, RunQueueService? queue = null)
{
    public static RunSummary ToContract(RunRow r) => new()
    {
        Id = r.Id, ChatId = r.ChatId, ProjectId = r.ProjectId, Prompt = r.Prompt, Phase = Wire.ParseEnum<RunPhase>(r.Phase),
        Paused = r.Paused, StartedAt = r.StartedAt, FinishedAt = r.FinishedAt, Cost = r.Cost, Eval = r.Eval ? true : null,
    };

    /// <summary>
    /// Why an evaluation run may not start here (docs/eval-plan.md, "The eval flag"), or null. Only an API started
    /// with KREVU_EVAL=1 on an evaluation data folder takes one, and only for a project inside that folder.
    /// </summary>
    public string? EvalRefusal(string projectFolder)
    {
        if (!options.Eval) return "Evaluation runs need an API started with KREVU_EVAL=1.";
        if (!options.EvalDataDir) return "Evaluation runs need an evaluation data folder (under <data>\\eval\\); this is a normal data folder.";
        var data = Path.GetFullPath(options.DataDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var folder = Path.GetFullPath(projectFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!folder.StartsWith(data, StringComparison.OrdinalIgnoreCase))
            return "An evaluation run works only on a temporary project inside the evaluation data folder.";
        return null;
    }

    public async Task<List<RunSummary>> ListAsync(CancellationToken ct = default) =>
        (await db.Runs.AsNoTracking().OrderBy(r => r.StartedAt).ToListAsync(ct)).Select(ToContract).ToList();

    public async Task<RunRow?> FindAsync(string id, CancellationToken ct = default) => await db.Runs.FindAsync([id], ct);

    /// <summary>Start a run: the API writes run.started (seq 1), then sends start_run to the worker.</summary>
    public async Task<(StartRunResult? Result, IResult? Problem)> StartAsync(StartRunRequest req, CancellationToken ct = default)
    {
        if (await chats.FindAsync(req.ChatId, ct) is not { } chat) return (null, Wire.NotFound($"chat {req.ChatId}"));
        if (await projects.FindAsync(chat.ProjectId, ct) is not { } project) return (null, Wire.NotFound($"project {chat.ProjectId}"));
        if (req.Eval == true && EvalRefusal(project.Folder) is { } refusal) return (null, Wire.Error(403, ApiErrorError.Forbidden, refusal));
        List<MentionRef> mentionRefs = [];
        if (req.Mentions is { Count: > 0 } && mentions is not null)
        {
            var (resolved, mentionProblem) = mentions.Resolve(project.Folder, req.Mentions);
            if (resolved is null) return (null, Wire.Error(403, ApiErrorError.Forbidden, mentionProblem ?? "Mention refused."));
            mentionRefs = resolved;
        }
        if (!Directory.Exists(project.Folder)) return (Blocked(StartBlock.FolderMissing), null);
        if (link.State != WorkerState.Running && !worker.AlwaysReady) return (Blocked(StartBlock.Offline), null);
        // The graph engine's Developer and QA work in Docker (docs/sandbox.md); the Phase 2 script does not.
        if (options.WorkerEngine == "graph" && !worker.AlwaysReady && !await sandbox.AvailableAsync(ct)) return (Blocked(StartBlock.Docker), null);
        // The real model needs a stored key; the scripted model needs none.
        if (options.IsRealModel && await settings.ModelKeyForAsync(options.Model.Provider, ct) is null)
            return (Blocked(StartBlock.NoKey), null);

        var s = await settings.GetAsync(ct);
        var mentionsArray = mentionRefs.Count > 0 ? JsonNode.Parse(KrevuJson.Write(mentionRefs))!.AsArray() : null;
        var runId = Wire.NewId("run");
        List<Attachment> attached = [];
        if (req.Attachments is { Count: > 0 } && attachments is not null)
        {
            var (attList, attProblem) = await attachments.AttachAndExtractAsync(runId, chat.Id, req.Attachments, ct);
            if (attList is null) return (null, Wire.Error(400, ApiErrorError.InvalidBody, attProblem ?? "Invalid attachment."));
            attached = attList;
        }

        var run = new RunRow
        {
            Id = runId, ChatId = chat.Id, ProjectId = project.Id, Prompt = req.Prompt, Phase = "planning",
            StartedAt = Clock.Now(time), CostCap = s.CostCap, Eval = req.Eval == true,
            MentionsJson = mentionsArray?.ToJsonString(),
        };
        db.Runs.Add(run);
        await db.SaveChangesAsync(ct);
        await chats.TouchAsync(chat, ct);
        var startedPayload = new JsonObject { ["chatId"] = chat.Id, ["projectId"] = project.Id, ["prompt"] = req.Prompt };
        if (projectNotes?.Summary(project.Folder) is { } notesSummary)
            startedPayload["projectNotes"] = JsonNode.Parse(KrevuJson.Write(notesSummary));
        if (mentionsArray is not null)
            startedPayload["mentions"] = mentionsArray.DeepClone();
        await hub.AppendAsync(hub.Make("run.started", run.Id, startedPayload), ct);
        foreach (var att in attached)
            await hub.AppendAsync(hub.Make("attachment.added", run.Id, new JsonObject { ["attachment"] = JsonNode.Parse(KrevuJson.Write(att)) }), ct);

        var attachedArray = attached.Count > 0 ? JsonNode.Parse(KrevuJson.Write(attached))!.AsArray() : new JsonArray();
        var runSettings = new JsonObject { ["costCap"] = s.CostCap };
        if (req.TestFirst == true) runSettings["testFirst"] = true;
        if (req.SecondOpinion == true) runSettings["secondOpinion"] = true;
        if (req.GenerateDocs == true) runSettings["generateDocs"] = true;
        if (s.LearnFromApprovals == true && learning is not null && await learning.BuildHintsAsync(ct) is { } hints)
            runSettings["approvalHints"] = hints;
        var activeProfile = crew?.Current();
        if (crew is not null && activeProfile is not null)
        {
            await crew.RecordRunProfileAsync(run.Id, activeProfile.Id, ct);
            if (!activeProfile.BuiltIn)
                runSettings["crewProfile"] = JsonNode.Parse(KrevuJson.Write(crew.ToContractOverride(activeProfile)));
        }
        var cmdObj = new JsonObject
        {
            ["contractVersion"] = Contract.Version, ["type"] = "start_run", ["runId"] = run.Id, ["prompt"] = req.Prompt,
            ["attachments"] = attachedArray, ["project"] = new JsonObject { ["projectId"] = project.Id },
            ["settings"] = runSettings,
        };
        if (mentionsArray is not null)
            cmdObj["mentions"] = mentionsArray.DeepClone();
        var command = KrevuJson.Read<WorkerCommand>(cmdObj.ToJsonString());
        if (options.MaxConcurrentRuns > 0 && queue is not null)
        {
            var queuedIds = queue.QueuedRunIds;
            var activeCount = (await RunQueueService.CountActiveAsync(db, options.MaxConcurrentRuns, queuedIds, ct)) - 1; // exclude this newly saved row
            if (activeCount >= options.MaxConcurrentRuns)
            {
                queue.Enqueue(run.Id, command);
                await hub.AppendAsync(hub.Make("agent.progress", run.Id, new JsonObject
                {
                    ["agent"] = "prompt_optimizer",
                    ["message"] = $"Queued: waiting for an active run slot ({activeCount}/{options.MaxConcurrentRuns} active).",
                }), ct);
                return (new StartRunResult { Ok = true, RunId = run.Id }, null);
            }
        }
        if (!await worker.SendAsync(command, ct))
            await FailAsync(run.Id, "interrupted", "Could not reach the worker. Start the run again.", ct);
        return (new StartRunResult { Ok = true, RunId = run.Id }, null);
    }

    private static StartRunResult Blocked(StartBlock reason) => new() { Ok = false, Reason = reason };

    /// <summary>The Architect's path rule (agents/architect.py path_problems): relative, forward slashes, no "..".</summary>
    public static List<string> EditedPlanProblems(Plan plan) =>
        [.. plan.Tasks.SelectMany(t => t.FilesAllowed
            .Where(p => p.Length == 0 || p.Contains('\\') || p.StartsWith('/') || (p.Length > 1 && p[1] == ':') || p.Split('/').Contains(".."))
            .Select(p => $"task '{t.Id}': file '{p}' must be a relative path with forward slashes and no '..'."))];

    /// <summary>Answer an open gate: recorded at once (a second answer is refused), then sent to the worker.</summary>
    public async Task<IResult> ResolveGateAsync(string runId, string gateId, ResolveGateRequest req, CancellationToken ct = default)
    {
        if (await FindAsync(runId, ct) is null) return Wire.NotFound($"run {runId}");
        var gate = await db.Gates.FindAsync([gateId], ct);
        if (gate is null || gate.RunId != runId) return Wire.NotFound($"gate {gateId} in run {runId}");
        if (gate.ResolvedAt is not null || gate.Decision is not null) return Wire.Error(409, ApiErrorError.Conflict, "This gate is already answered.");
        // An edited plan passed the schema and the plan rules when it was read; its files must also stay in the project.
        if (req.EditedPlan is { } edited && EditedPlanProblems(edited) is { Count: > 0 } problems)
            return Wire.Error(400, ApiErrorError.InvalidBody, "Your edited plan was refused: " + string.Join(" ", problems), problems);
        // Each acknowledgement carries a reason: one line, 3 to 200 characters (docs/security-review-devops.md).
        if (AcknowledgementProblems(req.Acknowledged) is { Count: > 0 } ackProblems)
            return Wire.Error(400, ApiErrorError.InvalidBody, string.Join(" ", ackProblems), ackProblems);
        JsonArray? cleanLineComments = null;
        if (req.LineComments is { Count: > 0 } lc && gate.Kind == "review")
        {
            cleanLineComments = new JsonArray();
            foreach (var item in lc)
            {
                var (pathNorm, pathErr) = Sandbox.SandboxPath.Normalize(item.Path);
                if (pathErr is not null || string.IsNullOrEmpty(pathNorm))
                    return Wire.Error(400, ApiErrorError.InvalidBody, $"Invalid diff comment path '{item.Path}': {pathErr ?? "empty"}");
                var body = SecretMask.Text((item.Body ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim());
                if (string.IsNullOrEmpty(body)) continue;
                if (body.Length > 500) body = body[..500];
                cleanLineComments.Add(new JsonObject { ["path"] = pathNorm, ["line"] = Math.Max(1, item.Line), ["body"] = body });
            }
        }
        // Approve at Gate 2 needs each open critical finding in an exported file acknowledged (docs/security-review-devops.md).
        if (gate.Kind == "review" && req.Decision == GateDecision.Approve
            && await UnacknowledgedAsync(runId, req.ApprovedPaths, req.Acknowledged?.Select(a => a.Id).ToList(), ct) is { Count: > 0 } open)
            return Wire.Error(409, ApiErrorError.Conflict,
                "Acknowledge each critical security finding before you approve, or leave its file out: " + string.Join("; ", open) + ".", open);
        if (gate.Kind == "review" && req.Decision == GateDecision.Approve && await CommitProblemAsync(runId, req, ct) is { } commitProblem)
            return Wire.Error(409, ApiErrorError.Conflict, commitProblem);
        if (gate.Kind == "review" && req.GitAuthor is { } author)
            await settings.PatchAsync(new SettingsPatch { GitAuthor = author }, ct);
        gate.Decision = Wire.Enum(req.Decision);
        gate.Comment = req.Comment;
        await db.SaveChangesAsync(ct);

        var cmd = new JsonObject
        {
            ["contractVersion"] = Contract.Version, ["type"] = "resume_run", ["runId"] = runId, ["gateId"] = gateId, ["decision"] = Wire.Enum(req.Decision),
        };
        if (req.EditedPlan is not null) cmd["editedPlan"] = JsonNode.Parse(KrevuJson.Write(req.EditedPlan));
        if (req.Comment is not null) cmd["comment"] = req.Comment;
        if (cleanLineComments is { Count: > 0 }) cmd["lineComments"] = cleanLineComments;
        if (req.ApprovedPaths is { } keep && gate.Kind == "review") cmd["approvedPaths"] = new JsonArray([.. keep.Select(p => (JsonNode)p)]);
        if (req.Acknowledged is { Count: > 0 } ack && gate.Kind == "review")
            cmd["acknowledged"] = new JsonArray([.. ack.Select(a => (JsonNode)new JsonObject { ["id"] = a.Id, ["reason"] = a.Reason.Trim() })]);
        if (req.Commit is { } commit && gate.Kind == "review") cmd["commit"] = Wire.Enum(commit);
        if (await worker.SendAsync(KrevuJson.Read<WorkerCommand>(cmd.ToJsonString()), ct))
        {
            if (learning is not null && (await settings.GetAsync(ct)).LearnFromApprovals == true)
            {
                var evs = await db.Events.AsNoTracking().Where(e => e.RunId == runId && e.Type == "skills.selected").Select(e => e.Json).FirstOrDefaultAsync(ct);
                var skillNames = new List<string>();
                if (evs is not null && JsonNode.Parse(evs)?["payload"]?["skills"] is JsonArray arr)
                    foreach (var item in arr)
                        if (item?["name"]?.GetValue<string>() is { } n) skillNames.Add(n);
                await learning.RecordAsync(gate.Kind, Wire.Enum(req.Decision), skillNames, ct);
            }
            return Results.NoContent();
        }

        gate.Decision = null;
        gate.Comment = null;
        await db.SaveChangesAsync(ct);
        return Wire.Error(503, ApiErrorError.Internal, "The worker is not reachable. Try again in a moment.");
    }

    /// <summary>
    /// Gate 2's git rules (docs/security-review-devops.md): a project that is not a repository needs the person's
    /// choice; files to export with uncommitted changes are refused before Export; the commit needs an author.
    /// </summary>
    public async Task<string?> CommitProblemAsync(string runId, ResolveGateRequest req, CancellationToken ct)
    {
        if (await FindAsync(runId, ct) is not { } run || await db.Projects.FindAsync([run.ProjectId], ct) is not { } project) return null;
        var opened = await db.Events.Where(e => e.RunId == runId && e.Type == "review.opened").OrderByDescending(e => e.Seq).Select(e => e.Json).FirstOrDefaultAsync(ct);
        // Only a gate that showed git's state asks these questions (the Phase 2 script's gate does not).
        if (opened is null || JsonNode.Parse(opened)?["payload"] is not JsonObject p || p["git"] is not JsonObject) return null;
        var files = req.ApprovedPaths?.ToList() ?? (p["files"] as JsonArray ?? []).Select(f => (string?)f ?? "").Where(f => f.Length > 0).ToList();
        if (files.Count == 0) return null;
        GitPreflight pre;
        try { pre = await git.PreflightAsync(project.Folder, runId, files, ct); }
        catch (GitException) { return null; }                       // the commit says what went wrong
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { return null; }
        if (!pre.Repository && req.Commit is null)
            return "The project folder is not a git repository. Choose Create a repository here, or Skip the commit.";
        if (pre.Repository && pre.Dirty.Count > 0)
            return "These files have changes you have not committed, and the run would overwrite them: " + string.Join(", ", pre.Dirty)
                + ". Commit or stash them first, or leave them out.";
        if ((pre.Repository || req.Commit == ResolveGateRequestCommit.CreateRepository) && req.GitAuthor is null && (await settings.GetAsync(ct)).GitAuthor is null)
            return "Say who the commit is by (a name and an email) before you approve.";
        return null;
    }

    /// <summary>The acknowledgement rule: each names a finding once and says why in one line of 3 to 200 characters.</summary>
    public static List<string> AcknowledgementProblems(IReadOnlyList<Acknowledgement>? acknowledged)
    {
        List<string> problems = [];
        if (acknowledged is null) return problems;
        foreach (var a in acknowledged)
        {
            var reason = (a.Reason ?? "").Trim();
            if (string.IsNullOrWhiteSpace(a.Id)) problems.Add("Each acknowledgement names a finding.");
            else if (reason.Length == 0) problems.Add($"Say why you accept finding {a.Id}.");
            else if (reason.Length < 3) problems.Add($"The reason for finding {a.Id} is too short: use at least 3 characters.");
            else if (reason.Length > 200) problems.Add($"The reason for finding {a.Id} is too long: use at most 200 characters.");
            else if (reason.Contains('\n') || reason.Contains('\r')) problems.Add($"The reason for finding {a.Id} must be one line.");
        }
        if (acknowledged.GroupBy(a => a.Id).Any(g => g.Count() > 1)) problems.Add("Each finding is acknowledged once.");
        return problems;
    }

    /// <summary>The run's latest scan: critical findings still open, in a file that is exported, and not acknowledged now.</summary>
    public async Task<List<string>> UnacknowledgedAsync(string runId, IReadOnlyList<string>? exported, IReadOnlyList<string>? acknowledged, CancellationToken ct)
    {
        var json = await db.Events.Where(e => e.RunId == runId && e.Type == "security.findings").OrderByDescending(e => e.Seq)
            .Select(e => e.Json).FirstOrDefaultAsync(ct);
        if (json is null || JsonNode.Parse(json)?["payload"]?["findings"] is not JsonArray findings) return [];
        var ack = acknowledged?.ToHashSet(StringComparer.Ordinal) ?? [];
        return [.. findings.OfType<JsonObject>()
            .Where(f => (string?)f["severity"] == "critical" && ((string?)f["state"] ?? "open") == "open")
            .Where(f => exported is null || f["file"] is null || exported.Contains((string?)f["file"]))
            .Where(f => !ack.Contains((string?)f["id"] ?? ""))
            .Select(f => $"{f["id"]}: {f["title"]} ({f["file"]}{(f["line"] is { } l ? ":" + l : "")})")];
    }

    public async Task<IResult> StopAsync(string runId, CancellationToken ct = default)
    {
        if (await FindAsync(runId, ct) is not { } run) return Wire.NotFound($"run {runId}");
        if (RunState.Finished.Contains(run.Phase)) return Wire.Error(409, ApiErrorError.Conflict, "The run has already ended.");
        if (queue is not null && queue.Remove(runId))
        {
            await sandbox.CloseAsync(runId, ct);
            await hub.AppendAsync(hub.Make("run.stopped", runId, new JsonObject { ["reason"] = "user", ["detail"] = "You stopped the queued run." }), ct);
            return Results.NoContent();
        }
        var cmd = KrevuJson.Read<WorkerCommand>(new JsonObject { ["contractVersion"] = Contract.Version, ["type"] = "stop_run", ["runId"] = runId }.ToJsonString());
        var sent = await worker.SendAsync(cmd, ct);
        // The sandbox goes now: a command running in it (tests, an install) is killed, and the worker's
        // tool call returns at once instead of after its time limit.
        await sandbox.CloseAsync(runId, ct);
        if (!sent)
        {
            // No worker to stop it: the API ends the run itself, as the worker would have.
            await hub.AppendAsync(hub.Make("run.stopped", runId, new JsonObject { ["reason"] = "user", ["detail"] = "You stopped the run." }), ct);
        }
        return Results.NoContent();
    }

    private Task FailAsync(string runId, string reason, string message, CancellationToken ct) =>
        hub.AppendAsync(hub.Make("run.failed", runId, new JsonObject { ["reason"] = reason, ["message"] = message }), ct);

    /// <summary>
    /// After an API restart or a worker crash. A run in the middle of a step becomes interrupted
    /// (it keeps its events) and is marked to be recovered: when the worker is ready, it continues
    /// from its last completed step. A run waiting at a gate or a hand-back is left as it is.
    /// </summary>
    public async Task<int> InterruptActiveAsync(string message, CancellationToken ct = default)
    {
        var active = await db.Runs.AsNoTracking()
            .Where(r => !RunState.Finished.Contains(r.Phase) && !RunState.Waiting.Contains(r.Phase)).Select(r => r.Id).ToListAsync(ct);
        foreach (var id in active)
        {
            await FailAsync(id, "interrupted", message, ct);
            if (await db.Runs.FindAsync([id], ct) is { } row) row.RecoverPending = true;
        }
        await db.SaveChangesAsync(ct);
        if (active.Count > 0) log.LogWarning("Marked {Count} runs interrupted; they resume when the worker is ready", active.Count);
        return active.Count;
    }

    /// <summary>
    /// The worker is ready (a new launch): runs waiting at a gate are loaded from their checkpoints,
    /// and runs interrupted by the restart continue. Returns how many were sent.
    /// </summary>
    public async Task<int> RecoverAfterRestartAsync(CancellationToken ct = default)
    {
        var runs = await db.Runs.Where(r => r.RecoverPending || RunState.Waiting.Contains(r.Phase)).ToListAsync(ct);
        var sent = 0;
        foreach (var r in runs)
        {
            if (await SendAsync("recover_run", r.Id, null, ct)) { r.RecoverPending = false; sent++; }
        }
        await db.SaveChangesAsync(ct);
        if (sent > 0) log.LogInformation("Asked the worker to recover {Count} runs", sent);
        return sent;
    }

    /// <summary>POST /api/runs/{id}/recover: resume an interrupted run from its checkpoint.</summary>
    public async Task<IResult> RecoverAsync(string runId, CancellationToken ct = default)
    {
        if (await FindAsync(runId, ct) is not { } run) return Wire.NotFound($"run {runId}");
        if (run.Phase != "interrupted") return Wire.Error(409, ApiErrorError.Conflict, "Only an interrupted run can be resumed this way.");
        return await SendAsync("recover_run", runId, null, ct) ? Results.Accepted() : Unreachable();
    }

    /// <summary>POST /api/runs/{id}/pause and /continue: the worker pauses before the next step.</summary>
    public async Task<IResult> PauseAsync(string runId, bool pause, CancellationToken ct = default)
    {
        if (await FindAsync(runId, ct) is not { } run) return Wire.NotFound($"run {runId}");
        if (RunState.Finished.Contains(run.Phase)) return Wire.Error(409, ApiErrorError.Conflict, "The run has already ended.");
        return await SendAsync(pause ? "pause_run" : "continue_run", runId, null, ct) ? Results.Accepted() : Unreachable();
    }

    /// <summary>POST /api/runs/{id}/cap: raise the cost cap. A run stopped at its cap continues.</summary>
    public async Task<IResult> RaiseCapAsync(string runId, double by, CancellationToken ct = default)
    {
        if (await FindAsync(runId, ct) is not { } run) return Wire.NotFound($"run {runId}");
        var stoppedAtCap = run.Phase == "failed" && run.ResumePhase is not null;
        if (RunState.Finished.Contains(run.Phase) && !stoppedAtCap)
            return Wire.Error(409, ApiErrorError.Conflict, "The run has ended; its cap can no longer change.");
        var cap = Math.Round(run.CostCap + by, 2);
        if (!await SendAsync("raise_cap", runId, new JsonObject { ["costCap"] = cap }, ct)) return Unreachable();
        run.CostCap = cap;
        await db.SaveChangesAsync(ct);
        return Results.Accepted();
    }

    /// <summary>POST /api/runs/{id}/heal/stop: no more fix attempts; the run hands back after the attempt in progress.</summary>
    public async Task<IResult> StopHealingAsync(string runId, CancellationToken ct = default)
    {
        if (await FindAsync(runId, ct) is not { } run) return Wire.NotFound($"run {runId}");
        if (run.Phase is not ("testing" or "healing")) return Wire.Error(409, ApiErrorError.Conflict, "The run is not healing.");
        return await SendAsync("stop_healing", runId, null, ct) ? Results.Accepted() : Unreachable();
    }

    /// <summary>POST /api/runs/{id}/heal/retry: after a hand-back, one more fix attempt with the person's hint.</summary>
    public async Task<IResult> RetryWithHintAsync(string runId, string hint, CancellationToken ct = default)
    {
        if (await FindAsync(runId, ct) is not { } run) return Wire.NotFound($"run {runId}");
        if (run.Phase != "handback") return Wire.Error(409, ApiErrorError.Conflict, "Retry with a hint works after the run hands back.");
        if (string.IsNullOrWhiteSpace(hint)) return Wire.Error(400, ApiErrorError.InvalidBody, "Write a hint first.");
        return await SendAsync("retry_with_hint", runId, new JsonObject { ["hint"] = hint.Trim() }, ct) ? Results.Accepted() : Unreachable();
    }

    /// <summary>POST /api/runs/{id}/undo: creates a new undo run recording a non-force revert commit on its own branch.</summary>
    public async Task<IResult> UndoAsync(string runId, CancellationToken ct = default)
    {
        if (await FindAsync(runId, ct) is not { } original) return Wire.NotFound($"run {runId}");
        if (original.Phase != "done")
            return Wire.Error(409, ApiErrorError.Conflict, "Only a finished run can be undone.");
        if (await projects.FindAsync(original.ProjectId, ct) is not { } project)
            return Wire.NotFound($"project {original.ProjectId}");

        var s = await settings.GetAsync(ct);
        var author = s.GitAuthor is { } ga ? (ga.Name, ga.Email) : ("Krevu Undo", "krevu@localhost");
        var undoId = Wire.NewId("run");
        GitCommitResult reverted;
        try
        {
            reverted = await git.RevertRunBranchAsync(project.Folder, runId, undoId, author, ct);
        }
        catch (GitException e)
        {
            var code = e.Code == "not_found" || e.Code == "conflict" ? 409 : 400;
            return Wire.Error(code, code == 409 ? ApiErrorError.Conflict : ApiErrorError.InvalidBody, e.Message);
        }

        var now = Clock.Now(time);
        var undoRun = new RunRow
        {
            Id = undoId,
            ChatId = original.ChatId,
            ProjectId = original.ProjectId,
            Prompt = $"Undo run {runId}",
            Phase = "done",
            StartedAt = now,
            FinishedAt = now,
            CostCap = s.CostCap,
        };
        db.Runs.Add(undoRun);
        await db.SaveChangesAsync(ct);
        await hub.AppendAsync(hub.Make("run.started", undoId, new JsonObject { ["chatId"] = original.ChatId, ["projectId"] = original.ProjectId, ["prompt"] = undoRun.Prompt }), ct);
        await hub.AppendAsync(hub.Make("run.finished", undoId, new JsonObject
        {
            ["outcome"] = "completed",
            ["detail"] = $"Created revert commit {reverted.Sha[..Math.Min(12, reverted.Sha.Length)]} on branch {reverted.Branch} (non-force revert of {runId}).",
            ["stats"] = new JsonObject
            {
                ["filesChanged"] = 0,
                ["testsPassing"] = 0,
                ["testsTotal"] = 0,
                ["cost"] = 0,
                ["durationMs"] = 0,
            },
        }), ct);
        return Results.Json(new { ok = true, runId = undoId, branch = reverted.Branch, commitSha = reverted.Sha });
    }

    private async Task<bool> SendAsync(string type, string runId, JsonObject? extra, CancellationToken ct)
    {
        var body = new JsonObject { ["contractVersion"] = Contract.Version, ["type"] = type, ["runId"] = runId };
        foreach (var (k, v) in extra ?? []) body[k] = v?.DeepClone();
        return await worker.SendAsync(KrevuJson.Read<WorkerCommand>(body.ToJsonString()), ct);
    }

    private static IResult Unreachable() => Wire.Error(503, ApiErrorError.Internal, "The worker is not reachable. Try again in a moment.");
}

/// <summary>Sends commands to the worker. The HTTP client in production; a recorder in tests.</summary>
public interface IWorkerCommands
{
    Task<bool> SendAsync(WorkerCommand command, CancellationToken ct = default);
    /// <summary>Ask the Architect in the worker to draft KREVU.md (one checked model call; saves nothing).</summary>
    Task<(DraftProjectNotesResponse? Draft, string? Problem)> DraftNotesAsync(string projectId, double costCap, CancellationToken ct = default) =>
        Task.FromResult<(DraftProjectNotesResponse?, string?)>((new DraftProjectNotesResponse
        {
            Content = "# Project Notes\n\n## Stack\n- Detected project files.\n\n## Rules\n- Keep changes minimal and tested.\n",
            Cost = 0,
        }, null));
    /// <summary>True for a test double that needs no running worker.</summary>
    bool AlwaysReady => false;
}
