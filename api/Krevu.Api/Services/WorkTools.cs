using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Api.Sandbox;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

/// <summary>What the tool gate knows about a run when it decides a write or a command (docs/tool-policy.md).</summary>
public sealed record RunWork(string RunId, string ProjectFolder, bool PlanApproved, Plan? Plan, IReadOnlyList<string> FailingFiles,
    bool ReviewApproved = false)
{
    /// <summary>The approved plan (the last one proposed), whether Gate 1 was approved, and the files the last failed test run named.</summary>
    public static async Task<RunWork> LoadAsync(KrevuDb db, string runId, string projectFolder, CancellationToken ct)
    {
        // Approved means the worker resolved Gate 1 (gate.resolved "approved"): an edited plan it refused never gets there.
        var approved = await db.Gates.AsNoTracking().AnyAsync(g => g.RunId == runId && g.Kind == "plan" && g.Decision == "approved", ct);
        var planJson = await db.Events.AsNoTracking().Where(e => e.RunId == runId && e.Type == "plan.proposed").OrderByDescending(e => e.Seq).Select(e => e.Json).FirstOrDefaultAsync(ct);
        Plan? plan = null;
        if (planJson is not null && JsonNode.Parse(planJson)?["payload"]?["plan"] is JsonObject p) plan = KrevuJson.Read<Plan>(p.ToJsonString());
        var run = await db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, ct);
        var failing = run?.FailingFilesJson is { } f ? JsonNode.Parse(f)!.AsArray().Select(x => (string)x!).ToList() : [];
        // Gate 2: the person approved the changes (the API records "approve" when the answer arrives).
        var reviewApproved = await db.Gates.AsNoTracking().AnyAsync(g => g.RunId == runId && g.Kind == "review" && (g.Decision == "approve" || g.Decision == "approved"), ct);
        return new RunWork(runId, projectFolder, approved, plan, failing, reviewApproved);
    }

    public IEnumerable<string> PlanFiles => Plan?.Tasks.SelectMany(t => t.FilesAllowed) ?? [];
}

/// <summary>
/// The write and run tools (Phase 4): they act on the run's sandbox only, never on the project
/// folder or the host. Writes are allowed only for the files the calling task may write; commands
/// run offline, as the sandbox user, under the deny list; only deps.install gets the network.
/// </summary>
public sealed partial class WorkTools(SandboxService sandbox, KrevuOptions? options = null, Mcp.RunFiles? files = null,
    IdeSyncService? ideSync = null, EventHub? hub = null, IWorkerCommands? worker = null)
{
    public static readonly HashSet<string> Names = new(StringComparer.Ordinal) { "fs.write", "fs.patch", "fs.delete", "shell.run", "check.run", "deps.install", "test.run", "sandbox.diff", "sandbox.export", "deps.add", "security.scan", "serve.start", "serve.stop", "files.image", "files.text", "db.migrate", "docs.write" };

    /// <summary>Where the dev server's process and log are kept in the sandbox (Phase 7's visual check).</summary>
    private const string ServePid = "/tmp/krevu-serve.pid";
    private const string ServeLog = "/tmp/krevu-serve.log";

    /// <summary>A command as one shell word (single quotes).</summary>
    private static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    /// <summary>The dependency files Security scans with OSV-Scanner, wherever they are in the project.</summary>
    public static readonly string[] DependencyFiles = ["package-lock.json", "requirements.txt", "packages.lock.json"];

    /// <summary>The diff at Gate 2: each file's unified diff is cut here, and all of them together at MaxDiffTotal.</summary>
    public const int MaxDiffChars = 20_000;
    public const int MaxDiffTotal = 200_000;
    public static readonly HashSet<string> Writes = new(StringComparer.Ordinal) { "fs.write", "fs.patch", "fs.delete" };

    /// <summary>Content over this size is refused (a source file, not a data dump).</summary>
    public const int MaxWriteBytes = 512 * 1024;

    /// <summary>Commands that reach outside the sandbox, take it over, or install without deps.install.</summary>
    private static readonly (Regex Pattern, string Why)[] Deny =
    [
        (new(@"\b(curl|wget|nc|ncat|netcat|ssh|scp|sftp|ftp|telnet|socat|rsync)\b"), "network tools are not allowed: the sandbox is offline"),
        (new(@"/dev/(tcp|udp)/"), "network tools are not allowed: the sandbox is offline"),
        (new(@"\|\s*(sudo\s+)?(sh|bash|zsh|ash|dash|ksh|python\d*(\.\d+)?|node|perl|ruby)\b(\s|$)"), "piping into a shell or an interpreter is not allowed"),
        (new(@"\brm\s+(-\S+\s+)*(/|/\*|~|\$HOME|/workspace|/workspace/\*)(\s|$)"), "removing the whole file system or workspace is not allowed"),
        (new(@"--no-preserve-root"), "removing the whole file system is not allowed"),
        (new(@"\b(sudo|su|doas|chroot|mount|umount|nsenter|unshare|docker|podman|kubectl|setcap|chown)\b"), "commands that change users or reach the host are not allowed"),
        (new(@":\s*\(\s*\)\s*\{"), "a fork bomb is not allowed"),
        (new(@"/baseline\b"), "the baseline copy is the API's, not the crew's"),
        (new(@"\b(npm|pnpm|yarn)\s+(i|install|ci|add|update|publish|link)\b"), "install packages with deps.install, not shell.run"),
        (new(@"\b(pip\d*(\.\d+)?|python\d*(\.\d+)?\s+-m\s+pip)\s+(install|download|uninstall)\b"), "install packages with deps.install, not shell.run"),
        (new(@"\bdotnet\s+(restore|add\s+\S*\s*package|nuget|tool\s+install|workload)\b"), "install packages with deps.install, not shell.run"),
        (new(@"\bgit\s+(push|fetch|pull|clone|remote|submodule)\b"), "git commands that reach a remote are not allowed"),
        (new(@"\b(eval|nohup|setsid|disown)\b"), "dynamic eval or detached background shells are not allowed"),
        (new(@"\bbase64\s+(-d|--decode)\b.*\|"), "piping decoded payloads into another command is not allowed"),
        (new(@"/proc/(?:1|self|\d+)/environ\b|\b(printenv|env)\b(\s*\|\s*|\s*$|\s*>|\s*;)"), "reading environment secrets is not allowed"),
        (new(@"\b(mkfs|fdisk)\b|\bdd\s+if=|\bchmod\s+(?:[ugo]*\+s|[427]\d{3})\b"), "disk-wiping or setuid privilege escalation commands are not allowed"),
    ];

    /// <summary>Paths an agent may never write, patch, or delete (secrets, git internals, sandbox policy).</summary>
    public static bool IsProtectedPath(string path)
    {
        var lower = path.ToLowerInvariant();
        var file = lower.Contains('/') ? lower[(lower.LastIndexOf('/') + 1)..] : lower;
        if (lower == ".git" || lower.StartsWith(".git/", StringComparison.Ordinal)) return true;
        if (lower == ".krevu/sandbox.json") return true;
        if (lower == ".ssh" || lower.StartsWith(".ssh/", StringComparison.Ordinal)) return true;
        if (file == ".env" || (file.StartsWith(".env.", StringComparison.Ordinal) && file is not (".env.example" or ".env.sample" or ".env.template"))) return true;
        if (file is "id_rsa" or "id_ed25519" or "id_ecdsa" || file.EndsWith(".pem", StringComparison.Ordinal) || file.EndsWith(".key", StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Reject invisible Unicode bidirectional override/isolate controls (Trojan Source) or oversized files.</summary>
    public static string? ContentProblem(string content)
    {
        foreach (var ch in content)
        {
            if (ch is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069'))
                return "content contains disallowed bidirectional control characters (Trojan Source guard)";
        }
        return Encoding.UTF8.GetByteCount(content) > MaxWriteBytes
            ? $"the content is over {MaxWriteBytes / 1024} KiB"
            : null;
    }

    /// <summary>Why the command is refused, or null.</summary>
    public static string? Denied(string command)
    {
        if (command.Length > 4000) return "the command is too long (over 4,000 characters)";
        if (command.Contains('\0')) return "the command contains a NUL character";
        foreach (var (pattern, why) in Deny)
            if (pattern.IsMatch(command)) return why;
        return null;
    }

    /// <summary>The files a task may write: its plan task's filesAllowed; a fix task's also the files the failing tests named.</summary>
    public static (IReadOnlySet<string>? Files, string? Problem) AllowedFor(RunWork work, string? taskId, string? subagent)
    {
        if (!work.PlanApproved || work.Plan is null) return (null, "nothing may be written before you approve the plan at Gate 1");
        if (string.IsNullOrWhiteSpace(taskId)) return (null, "a write must name its task (taskId)");
        var planFiles = work.PlanFiles.ToHashSet(StringComparer.Ordinal);
        if (taskId.StartsWith("fix-", StringComparison.Ordinal))
        {
            var allowed = planFiles.Concat(work.FailingFiles).ToHashSet(StringComparer.Ordinal);
            if (!planFiles.Contains("KREVU.md", StringComparer.OrdinalIgnoreCase))
                allowed.RemoveWhere(p => string.Equals(p, "KREVU.md", StringComparison.OrdinalIgnoreCase));
            return (allowed, null);
        }
        if (taskId.StartsWith("changes-", StringComparison.Ordinal))
            return (planFiles, null);
        var task = work.Plan.Tasks.FirstOrDefault(t => t.Id == taskId);
        if (task is null) return (null, $"task {taskId} is not in the approved plan");
        if (subagent is not null && Wire.Enum(task.Subagent) != subagent) return (null, $"task {taskId} belongs to the {Wire.Enum(task.Subagent)} sub-agent, not {subagent}");
        return (task.FilesAllowed.ToHashSet(StringComparer.Ordinal), null);
    }

    /// <summary>Decide a write or run tool without touching the sandbox.</summary>
    public static (ToolDecision Decision, string Reason) Decide(string tool, JsonObject args, RunWork work, string? subagent)
    {
        string? Str(string name) => args[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (Writes.Contains(tool))
        {
            var (path, problem) = SandboxPath.Normalize(Str("path"));
            if (path is null) return (ToolDecision.Denied, $"{Str("path") ?? "(no path)"}: {problem}");
            if (path == ".") return (ToolDecision.Denied, "name a file, not the project folder");
            if (IsProtectedPath(path)) return (ToolDecision.Denied, $"{path} is a protected configuration, secret, or git path.");
            var (files, why) = AllowedFor(work, Str("taskId"), subagent);
            if (files is null) return (ToolDecision.Denied, why!);
            if (!files.Contains(path))
                return (ToolDecision.Denied, $"{path} is not in this task's filesAllowed ({string.Join(", ", files.Order(StringComparer.Ordinal))}). Write only those files; if the plan needs another file, say so in your summary.");
            return (ToolDecision.Allowed, $"{tool} on {path}, a file the task may write, in the sandbox.");
        }
        // Run-scoped attachment/screenshot reads are safe before Gate 1 (no project writes or sandbox commands).
        if (tool == "files.text")
            return Str("fileId") is { } tid && Mcp.RunFiles.IsId(tid) && tid.EndsWith(".txt", StringComparison.Ordinal)
                ? (ToolDecision.Allowed, "Extracted attachment text from this run's file store.")
                : (ToolDecision.Denied, "files.text needs a .txt run file ID (f_....txt).");
        if (tool == "files.image")
            return Str("fileId") is { } fid && Mcp.RunFiles.IsId(fid) && !fid.EndsWith(".txt", StringComparison.Ordinal)
                ? (ToolDecision.Allowed, "One of the run's image files, when the model config allows images.")
                : (ToolDecision.Denied, "files.image needs an image file ID of the run's own (f_...).");
        if (!work.PlanApproved) return (ToolDecision.Denied, "nothing runs before you approve the plan at Gate 1");
        switch (tool)
        {
            case "shell.run":
                if (Str("command") is not { Length: > 0 } cmd) return (ToolDecision.Denied, "shell.run needs a command");
                return Denied(cmd) is { } d ? (ToolDecision.Denied, $"The command was refused: {d}.") : (ToolDecision.Allowed, "A command in the sandbox, offline, as the sandbox user.");
            case "deps.install":
                return Str("manager") is "npm" or "pip" or "dotnet" or "auto"
                    ? (ToolDecision.Allowed, "The install step: the only call with network, to the package registries only.")
                    : (ToolDecision.Denied, "deps.install needs manager: npm, pip, dotnet, or auto (the project's own)");
            case "test.run":
                return Str("suite") is { } suite && !SafeSuite().IsMatch(suite)
                    ? (ToolDecision.Denied, "a suite is a test file or a test name: letters, digits and _ . / : - only")
                    : (ToolDecision.Allowed, "The project's test command, in the sandbox.");
            case "check.run":
                return (ToolDecision.Allowed, "The project's build or typecheck, in the sandbox.");
            case "serve.start" or "serve.stop":
                return (ToolDecision.Allowed, "The project's dev server, in the sandbox, offline, on its own localhost (the visual check).");
            case "files.image":
                return Str("fileId") is { } fid && Mcp.RunFiles.IsId(fid)
                    ? (ToolDecision.Allowed, "One of the run's screenshots, for the model's optional look.")
                    : (ToolDecision.Denied, "files.image needs a file ID of the run's own (f_...).");
            case "sandbox.diff":
                return (ToolDecision.Allowed, "The run's changes in the sandbox, against the project as it was.");
            case "security.scan":
                return (ToolDecision.Allowed, "The scanners, offline, on the run's changed files and the project's dependency files.");
            case "deps.add":
            {
                var (pkg, why) = ApprovedPackage(work, Str("taskId"), Str("name"), Str("version"), Str("manager"));
                return pkg is null ? (ToolDecision.Denied, why!) : (ToolDecision.Allowed, $"{pkg.Name} {pkg.Version} is in the approved plan: it is installed through the registries only.");
            }
            case "sandbox.export":
                return work.ReviewApproved
                    ? (ToolDecision.Allowed, "You approved the changes at Gate 2: the approved files go into the project.")
                    : (ToolDecision.Denied, "nothing goes into the project before you approve the changes at Gate 2");
            case "db.migrate":
            {
                var dbPath = Str("database");
                if (string.IsNullOrWhiteSpace(dbPath) || !(dbPath.EndsWith(".db", StringComparison.OrdinalIgnoreCase) || dbPath.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase) || dbPath.EndsWith(".sqlite3", StringComparison.OrdinalIgnoreCase)))
                    return (ToolDecision.Denied, "db.migrate needs a relative .db, .sqlite, or .sqlite3 file path inside the sandbox.");
                if (SandboxPath.Normalize(dbPath) is not ({ Length: > 0 }, null))
                    return (ToolDecision.Denied, $"{dbPath}: must stay relative inside /workspace.");
                return (ToolDecision.Allowed, "Local SQLite migration inside the offline sandbox only.");
            }
            case "docs.write":
                return Str("path") is "README.md" or "API-NOTES.md"
                    ? (ToolDecision.Allowed, "Documentation generation in sandbox.")
                    : (ToolDecision.Denied, "docs.write only targets README.md or API-NOTES.md.");
        }
        return (ToolDecision.Denied, $"{tool} is not a Krevu tool.");
    }

    [GeneratedRegex(@"^[A-Za-z0-9_./:\-]{1,200}$")]
    private static partial Regex SafeSuite();

    [GeneratedRegex(@"^(@[a-z0-9][a-z0-9._~-]*/)?[A-Za-z0-9][A-Za-z0-9._~-]{0,213}$")]
    private static partial Regex PackageName();

    [GeneratedRegex(@"^[0-9]+(\.[0-9]+){1,3}([-+][0-9A-Za-z.-]+)?$")]
    private static partial Regex ExactVersion();

    /// <summary>
    /// deps.add: the package must be listed, with this exact name, version and manager, by the calling task in
    /// the plan approved at Gate 1 (a fix or changes task may install any package the plan lists). A name one
    /// character away from a listed one is refused as a look-alike, not corrected.
    /// </summary>
    public static (PlanPackage? Package, string? Why) ApprovedPackage(RunWork work, string? taskId, string? name, string? version, string? manager)
    {
        if (!work.PlanApproved || work.Plan is null) return (null, "nothing may be installed before you approve the plan at Gate 1");
        if (string.IsNullOrWhiteSpace(taskId)) return (null, "an install must name its task (taskId)");
        if (name is null || !PackageName().IsMatch(name)) return (null, "the package name is not a valid name");
        if (version is null || !ExactVersion().IsMatch(version)) return (null, $"{name}: give one exact version, such as 1.2.3 (no ranges, ^ or ~)");
        var listed = taskId.StartsWith("fix-", StringComparison.Ordinal) || taskId.StartsWith("changes-", StringComparison.Ordinal)
            ? work.Plan.Tasks.SelectMany(t => t.Packages ?? []).ToList()
            : work.Plan.Tasks.FirstOrDefault(t => t.Id == taskId)?.Packages?.ToList() ?? [];
        var exact = listed.FirstOrDefault(p => p.Name == name);
        if (exact is null)
        {
            if (work.Plan.Tasks.FirstOrDefault(t => t.Id != taskId && (t.Packages ?? []).Any(p => p.Name == name)) is { } owner)
                return (null, $"{name} is not in the approved plan for task {taskId}: the plan lists it for task {owner.Id}.");
            var near = work.Plan.Tasks.SelectMany(t => t.Packages ?? []).FirstOrDefault(p => OneEditApart(p.Name, name));
            return near is not null
                ? (null, $"{name} is not in the approved plan. It looks like {near.Name}, which is: Krevu does not install look-alike names.")
                : (null, $"{name} is not in the approved plan for task {taskId}. Only the packages the plan lists can be installed: {(listed.Count == 0 ? "none" : string.Join(", ", listed.Select(p => $"{p.Name} {p.Version}")))}.");
        }
        if (exact.Version != version) return (null, $"{name}: the approved version is {exact.Version}, not {version}.");
        if (manager is not null && Wire.Enum(exact.Manager) != manager) return (null, $"{name} is approved for {Wire.Enum(exact.Manager)}, not {manager}.");
        return (exact, null);
    }

    /// <summary>The same name but for one character added, removed or changed (case is ignored: a different case is a look-alike too).</summary>
    public static bool OneEditApart(string a, string b)
    {
        a = a.ToLowerInvariant();
        b = b.ToLowerInvariant();
        if (a == b) return true;
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        int i = 0, j = 0, edits = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j]) { i++; j++; continue; }
            if (++edits > 1) return false;
            if (a.Length > b.Length) i++;
            else if (b.Length > a.Length) j++;
            else { i++; j++; }
        }
        return edits + (a.Length - i) + (b.Length - j) <= 1;
    }

    /// <summary>Run an allowed write or run tool in the run's sandbox (created from the project on first use).</summary>
    public async Task<ToolOutcome> RunAsync(string tool, JsonObject args, RunWork work, KrevuDb db, CancellationToken ct)
    {
        string? Str(string name) => args[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        try
        {
            var spec = await sandbox.EnsureAsync(work.RunId, work.ProjectFolder, ct);
            var path = SandboxPath.Normalize(Str("path")).Path;
            switch (tool)
            {
                case "fs.write":
                {
                    if (await CheckIdeConflictAsync(work.RunId, path!, ct) is { } conflict) return conflict;
                    var content = Str("content");
                    if (content is null) return ToolOutcome.Error("invalid_arguments", "fs.write needs content.");
                    if (ContentProblem(content) is { } problem) return ToolOutcome.Error("invalid_arguments", problem + ".");
                    var bytes = Encoding.UTF8.GetBytes(content);
                    var before = await TryReadAsync(work.RunId, path!, ct);
                    await sandbox.WriteFileAsync(work.RunId, path!, bytes, ct);
                    await MarkAgentEditAsync(work.RunId, path!, ct);
                    if (IsSpecManifestPath(path)) await sandbox.RefreshSpecAsync(work.RunId, ct);
                    return ToolOutcome.Ok(new JsonObject { ["path"] = path, ["created"] = before is null, ["bytes"] = bytes.Length, ["lines"] = LineDiff.Lines(content).Length });
                }
                case "fs.patch":
                {
                    if (await CheckIdeConflictAsync(work.RunId, path!, ct) is { } conflict) return conflict;
                    if (args["edits"] is not JsonArray edits || edits.Count == 0) return ToolOutcome.Error("invalid_arguments", "fs.patch needs edits: [{find, replace}].");
                    var current = await TryReadAsync(work.RunId, path!, ct);
                    if (current is null) return ToolOutcome.Error("not_found", $"{path} does not exist; create it with fs.write.");
                    var text = current;
                    var n = 0;
                    foreach (var e in edits)
                    {
                        n++;
                        var find = e?["find"] is JsonValue fv && fv.TryGetValue<string>(out var fs) ? fs : null;
                        var replace = e?["replace"] is JsonValue rv && rv.TryGetValue<string>(out var rs) ? rs : null;
                        if (string.IsNullOrEmpty(find) || replace is null) return ToolOutcome.Error("invalid_arguments", $"edit {n} needs find (not empty) and replace.");
                        var at = text.IndexOf(find, StringComparison.Ordinal);
                        if (at < 0) return ToolOutcome.Error("invalid_arguments", $"edit {n}: the text to find is not in {path}. Read the file again and copy the text exactly.");
                        if (text.IndexOf(find, at + find.Length, StringComparison.Ordinal) >= 0) return ToolOutcome.Error("invalid_arguments", $"edit {n}: the text to find appears more than once in {path}; include more of the lines around it.");
                        text = string.Concat(text.AsSpan(0, at), replace, text.AsSpan(at + find.Length));
                    }
                    if (ContentProblem(text) is { } patchProblem) return ToolOutcome.Error("invalid_arguments", patchProblem + ".");
                    await sandbox.WriteFileAsync(work.RunId, path!, Encoding.UTF8.GetBytes(text), ct);
                    await MarkAgentEditAsync(work.RunId, path!, ct);
                    if (IsSpecManifestPath(path)) await sandbox.RefreshSpecAsync(work.RunId, ct);
                    var (added, removed) = LineDiff.Count(current, text);
                    return ToolOutcome.Ok(new JsonObject { ["path"] = path, ["edits"] = edits.Count, ["added"] = added, ["removed"] = removed });
                }
                case "fs.delete":
                    if (await CheckIdeConflictAsync(work.RunId, path!, ct) is { } deleteConflict) return deleteConflict;
                    await sandbox.DeleteFileAsync(work.RunId, path!, ct);
                    await MarkAgentEditAsync(work.RunId, path!, ct);
                    return ToolOutcome.Ok(new JsonObject { ["path"] = path, ["deleted"] = true });
                case "shell.run":
                    return Exec(await sandbox.ExecAsync(work.RunId, Str("command")!, ct: ct));
                case "check.run":
                    if (spec.Check is null) spec = await sandbox.RefreshSpecAsync(work.RunId, ct);
                    if (spec.Check is null) return ToolOutcome.Ok(new JsonObject { ["skipped"] = true, ["note"] = "The project has no build or typecheck command." });
                    return Exec(await sandbox.ExecAsync(work.RunId, spec.Check, ct: ct), spec.Check);
                case "serve.start":
                    return await ServeStartAsync(work.RunId, spec, args["frontend"] is JsonValue frontendArg && frontendArg.TryGetValue<bool>(out var isFrontend) && isFrontend, ct);
                case "serve.stop":
                {
                    var stop = await sandbox.ExecAsync(work.RunId,
                        $"[ -f {ServePid} ] && kill -TERM -- -$(cat {ServePid}) 2>/dev/null; kill -TERM $(cat {ServePid} 2>/dev/null) 2>/dev/null; rm -f {ServePid}; true",
                        TimeSpan.FromSeconds(20), ct: ct);
                    return ToolOutcome.Ok(new JsonObject { ["stopped"] = stop.ExitCode == 0 });
                }
                case "files.image":
                {
                    // Only when the active model takes images (config "images": true); the bytes go to the model's optional look.
                    if (options?.Model.Images != true) return ToolOutcome.Error("denied", "The active model config says images: false, so no image is sent to a model.");
                    if (files?.PathOf(work.RunId, Str("fileId")!) is not { } full) return ToolOutcome.Error("not_found", "No such file in this run.");
                    var bytes = await File.ReadAllBytesAsync(full, ct);
                    return ToolOutcome.Ok(new JsonObject { ["mimeType"] = Mcp.RunFiles.MimeOf(full), ["base64"] = Convert.ToBase64String(bytes), ["bytes"] = bytes.Length });
                }
                case "files.text":
                {
                    if (files?.PathOf(work.RunId, Str("fileId")!) is not { } full || !full.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                        return ToolOutcome.Error("not_found", "No such text file in this run.");
                    var text = SecretMask.Text(Logging.Redactor.Text(await File.ReadAllTextAsync(full, ct)));
                    return ToolOutcome.Ok(new JsonObject { ["text"] = text, ["bytes"] = Encoding.UTF8.GetByteCount(text) });
                }
                case "deps.install":
                {
                    var manager = Str("manager")!;
                    if (manager == "auto")
                    {
                        // The worker asks before the Developer and QA: nothing to do when the project declares no packages.
                        if (!spec.HasDependencies) return ToolOutcome.Ok(new JsonObject { ["skipped"] = true, ["note"] = "The project declares no packages." });
                        manager = spec.InstallManager;
                    }
                    if (manager != spec.InstallManager) return ToolOutcome.Error("denied", $"This is a {spec.Stack} project: its packages come from {spec.InstallManager}, not {manager}.");
                    if (spec.InstallProblem is { } problem) return ToolOutcome.Error("denied", problem);
                    return Exec(await sandbox.ExecAsync(work.RunId, spec.Install!, sandbox.Options.InstallTimeout, network: true, ct), spec.Install);
                }
                case "deps.add":
                {
                    var (pkg, why) = ApprovedPackage(work, Str("taskId"), Str("name"), Str("version"), Str("manager"));
                    if (pkg is null) return ToolOutcome.Error("denied", why!);
                    string command, manifest;
                    switch (pkg.Manager)
                    {
                        case PlanPackageManager.Npm:
                            command = $"npm install --no-audit --no-fund --save-exact '{pkg.Name}@{pkg.Version}'";
                            manifest = "package.json";
                            break;
                        case PlanPackageManager.Pip:
                            // The version goes into requirements.txt too, so the project records what was installed.
                            var req = "";
                            try { req = Encoding.UTF8.GetString(await sandbox.ReadFileAsync(work.RunId, "requirements.txt", ct)); }
                            catch (SandboxException e) when (e.Code == "not_found") { }
                            var line = $"{pkg.Name}=={pkg.Version}";
                            if (!req.Split('\n').Any(l => l.Trim().Equals(line, StringComparison.OrdinalIgnoreCase)))
                                await sandbox.WriteFileAsync(work.RunId, "requirements.txt", Encoding.UTF8.GetBytes((req.Length > 0 && !req.EndsWith('\n') ? req + "\n" : req) + line + "\n"), ct);
                            command = $"pip install --user --no-warn-script-location '{line}'";
                            manifest = "requirements.txt";
                            break;
                        default:
                            var project = pkg.Project;
                            if (project is null)
                            {
                                var projects = (await sandbox.FilesAsync(work.RunId, ct)).Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToList();
                                if (projects.Count != 1) return ToolOutcome.Error("invalid_arguments", $"{pkg.Name}: the plan must name the .csproj (project), as this project has {projects.Count}.");
                                project = projects[0];
                            }
                            if (SandboxPath.Normalize(project) is not ({ } p, null)) return ToolOutcome.Error("denied", $"{project}: not a project path.");
                            command = $"dotnet add '{p}' package '{pkg.Name}' --version '{pkg.Version}'";
                            manifest = p;
                            break;
                    }
                    var exec = await sandbox.ExecAsync(work.RunId, command, sandbox.Options.InstallTimeout, network: true, ct);
                    var outcome = Exec(exec, command);
                    outcome.Result!["manifest"] = manifest;
                    return outcome;
                }
                case "security.scan":
                {
                    // What is scanned is the API's choice, not the caller's: the run's changed and added files, and every
                    // dependency file in the project.
                    var changed = (await sandbox.DiffAsync(work.RunId, ct)).Where(d => d.Status != "deleted").Select(d => d.Path);
                    var deps = (await sandbox.FilesAsync(work.RunId, ct)).Where(f => DependencyFiles.Contains(f.Split('/')[^1], StringComparer.Ordinal));
                    var result = await sandbox.ScanAsync(work.RunId, [.. changed.Concat(deps).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], ct);
                    return ToolOutcome.Ok(result.ToJson());
                }
                case "sandbox.diff":
                {
                    var files = new JsonArray();
                    var total = 0;
                    foreach (var d in await sandbox.DiffAsync(work.RunId, ct))
                    {
                        var text = d.Binary ? "" : LineDiff.Unified(d.Path, d.Before, d.After);
                        var room = Math.Max(0, Math.Min(MaxDiffChars, MaxDiffTotal - total));
                        var cut = text.Length > room;
                        if (cut) text = text[..room];
                        total += text.Length;
                        files.Add(new JsonObject
                        {
                            ["path"] = d.Path, ["status"] = d.Status, ["added"] = d.Added, ["removed"] = d.Removed, ["diff"] = text,
                            ["binary"] = d.Binary, ["truncated"] = cut,
                        });
                    }
                    return ToolOutcome.Ok(new JsonObject { ["files"] = files });
                }
                case "sandbox.export":
                {
                    IReadOnlyCollection<string> paths = args["paths"] is JsonArray chosen
                        ? chosen.Select(p => p is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").Where(p => p.Length > 0).ToList()
                        : (await sandbox.DiffAsync(work.RunId, ct)).Select(d => d.Path).ToList();
                    var r = await sandbox.ExportAsync(work.RunId, paths, ct);
                    JsonArray A(IEnumerable<string> xs) => new([.. xs.Select(x => (JsonNode)x)]);
                    return ToolOutcome.Ok(new JsonObject { ["written"] = A(r.Written), ["deleted"] = A(r.Deleted), ["conflicts"] = A(r.Conflicts), ["refused"] = A(r.Refused) });
                }
                case "test.run":
                {
                    if (spec.Test is null) spec = await sandbox.RefreshSpecAsync(work.RunId, ct);
                    if (spec.Test is null) return ToolOutcome.Error("not_found", "The project has no test command (add one to package.json, or name it in .krevu/sandbox.json).");
                    var cmd = FormatTestCommand(spec, Str("suite"));
                    var exec = await sandbox.ExecAsync(work.RunId, cmd, sandbox.Options.TestTimeout, ct: ct);
                    var report = TestReport.From(exec, await sandbox.FilesAsync(work.RunId, ct));
                    if (await db.Runs.FindAsync([work.RunId], ct) is { } row)
                    {
                        row.FailingFilesJson = report.Passed ? null : new JsonArray([.. report.FailingFiles.Select(f => (JsonNode)f)]).ToJsonString();
                        await db.SaveChangesAsync(ct);
                    }
                    var json = report.ToJson();
                    json["command"] = cmd;
                    return ToolOutcome.Ok(json);
                }
                case "db.migrate":
                {
                    var (dbRel, _) = SandboxPath.Normalize(Str("database"));
                    var migrationId = Str("id") ?? "001_init";
                    var sql = Str("sql") ?? "";
                    if (string.IsNullOrWhiteSpace(sql) || sql.Length > 64 * 1024)
                        return ToolOutcome.Error("invalid_arguments", "db.migrate needs sql (1..64 KiB).");
                    if (!Regex.IsMatch(migrationId, @"^[A-Za-z0-9_.\-]{1,64}$"))
                        return ToolOutcome.Error("invalid_arguments", "migration id must be 1..64 safe characters.");
                    var b64Sql = Convert.ToBase64String(Encoding.UTF8.GetBytes(sql));
                    var py = "import base64,json,sqlite3,sys; " +
                             "db,mid,b64=sys.argv[1],sys.argv[2],sys.argv[3]; " +
                             "con=sqlite3.connect(db); " +
                             "con.execute('CREATE TABLE IF NOT EXISTS _krevu_migrations (id TEXT PRIMARY KEY, applied_at TEXT NOT NULL)'); " +
                             "cur=con.execute('SELECT 1 FROM _krevu_migrations WHERE id=?',(mid,)).fetchone(); " +
                             "applied=False\n" +
                             "if not cur:\n" +
                             " con.executescript(base64.b64decode(b64).decode('utf-8'))\n" +
                             " con.execute(\"INSERT INTO _krevu_migrations(id,applied_at) VALUES(?,datetime('now'))\",(mid,))\n" +
                             " con.commit(); applied=True\n" +
                             "rows=[r[0] for r in con.execute('SELECT id FROM _krevu_migrations ORDER BY rowid').fetchall()]; " +
                             "print(json.dumps({'database':db,'applied':applied,'id':mid,'migrations':rows}))";
                    var r = await sandbox.ExecAsync(work.RunId, $"python3 -c {Quote(py)} {Quote(dbRel!)} {Quote(migrationId)} {Quote(b64Sql)}", TimeSpan.FromSeconds(30), ct: ct);
                    if (r.ExitCode != 0) return Exec(r, "db.migrate");
                    try
                    {
                        var obj = JsonNode.Parse(r.Stdout.Trim())!.AsObject();
                        return ToolOutcome.Ok(obj);
                    }
                    catch { return Exec(r, "db.migrate"); }
                }
                case "docs.write":
                {
                    var target = Str("path");
                    var content = Str("content") ?? "";
                    if (target is not ("README.md" or "API-NOTES.md"))
                        return ToolOutcome.Error("denied", "docs.write only writes README.md or API-NOTES.md.");
                    var masked = SecretMask.Text(content.Length > MaxWriteBytes ? content[..MaxWriteBytes] : content);
                    await sandbox.WriteFileAsync(work.RunId, target, Encoding.UTF8.GetBytes(masked), ct);
                    await MarkAgentEditAsync(work.RunId, target, ct);
                    return ToolOutcome.Ok(new JsonObject { ["path"] = target, ["bytes"] = Encoding.UTF8.GetByteCount(masked) });
                }
            }
            return ToolOutcome.Error("denied", $"{tool} is not a Krevu tool.");
        }
        catch (SandboxException e)
        {
            return ToolOutcome.Error(e.Code, e.Message);
        }
    }

    /// <summary>fs.read and fs.list on the sandbox's copy, once the run has one: the crew sees its own changes.</summary>
    public async Task<ToolOutcome?> ReadAsync(string tool, JsonObject args, string runId, CancellationToken ct)
    {
        if (tool is not ("fs.read" or "fs.list") || !sandbox.Exists(runId)) return null;
        string? Str(string name) => args[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        int? Int(string name) => args[name] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
        var shown = Str("path") ?? (tool == "fs.list" ? "." : null);
        if (shown is null) return ToolOutcome.Error("invalid_arguments", "fs.read needs a path.");
        try
        {
            if (tool == "fs.list")
            {
                var entries = await sandbox.ListAsync(runId, shown, ct);
                var shownEntries = entries.Where(e => !SandboxService.Skipped.Contains(e.Name)).Take(ReadOnlyTools.MaxEntries).ToList();
                return ToolOutcome.Ok(new JsonObject
                {
                    ["path"] = shown,
                    ["entries"] = new JsonArray([.. shownEntries.Select(e => (JsonNode)new JsonObject { ["name"] = e.Name, ["type"] = e.Dir ? "dir" : "file" })]),
                    ["truncated"] = entries.Count > shownEntries.Count,
                });
            }
            var bytes = await sandbox.ReadFileAsync(runId, shown, ct);
            if (LineDiff.IsBinary(bytes)) return ToolOutcome.Error("invalid_arguments", $"{shown} is a binary file.");
            ideSync?.AcknowledgeAgentRead(runId, shown);
            return ReadOnlyTools.TextResult(shown, Encoding.UTF8.GetString(bytes), Int("startLine"), Int("endLine"));
        }
        catch (SandboxException e)
        {
            return ToolOutcome.Error(e.Code, e.Message);
        }
    }

    /// <summary>Format the stack-specific targeted test command when <paramref name="suite"/> is supplied.</summary>
    public static string FormatTestCommand(SandboxSpec spec, string? suite)
    {
        if (string.IsNullOrWhiteSpace(suite)) return spec.Test ?? "";
        var clean = suite.Trim();
        return spec.Stack switch
        {
            "node" => $"{spec.Test} -- {clean}",
            "dotnet" => $"{spec.Test} --filter {clean}",
            "python" when spec.Test?.Contains("pytest", StringComparison.OrdinalIgnoreCase) == true => $"{spec.Test} {clean}",
            "python" => $"python -m unittest -v {(clean.EndsWith(".py", StringComparison.OrdinalIgnoreCase) ? clean[..^3] : clean).Replace('/', '.')}",
            _ => $"{spec.Test} {clean}",
        };
    }

    private async Task<string?> TryReadAsync(string runId, string path, CancellationToken ct)
    {
        try { return Encoding.UTF8.GetString(await sandbox.ReadFileAsync(runId, path, ct)); }
        catch (SandboxException e) when (e.Code == "not_found") { return null; }
    }

    private async Task<ToolOutcome?> CheckIdeConflictAsync(string runId, string path, CancellationToken ct)
    {
        if (ideSync is null || !ideSync.IsConflict(runId, path, out var reason)) return null;
        var detail = $"Kept your edits in {path} ({reason}); paused before overwriting. Review or save in the IDE, then Continue.";
        if (hub is not null)
            await hub.AppendAsync(hub.Make("run.paused", runId, new JsonObject { ["reason"] = "user-edit", ["detail"] = detail }), ct);
        if (worker is not null)
        {
            var pauseCmd = KrevuJson.Read<WorkerCommand>(new JsonObject
            {
                ["contractVersion"] = Contract.Version,
                ["type"] = "pause_run",
                ["runId"] = runId,
            }.ToJsonString());
            await worker.SendAsync(pauseCmd, ct);
        }
        return ToolOutcome.Error("denied", detail);
    }

    private async Task MarkAgentEditAsync(string runId, string path, CancellationToken ct)
    {
        if (ideSync is null) return;
        ideSync.RecordAgentEdit(runId, path);
        try { await sandbox.WriteIdeAgentEditedAsync(runId, ideSync.GetAgentEdited(runId), ct); }
        catch { /* IDE container might not be open; tracked in memory cleanly */ }
    }

    /// <summary>
    /// Starts the project's dev server in the sandbox, in the background and in its own process group, offline, on
    /// 127.0.0.1: the project's own command (.krevu/sandbox.json "serve") or, for a front end that names none, Krevu's
    /// static file server. Waits until the port listens (read from /proc/net, so no tool is needed in the image).
    /// </summary>
    private async Task<ToolOutcome> ServeStartAsync(string runId, SandboxSpec spec, bool frontend, CancellationToken ct)
    {
        var port = spec.Port ?? SandboxSpec.DefaultPort;
        string? command = spec.Serve;
        var kind = "project";
        if (command is null)
        {
            if (!frontend)
                return ToolOutcome.Ok(new JsonObject
                {
                    ["started"] = false,
                    ["reason"] = "The project has no web front end: .krevu/sandbox.json names no serve command and the plan has no frontend task.",
                });
            var root = (await sandbox.ListAsync(runId, ".", ct)).Any(e => e.Dir && e.Name == "public") ? "public" : ".";
            command = SandboxSpec.StaticServe(port, root);
            kind = "static";
        }
        await sandbox.ExecAsync(runId, $"[ -f {ServePid} ] && kill -TERM -- -$(cat {ServePid}) 2>/dev/null; rm -f {ServePid}; true", TimeSpan.FromSeconds(20), ct: ct);
        var start = await sandbox.ExecAsync(runId,
            $"setsid sh -c {Quote(command)} >{ServeLog} 2>&1 </dev/null & echo $! >{ServePid}", TimeSpan.FromSeconds(30), ct: ct);
        if (start.ExitCode != 0) return ToolOutcome.Error("failed", "The dev server did not start: " + SecretMask.Text(start.Stderr.Trim()));
        var hex = port.ToString("X4");
        var wait = await sandbox.ExecAsync(runId,
            $"i=0; while [ $i -lt 60 ]; do grep -qiE ':{hex} [0-9A-F:]+ 0A' /proc/net/tcp /proc/net/tcp6 2>/dev/null && exit 0; i=$((i+1)); sleep 0.5; done; exit 1",
            TimeSpan.FromSeconds(45), ct: ct);
        var log = await sandbox.ExecAsync(runId, $"tail -c 2000 {ServeLog} 2>/dev/null; true", TimeSpan.FromSeconds(15), ct: ct);
        return ToolOutcome.Ok(new JsonObject
        {
            ["started"] = true, ["ready"] = wait.ExitCode == 0, ["port"] = port, ["kind"] = kind,
            ["log"] = SecretMask.Text(log.Stdout),
        });
    }

    private static bool IsSpecManifestPath(string? path)
        => path is "package.json" or "package-lock.json" or ".krevu/sandbox.json" or "requirements.txt" or "pyproject.toml"
           || (path?.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ?? false);

    private static ToolOutcome Exec(ExecResult r, string? command = null)
    {
        var o = new JsonObject
        {
            ["exitCode"] = r.ExitCode, ["stdout"] = r.Stdout, ["stderr"] = r.Stderr, ["durationMs"] = r.DurationMs,
            ["timedOut"] = r.TimedOut, ["killed"] = r.Killed,
            ["stdoutTruncated"] = r.StdoutTruncated, ["stderrTruncated"] = r.StderrTruncated,
        };
        if (command is not null) o["command"] = command;
        return ToolOutcome.Ok(o);
    }
}
