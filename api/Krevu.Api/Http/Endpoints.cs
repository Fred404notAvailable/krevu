using System.Net.WebSockets;
using System.Text;
using Krevu.Api.Data;
using Krevu.Api.Services;
using Krevu.Api.Worker;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Http;

/// <summary>Every endpoint (docs/architecture.md lists them).</summary>
public static class Endpoints
{
    public static void MapKrevu(this WebApplication app)
    {
        var version = typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

        app.MapGet("/health", async (KrevuDb db, WorkerLink worker, IWorkerCommands commands, CancellationToken ct) =>
        {
            bool dbOk;
            try { dbOk = await db.Database.CanConnectAsync(ct); } catch { dbOk = false; }
            var w = commands.AlwaysReady ? HealthReportWorker.Running : worker.State switch
            {
                WorkerState.Running => HealthReportWorker.Running,
                WorkerState.Starting => HealthReportWorker.Starting,
                WorkerState.Restarting => HealthReportWorker.Restarting,
                WorkerState.Error => HealthReportWorker.Error,
                _ => HealthReportWorker.Stopped,
            };
            return Wire.Json(new HealthReport
            {
                Status = dbOk && w == HealthReportWorker.Running ? HealthReportStatus.Ok : HealthReportStatus.Degraded,
                Api = "ok",
                Database = dbOk ? HealthReportDatabase.Ok : HealthReportDatabase.Error,
                Worker = w,
                Version = version,
            });
        });

        app.MapGet("/metrics", async (KrevuDb db, WorkerLink worker, HttpMetricsCollector metrics, CancellationToken ct) =>
            Results.Text(await metrics.RenderAsync(db, worker, version, ct), "text/plain; version=0.0.4; charset=utf-8"));

        // --- optional local passcode authentication (Part D; off by default) ---
        app.MapGet("/api/auth/status", async (HttpContext ctx, PasscodeService auth, CancellationToken ct) =>
            Results.Json(await auth.StatusAsync(ctx, ct)));
        app.MapPost("/api/auth/unlock", async (HttpContext ctx, HttpRequest req, PasscodeService auth, CancellationToken ct) =>
        {
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var outcome = await auth.UnlockAsync(body?["passcode"]?.GetValue<string>(), ctx, ct);
            return outcome.Ok
                ? Results.Json(new { ok = true, enabled = outcome.Status.Enabled, authenticated = outcome.Status.Authenticated, token = outcome.RawToken })
                : Results.Json(new { error = outcome.Code, message = outcome.Message, retryAfterSeconds = outcome.Status.RetryAfterSeconds, lockedUntil = outcome.Status.LockedUntil }, statusCode: outcome.StatusCode);
        });
        app.MapPost("/api/auth/logout", (HttpContext ctx, PasscodeService auth) =>
        {
            auth.Logout(ctx);
            return Results.Ok(new { ok = true });
        });
        app.MapPut("/api/auth/passcode", async (HttpContext ctx, HttpRequest req, PasscodeService auth, CancellationToken ct) =>
        {
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var r = await auth.SetPasscodeAsync(body?["currentPasscode"]?.GetValue<string>(), body?["newPasscode"]?.GetValue<string>(), ctx, ct);
            return r.Ok ? Results.Json(new { ok = true, message = r.Message }) : Wire.Error(r.StatusCode, Wire.ParseEnum<ApiErrorError>(r.Code), r.Message);
        });
        app.MapPost("/api/auth/passcode/disable", async (HttpContext ctx, HttpRequest req, PasscodeService auth, CancellationToken ct) =>
        {
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var r = await auth.DisablePasscodeAsync(body?["currentPasscode"]?.GetValue<string>(), ctx, ct);
            return r.Ok ? Results.Json(new { ok = true, message = r.Message }) : Wire.Error(r.StatusCode, Wire.ParseEnum<ApiErrorError>(r.Code), r.Message);
        });

        // --- multi-user accounts, persistent sessions & RBAC ---
        app.MapGet("/api/users/me", async (HttpContext ctx, UserAuthService users, PasscodeService passcode, KrevuOptions opts, CancellationToken ct) =>
        {
            var principal = await users.AuthenticateAsync(ctx, ct);
            var hasUsers = await users.HasUsersAsync(ct);
            var passcodeOn = await passcode.IsEnabledAsync(ct);
            var passcodeOk = passcodeOn && passcode.HasValidSession(ctx);
            var authRequired = opts.RequireAuth || hasUsers || passcodeOn;
            return Results.Json(new
            {
                authenticated = principal is not null || passcodeOk || !authRequired,
                authRequired,
                hasUsers,
                passcodeEnabled = passcodeOn,
                user = principal is not null ? new { principal.UserId, principal.Email, principal.Name, principal.Role } : null,
            }, CrewProfileService.WebJson);
        });

        app.MapPost("/api/users/register", async (HttpContext ctx, HttpRequest req, UserAuthService users, CancellationToken ct) =>
        {
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var name = body?["name"]?.GetValue<string>();
            var email = body?["email"]?.GetValue<string>();
            var password = body?["password"]?.GetValue<string>();
            var remember = body?["remember"] is System.Text.Json.Nodes.JsonValue rv && rv.TryGetValue<bool>(out var rb) && rb;
            var res = await users.RegisterAsync(name, email, password, remember, ctx, ct);
            return res.Ok
                ? Results.Json(new { ok = true, user = res.User, token = res.RawToken }, CrewProfileService.WebJson, statusCode: res.StatusCode)
                : Results.Json(new { error = res.Code, message = res.Message, retryAfterSeconds = res.RetryAfterSeconds }, CrewProfileService.WebJson, statusCode: res.StatusCode);
        });

        app.MapPost("/api/users/login", async (HttpContext ctx, HttpRequest req, UserAuthService users, CancellationToken ct) =>
        {
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var email = body?["email"]?.GetValue<string>();
            var password = body?["password"]?.GetValue<string>();
            var remember = body?["remember"] is System.Text.Json.Nodes.JsonValue rv && rv.TryGetValue<bool>(out var rb) && rb;
            var res = await users.LoginAsync(email, password, remember, ctx, ct);
            return res.Ok
                ? Results.Json(new { ok = true, user = res.User, token = res.RawToken }, CrewProfileService.WebJson, statusCode: res.StatusCode)
                : Results.Json(new { error = res.Code, message = res.Message, retryAfterSeconds = res.RetryAfterSeconds }, CrewProfileService.WebJson, statusCode: res.StatusCode);
        });

        app.MapPost("/api/users/logout", async (HttpContext ctx, UserAuthService users, CancellationToken ct) =>
        {
            await users.LogoutAsync(ctx, ct);
            return Results.Json(new { ok = true }, CrewProfileService.WebJson);
        });

        app.MapGet("/api/users", async (HttpContext ctx, UserAuthService users, CancellationToken ct) =>
        {
            if (ctx.Items.TryGetValue(Guards.UserItemKey, out var uObj) && uObj is UserAuthService.UserPrincipal p
                && !string.Equals(p.Role, "admin", StringComparison.OrdinalIgnoreCase))
                return Wire.Error(403, ApiErrorError.Forbidden, "This action requires an admin role.");
            return Results.Json(new { users = await users.ListUsersAsync(ct) }, CrewProfileService.WebJson);
        });

        app.MapPatch("/api/users/{id}", async (string id, HttpContext ctx, HttpRequest req, UserAuthService users, CancellationToken ct) =>
        {
            string? actorId = ctx.Items.TryGetValue(Guards.UserItemKey, out var uObj) && uObj is UserAuthService.UserPrincipal p ? p.UserId : null;
            if (ctx.Items.TryGetValue(Guards.UserItemKey, out var _) && uObj is UserAuthService.UserPrincipal pr
                && !string.Equals(pr.Role, "admin", StringComparison.OrdinalIgnoreCase))
                return Wire.Error(403, ApiErrorError.Forbidden, "This action requires an admin role.");
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var role = body?["role"]?.GetValue<string>();
            bool? disabled = body?["disabled"] is System.Text.Json.Nodes.JsonValue dv && dv.TryGetValue<bool>(out var dbVal) ? dbVal : null;
            var r = await users.UpdateUserAsync(actorId, id, role, disabled, ct);
            return r.Ok
                ? Results.Json(new { ok = true, user = r.User }, CrewProfileService.WebJson)
                : Wire.Error(r.StatusCode, Wire.ParseEnum<ApiErrorError>(r.Code), r.Message);
        });

        // --- projects ---
        app.MapGet("/api/projects", async (ProjectService p, CancellationToken ct) => Wire.Json(new ProjectList { Projects = await p.ListAsync(ct) }));
        app.MapGet("/api/projects/{id}", async (string id, ProjectService p, CancellationToken ct) =>
            await p.FindAsync(id, ct) is { } row ? Wire.Json(ProjectService.ToContract(row)) : Wire.NotFound($"project {id}"));
        app.MapPost("/api/projects", async (HttpRequest req, ProjectService p, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<OpenProjectRequest>(req);
            if (body.Problem is not null) return body.Problem;
            var (project, problem) = await p.AddAsync(body.Value!.Folder, ct);
            return project is not null ? Wire.Json(project) : Wire.Error(403, ApiErrorError.Forbidden, "This folder cannot be a project: " + problem);
        });
        app.MapPost("/api/projects/demo", async (ProjectService p, CancellationToken ct) => Wire.Json(await p.AddDemoAsync(ct)));
        app.MapGet("/api/projects/{id}/files", async (string id, HttpRequest req, ProjectService p, MentionService mentions, CancellationToken ct) =>
        {
            if (await p.FindAsync(id, ct) is not { } row) return Wire.NotFound($"project {id}");
            if (req.Query.TryGetValue("query", out var q))
            {
                var limit = int.TryParse(req.Query["limit"], out var lim) ? lim : MentionService.DefaultSearchLimit;
                return Wire.Json(mentions.Search(row.Folder, q.ToString(), limit));
            }
            return Wire.Json(new ProjectFileList { Files = ProjectService.Files(row.Folder) });
        });
        // Real project file operations (Part C): PathGuard-enforced, secret-blocked, for approved edits and Monaco screens.
        app.MapGet("/api/projects/{id}/files/list", async (string id, string? path, ProjectService p, ProjectFilesService pf, CancellationToken ct) =>
        {
            if (await p.FindAsync(id, ct) is not { } row) return Wire.NotFound($"project {id}");
            var r = pf.List(row.Folder, path);
            return r.Ok ? Results.Json(r.Body, statusCode: r.StatusCode) : Wire.Error(r.StatusCode, Wire.ParseEnum<ApiErrorError>(r.Code ?? "denied"), r.Message ?? "Denied.");
        });
        app.MapGet("/api/projects/{id}/files/read", async (string id, string? path, ProjectService p, ProjectFilesService pf, CancellationToken ct) =>
        {
            if (await p.FindAsync(id, ct) is not { } row) return Wire.NotFound($"project {id}");
            var r = pf.Read(row.Folder, path);
            return r.Ok ? Results.Json(r.Body, statusCode: r.StatusCode) : Wire.Error(r.StatusCode, Wire.ParseEnum<ApiErrorError>(r.Code ?? "denied"), r.Message ?? "Denied.");
        });
        app.MapPut("/api/projects/{id}/files/write", async (string id, HttpRequest req, ProjectService p, ProjectFilesService pf, CancellationToken ct) =>
        {
            if (await p.FindAsync(id, ct) is not { } row) return Wire.NotFound($"project {id}");
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var r = pf.Write(row.Folder, body?["path"]?.GetValue<string>(), body?["content"]?.GetValue<string>());
            return r.Ok ? Results.Json(r.Body, statusCode: r.StatusCode) : Wire.Error(r.StatusCode, Wire.ParseEnum<ApiErrorError>(r.Code ?? "denied"), r.Message ?? "Denied.");
        });
        app.MapPost("/api/projects/{id}/files/rename", async (string id, HttpRequest req, ProjectService p, ProjectFilesService pf, CancellationToken ct) =>
        {
            if (await p.FindAsync(id, ct) is not { } row) return Wire.NotFound($"project {id}");
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var r = pf.MoveOrRename(row.Folder, body?["path"]?.GetValue<string>(), body?["newPath"]?.GetValue<string>(), body?["overwrite"]?.GetValue<bool>() == true);
            return r.Ok ? Results.Json(r.Body, statusCode: r.StatusCode) : Wire.Error(r.StatusCode, Wire.ParseEnum<ApiErrorError>(r.Code ?? "denied"), r.Message ?? "Denied.");
        });
        app.MapPost("/api/projects/{id}/files/move", async (string id, HttpRequest req, ProjectService p, ProjectFilesService pf, CancellationToken ct) =>
        {
            if (await p.FindAsync(id, ct) is not { } row) return Wire.NotFound($"project {id}");
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var r = pf.MoveOrRename(row.Folder, body?["source"]?.GetValue<string>(), body?["destination"]?.GetValue<string>(), body?["overwrite"]?.GetValue<bool>() == true);
            return r.Ok ? Results.Json(r.Body, statusCode: r.StatusCode) : Wire.Error(r.StatusCode, Wire.ParseEnum<ApiErrorError>(r.Code ?? "denied"), r.Message ?? "Denied.");
        });
        app.MapDelete("/api/projects/{id}/files", async (string id, string? path, ProjectService p, ProjectFilesService pf, CancellationToken ct) =>
        {
            if (await p.FindAsync(id, ct) is not { } row) return Wire.NotFound($"project {id}");
            var r = pf.Delete(row.Folder, path);
            return r.Ok ? Results.Json(r.Body, statusCode: r.StatusCode) : Wire.Error(r.StatusCode, Wire.ParseEnum<ApiErrorError>(r.Code ?? "denied"), r.Message ?? "Denied.");
        });
        app.MapGet("/api/projects/{id}/notes", async (string id, ProjectService p, ProjectNotesService notes, CancellationToken ct) =>
        {
            if (await p.FindAsync(id, ct) is not { } row) return Wire.NotFound($"project {id}");
            var (result, problem) = notes.Read(row.Folder);
            return result is not null ? Wire.Json(result) : Wire.Error(403, ApiErrorError.Forbidden, problem ?? "Cannot read KREVU.md.");
        });
        app.MapPut("/api/projects/{id}/notes", async (string id, HttpRequest req, ProjectService p, ProjectNotesService notes, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<SaveProjectNotesRequest>(req);
            if (body.Problem is not null) return body.Problem;
            if (await p.FindAsync(id, ct) is not { } row) return Wire.NotFound($"project {id}");
            var (result, problem) = await notes.SaveAsync(row.Folder, body.Value!.Content, ct);
            return result is not null ? Wire.Json(result) : Wire.Error(403, ApiErrorError.Forbidden, problem ?? "Cannot save KREVU.md.");
        });
        app.MapPost("/api/projects/{id}/notes/draft", async (string id, ProjectService p, ProjectNotesService notes, CancellationToken ct) =>
        {
            if (await p.FindAsync(id, ct) is not { } row) return Wire.NotFound($"project {id}");
            var (draft, problem) = await notes.DraftAsync(row.Id, ct);
            return draft is not null ? Wire.Json(draft) : Wire.Error(503, ApiErrorError.Internal, problem ?? "Could not draft project notes.");
        });

        // --- chats ---
        app.MapGet("/api/chats", async (ChatService c, CancellationToken ct) => Wire.Json(new ChatList { Chats = await c.ListAsync(ct) }));
        app.MapPost("/api/chats", async (HttpRequest req, ChatService c, ProjectService p, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<CreateChatRequest>(req);
            if (body.Problem is not null) return body.Problem;
            if (await p.FindAsync(body.Value!.ProjectId, ct) is null) return Wire.NotFound($"project {body.Value.ProjectId}");
            return Wire.Json(await c.CreateAsync(body.Value.ProjectId, body.Value.Prompt, ct));
        });
        app.MapGet("/api/chats/{id}", async (string id, ChatService c, CancellationToken ct) =>
            await c.FindAsync(id, ct) is { RemovedAt: null } row ? Wire.Json(await c.ToContractAsync(row, ct)) : Wire.NotFound($"chat {id}"));
        // Rename, pin, archive, remove and restore. A removed chat can still be patched (restored).
        app.MapPatch("/api/chats/{id}", async (string id, HttpRequest req, ChatService c, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<ChatPatch>(req);
            if (body.Problem is not null) return body.Problem;
            if (await c.FindAsync(id, ct) is not { } row) return Wire.NotFound($"chat {id}");
            await c.PatchAsync(row, body.Value!, ct);
            return Wire.Json(await c.ToContractAsync(row, ct));
        });
        app.MapPost("/api/chats/{id}/messages", async (string id, HttpRequest req, ChatService c, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<AppendMessageRequest>(req);
            if (body.Problem is not null) return body.Problem;
            if (await c.FindAsync(id, ct) is not { } row) return Wire.NotFound($"chat {id}");
            await c.AppendAsync(row, body.Value!.Role, body.Value.Text, ct);
            return Wire.Json(await c.ToContractAsync(row, ct));
        });

        // --- attachments ---
        app.MapPost("/api/attachments", async (HttpRequest req, AttachmentService atts, CancellationToken ct) =>
        {
            if (!req.HasFormContentType)
                return Wire.Error(400, ApiErrorError.InvalidBody, "Upload attachments as multipart/form-data.");
            var form = await req.ReadFormAsync(ct);
            var file = form.Files["file"] ?? form.Files.FirstOrDefault();
            if (file is null)
                return Wire.Error(400, ApiErrorError.InvalidBody, "No file was uploaded.");
            await using var stream = file.OpenReadStream();
            var (att, problem) = await atts.StageAsync(file.FileName, stream, file.Length, ct);
            return att is not null ? Wire.Json(att) : Wire.Error(400, ApiErrorError.InvalidBody, problem ?? "Could not attach file.");
        });

        // --- runs ---
        app.MapPost("/api/runs", async (HttpRequest req, RunService runs, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<StartRunRequest>(req);
            if (body.Problem is not null) return body.Problem;
            var (result, problem) = await runs.StartAsync(body.Value!, ct);
            return problem ?? Wire.Json(result!);
        });
        app.MapGet("/api/runs", async (RunService runs, CancellationToken ct) => Wire.Json(new RunList { Runs = await runs.ListAsync(ct) }));
        app.MapGet("/api/runs/{id}", async (string id, RunService runs, CancellationToken ct) =>
            await runs.FindAsync(id, ct) is { } row ? Wire.Json(RunService.ToContract(row)) : Wire.NotFound($"run {id}"));
        // Phase 6: where a run's time, calls and money went, and its ToolAudit, redacted (docs/tracing.md).
        app.MapGet("/api/runs/{id}/trace", async (string id, TraceService traces, CancellationToken ct) =>
            await traces.TraceAsync(id, ct) is { } trace ? Wire.Json(trace) : Wire.NotFound($"run {id}"));
        // Phase 7: a run's files (the visual check's screenshots), by Krevu's own ID, only that run's, and only for the web
        // app: the X-Krevu-Client header cannot be sent cross-origin without CORS, which allows Krevu's own origins only,
        // and a bare <img src> from another page carries no header. Anything else is not found.
        app.MapGet("/api/runs/{id}/files/{fileId}", (string id, string fileId, HttpRequest req, Krevu.Api.Mcp.RunFiles files) =>
        {
            if (req.Headers["X-Krevu-Client"] != "web")
                return Wire.Error(403, ApiErrorError.Forbidden, "Run files are served to the Krevu web app only.");
            return files.PathOf(id, fileId) is { } full
                ? Results.File(full, Krevu.Api.Mcp.RunFiles.MimeOf(full), enableRangeProcessing: false)
                : Wire.NotFound($"file {fileId} of run {id}");
        });
        app.MapGet("/api/runs/{id}/audit", async (string id, TraceService traces, CancellationToken ct) =>
            await traces.AuditAsync(id, ct) is { } audit ? Wire.Json(audit) : Wire.NotFound($"run {id}"));
        app.MapGet("/api/runs/{id}/events", async (string id, int? afterSeq, KrevuDb db, RunService runs, CancellationToken ct) =>
            await runs.FindAsync(id, ct) is null
                ? Wire.NotFound($"run {id}")
                : Wire.Json(new EventList { Events = await EventHub.ReadAsync(db, id, Math.Max(0, afterSeq ?? 0), ct) }));
        app.MapPost("/api/runs/{id}/gates/{gateId}", async (string id, string gateId, HttpRequest req, RunService runs, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<ResolveGateRequest>(req);
            return body.Problem ?? await runs.ResolveGateAsync(id, gateId, body.Value!, ct);
        });
        app.MapPost("/api/runs/{id}/stop", async (string id, RunService runs, CancellationToken ct) => await runs.StopAsync(id, ct));
        app.MapGet("/api/runs/{id}/project-map", async (string id, RunService runs, KrevuOptions opt, CancellationToken ct) =>
        {
            if (await runs.FindAsync(id, ct) is null) return Wire.NotFound($"run {id}");
            var mapPath = Path.Combine(opt.DataDir, "run-files", id, "project-map.md");
            if (!File.Exists(mapPath)) return Results.Json(new { exists = false, content = "" });
            return Results.Json(new { exists = true, content = await File.ReadAllTextAsync(mapPath, ct) });
        });
        app.MapPost("/api/runs/{id}/project-map/save-notes", async (string id, RunService runs, ProjectService projects, ProjectNotesService notes, KrevuOptions opt, CancellationToken ct) =>
        {
            if (await runs.FindAsync(id, ct) is not { } run) return Wire.NotFound($"run {id}");
            if (await projects.FindAsync(run.ProjectId, ct) is not { } project) return Wire.NotFound($"project {run.ProjectId}");
            var mapPath = Path.Combine(opt.DataDir, "run-files", id, "project-map.md");
            if (!File.Exists(mapPath)) return Wire.NotFound("project-map");
            var content = await File.ReadAllTextAsync(mapPath, ct);
            var (saved, problem) = await notes.SaveAsync(project.Folder, content, ct);
            return saved is not null ? Wire.Json(saved) : Wire.Error(403, ApiErrorError.Forbidden, problem ?? "Cannot save KREVU.md.");
        });
        app.Map("/api/runs/{id}/stream", Stream);
        app.MapPost("/api/runs/{id}/pause", (string id, RunService runs, CancellationToken ct) => runs.PauseAsync(id, true, ct));
        app.MapPost("/api/runs/{id}/continue", (string id, RunService runs, CancellationToken ct) => runs.PauseAsync(id, false, ct));
        app.MapPost("/api/runs/{id}/recover", (string id, RunService runs, CancellationToken ct) => runs.RecoverAsync(id, ct));
        app.MapPost("/api/runs/{id}/cap", async (string id, HttpRequest req, RunService runs, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<RaiseCapRequest>(req);
            return body.Problem ?? await runs.RaiseCapAsync(id, body.Value!.By, ct);
        });
        // The heal loop: stop it (the run hands back), or one more attempt with a hint after a hand-back.
        app.MapPost("/api/runs/{id}/heal/stop", (string id, RunService runs, CancellationToken ct) => runs.StopHealingAsync(id, ct));
        app.MapPost("/api/runs/{id}/heal/retry", async (string id, HttpRequest req, RunService runs, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<RetryWithHintRequest>(req);
            return body.Problem ?? await runs.RetryWithHintAsync(id, body.Value!.Hint, ct);
        });

        // --- embedded IDE reverse proxy, sync, and gated completion ---
        app.MapPost("/api/runs/{id}/ide/session", async (string id, RunService runs, ProjectService projects, IdeProxy ide, CancellationToken ct) =>
        {
            if (await runs.FindAsync(id, ct) is not { } run) return Wire.NotFound($"run {id}");
            if (await projects.FindAsync(run.ProjectId, ct) is not { } project) return Wire.NotFound($"project {run.ProjectId}");
            return await ide.StartSessionAsync(id, project.Folder, ct);
        });
        app.MapPost("/api/runs/{id}/ide/complete", async (HttpContext ctx, string id, IdeProxy ide, IdeCompletionService completion, CancellationToken ct) =>
        {
            if (ide.AuthorizeRequest(ctx, id) is { } authProblem) return authProblem;
            IdeCompleteRequest? req;
            try { req = await System.Text.Json.JsonSerializer.DeserializeAsync<IdeCompleteRequest>(ctx.Request.Body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }, ct); }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var outcome = await completion.CompleteAsync(id, req ?? new IdeCompleteRequest(null, null), ct);
            return Results.Json(outcome.Body, statusCode: outcome.StatusCode);
        });
        app.MapPost("/api/runs/{id}/ide/state", async (HttpContext ctx, string id, IdeProxy ide, IdeSyncService sync, CancellationToken ct) =>
        {
            if (ide.AuthorizeRequest(ctx, id) is { } authProblem) return authProblem;
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(ctx.Request.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var dirty = body?["dirty"]?.AsArray().Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? [];
            var saved = body?["saved"]?.AsArray().Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? [];
            var recorded = await sync.ApplyIdeStateAsync(id, dirty, saved, ct);
            return Results.Json(new { ok = true, saved = recorded });
        });
        app.MapGet("/api/runs/{id}/ide/state", async (HttpContext ctx, string id, RunService runs, IdeProxy ide, IdeSyncService sync, CancellationToken ct) =>
        {
            if (ctx.Request.Headers["X-Krevu-Client"] != "web" && ide.AuthorizeRequest(ctx, id) is { } authProblem)
                return authProblem;
            if (await runs.FindAsync(id, ct) is null) return Wire.NotFound($"run {id}");
            return Results.Json(sync.GetSnapshot(id));
        });
        app.Map("/api/runs/{id}/ide/{**rest}", (HttpContext ctx, string id, string? rest, IdeProxy ide) =>
            ide.HandleAsync(ctx, id, rest));

        // --- live sandbox preview proxy, snapshots, rewind, and post-export undo (Part C) ---
        app.MapPost("/api/runs/{id}/preview/session", async (string id, RunService runs, ProjectService projects, PreviewHostService previewHost, CancellationToken ct) =>
        {
            if (await runs.FindAsync(id, ct) is not { } run) return Wire.NotFound($"run {id}");
            if (await projects.FindAsync(run.ProjectId, ct) is not { } project) return Wire.NotFound($"project {run.ProjectId}");
            try
            {
                var info = await previewHost.StartAsync(id, project.Folder, run.Phase is "done" or "failed", ct);
                return Results.Json(new
                {
                    url = info.IframeUrl,
                    windowUrl = info.WindowUrl,
                    previewToken = info.PreviewToken,
                    port = info.ContainerPort,
                    hostPort = info.HostPort,
                    containerName = info.ContainerName,
                }, CrewProfileService.WebJson);
            }
            catch (Krevu.Api.Sandbox.SandboxException ex)
            {
                return Wire.Error(ex.Code == "not_found" ? 404 : 400, ApiErrorError.InvalidBody, ex.Message);
            }
        });
        app.MapPost("/api/runs/{id}/preview/stop", async (string id, RunService runs, PreviewHostService previewHost, CancellationToken ct) =>
        {
            if (await runs.FindAsync(id, ct) is null) return Wire.NotFound($"run {id}");
            await previewHost.StopAsync(id, ct);
            return Results.Json(new { ok = true }, CrewProfileService.WebJson);
        });
        app.Map("/api/runs/{id}/preview/{**rest}", (HttpContext ctx, string id, string? rest, IdeProxy ide) =>
            ide.HandlePreviewAsync(ctx, id, rest));
        app.MapGet("/api/runs/{id}/snapshots", async (string id, RunService runs, SnapshotStore snaps, CancellationToken ct) =>
            await runs.FindAsync(id, ct) is null ? Wire.NotFound($"run {id}") : Results.Json(new { snapshots = snaps.List(id) }));
        app.MapPost("/api/runs/{id}/rewind", async (string id, HttpRequest req, RunService runs, ProjectService projects, SnapshotStore snaps, CancellationToken ct) =>
        {
            if (await runs.FindAsync(id, ct) is not { } run) return Wire.NotFound($"run {id}");
            if (await projects.FindAsync(run.ProjectId, ct) is not { } project) return Wire.NotFound($"project {run.ProjectId}");
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var r = await snaps.RewindAsync(id, project.Folder, body?["snapshotId"]?.GetValue<string>() ?? "", ct);
            return r.Ok ? Results.Json(new { ok = true, restored = r.Restored }) : Wire.Error(r.StatusCode, Wire.ParseEnum<ApiErrorError>(r.Code ?? "invalid_body"), r.Message ?? "Rewind failed.");
        });
        app.MapPost("/api/runs/{id}/undo", (string id, RunService runs, CancellationToken ct) =>
            runs.UndoAsync(id, ct));

        app.MapPost("/api/runs/{id}/exec", async (string id, HttpRequest req, KrevuDb db, RunService runs, ProjectService projects,
            Sandbox.SandboxService sandbox, TimeProvider time, CancellationToken ct) =>
        {
            if (await runs.FindAsync(id, ct) is not { } run) return Wire.NotFound($"run {id}");
            if (await projects.FindAsync(run.ProjectId, ct) is not { } project) return Wire.NotFound($"project {run.ProjectId}");
            if (RunState.Finished.Contains(run.Phase))
                return Wire.Error(409, ApiErrorError.Conflict, "This run has ended and its sandbox container was closed.");

            System.Text.Json.Nodes.JsonObject? body;
            if (req.ContentLength is null or 0) body = new System.Text.Json.Nodes.JsonObject();
            else
            {
                try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
                catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            }

            var action = (body?["action"]?.GetValue<string>() ?? "test").Trim().ToLowerInvariant();
            var custom = body?["command"]?.GetValue<string>()?.Trim();
            if (action is not ("test" or "check" or "custom"))
                return Wire.Error(400, ApiErrorError.InvalidBody, "Unknown action: use test, check, or custom.");
            if (action == "custom" && string.IsNullOrWhiteSpace(custom))
                return Wire.Error(400, ApiErrorError.InvalidBody, "Enter a command to run.");
            if (custom is { Length: > 0 } && (custom.Length > 500 || custom.Any(c => c < ' ')))
                return Wire.Error(400, ApiErrorError.InvalidBody, "Command is too long or contains control characters.");
            if (action == "custom" && WorkTools.Denied(custom!) is { } deniedWhy)
                return Wire.Error(403, ApiErrorError.Forbidden, $"The command was refused: {deniedWhy}.");

            try
            {
                var spec = await sandbox.EnsureAsync(id, project.Folder, ct);
                string? cmd = action switch
                {
                    "test" => spec.Test,
                    "check" => spec.Check,
                    "custom" => custom,
                    _ => null,
                };
                if (string.IsNullOrWhiteSpace(cmd))
                    return Wire.Error(400, ApiErrorError.InvalidBody, $"No {action} command was detected for this project.");
                if (cmd.Length > 500 || cmd.Any(c => c < ' '))
                    return Wire.Error(400, ApiErrorError.InvalidBody, "Command is too long or contains control characters.");

                var res = await sandbox.ExecAsync(id, cmd, timeout: TimeSpan.FromSeconds(120), network: false, ct: ct);
                db.ToolAudit.Add(new ToolAuditRow
                {
                    At = Clock.Now(time),
                    RunId = id,
                    RequestId = Wire.NewId("exec"),
                    Agent = "user",
                    Tool = "console.exec",
                    ArgumentsJson = new System.Text.Json.Nodes.JsonObject { ["action"] = action, ["commandSize"] = cmd.Length }.ToJsonString(),
                    Decision = "allowed",
                    Reason = "User ran command from Output console.",
                    ResultSummary = $"exit {res.ExitCode} ({res.DurationMs} ms)",
                });
                await db.SaveChangesAsync(ct);

                return Results.Json(new
                {
                    ok = res.ExitCode == 0 && !res.TimedOut,
                    command = cmd,
                    exitCode = res.ExitCode,
                    timedOut = res.TimedOut,
                    durationMs = res.DurationMs,
                    stdout = SecretMask.Text(res.Stdout),
                    stderr = SecretMask.Text(res.Stderr),
                });
            }
            catch (Sandbox.SandboxException e)
            {
                return e.Code switch
                {
                    "not_found" => Wire.NotFound(e.Message),
                    "denied" => Wire.Error(403, ApiErrorError.Forbidden, e.Message),
                    _ => Wire.Error(409, ApiErrorError.Conflict, e.Message),
                };
            }
        });

        // --- settings and secrets ---
        app.MapGet("/api/templates", async (TemplateService templates, CancellationToken ct) =>
            Wire.Json(await templates.ListAsync(ct)));
        app.MapPost("/api/templates", async (HttpRequest req, TemplateService templates, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<SaveTaskTemplateRequest>(req);
            if (body.Problem is not null) return body.Problem;
            var (created, problem) = await templates.CreateAsync(body.Value!, ct);
            return created is not null ? Wire.Json(created) : Wire.Error(400, ApiErrorError.InvalidBody, problem ?? "Invalid template.");
        });
        app.MapPut("/api/templates/{id}", async (string id, HttpRequest req, TemplateService templates, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<SaveTaskTemplateRequest>(req);
            if (body.Problem is not null) return body.Problem;
            var (updated, problem, notFound) = await templates.UpdateAsync(id, body.Value!, ct);
            if (notFound) return Wire.NotFound($"template {id}");
            return updated is not null ? Wire.Json(updated) : Wire.Error(400, ApiErrorError.InvalidBody, problem ?? "Invalid template.");
        });
        app.MapDelete("/api/templates/{id}", async (string id, TemplateService templates, CancellationToken ct) =>
        {
            var (removed, problem) = await templates.DeleteAsync(id, ct);
            if (problem is not null) return Wire.Error(400, ApiErrorError.InvalidBody, problem);
            return removed ? Results.NoContent() : Wire.NotFound($"template {id}");
        });

        // Approval rules are managed ONLY through Settings endpoints (never from worker/internal calls).
        app.MapGet("/api/approval-rules", async (string? projectId, ApprovalRuleService rules, CancellationToken ct) =>
            Wire.Json(await rules.ListAsync(projectId, ct)));
        app.MapPost("/api/approval-rules", async (HttpRequest req, ApprovalRuleService rules, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<SaveApprovalRuleRequest>(req);
            if (body.Problem is not null) return body.Problem;
            var (created, problem) = await rules.CreateAsync(body.Value!, ct);
            return created is not null ? Wire.Json(created) : Wire.Error(400, ApiErrorError.InvalidBody, problem ?? "Invalid approval rule.");
        });
        app.MapPut("/api/approval-rules/{id}", async (string id, HttpRequest req, ApprovalRuleService rules, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<SaveApprovalRuleRequest>(req);
            if (body.Problem is not null) return body.Problem;
            var (updated, problem, notFound) = await rules.UpdateAsync(id, body.Value!, ct);
            if (notFound) return Wire.NotFound($"approval rule {id}");
            return updated is not null ? Wire.Json(updated) : Wire.Error(400, ApiErrorError.InvalidBody, problem ?? "Invalid approval rule.");
        });
        app.MapDelete("/api/approval-rules/{id}", async (string id, ApprovalRuleService rules, CancellationToken ct) =>
            await rules.DeleteAsync(id, ct) ? Results.NoContent() : Wire.NotFound($"approval rule {id}"));

        app.MapGet("/api/settings", async (SettingsStore s, CancellationToken ct) => Wire.Json(await s.ViewAsync(await s.GetAsync(ct), ct)));
        app.MapPatch("/api/settings", async (HttpRequest req, SettingsStore s, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<SettingsPatch>(req);
            return body.Problem ?? Wire.Json(await s.ViewAsync(await s.PatchAsync(body.Value!, ct), ct));
        });
        app.MapGet("/api/learning", async (ApprovalLearningService learning, CancellationToken ct) =>
            Results.Json(new { outcomes = await learning.ListAsync(ct) }));
        app.MapDelete("/api/learning", async (ApprovalLearningService learning, CancellationToken ct) =>
        {
            await learning.ClearAsync(ct);
            return Results.NoContent();
        });
        app.MapGet("/api/settings/hooks", async (HookService hooks, CancellationToken ct) =>
            Results.Json(new { hooks = await hooks.ListAsync(ct) }));
        app.MapPost("/api/settings/hooks", async (HttpRequest req, HookService hooks, CancellationToken ct) =>
        {
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var (created, problem) = await hooks.CreateAsync(body?["phase"]?.GetValue<string>(), body?["toolPattern"]?.GetValue<string>(), body?["command"]?.GetValue<string>(), ct);
            return created is not null ? Results.Json(created) : Wire.Error(400, ApiErrorError.InvalidBody, problem ?? "Invalid hook.");
        });
        app.MapDelete("/api/settings/hooks/{id}", async (string id, HookService hooks, CancellationToken ct) =>
            await hooks.DeleteAsync(id, ct) ? Results.NoContent() : Wire.NotFound($"hook {id}"));

        app.MapGet("/api/crew", (CrewProfileService crew) =>
        {
            var profile = crew.Current();
            var builtIn = crew.BuiltInProfile();
            return Results.Json(new { profile, builtIn, diff = crew.ComputeDiff(profile, builtIn) }, CrewProfileService.WebJson);
        });
        app.MapPut("/api/crew", async (HttpRequest req, CrewProfileService crew, CancellationToken ct) =>
        {
            CrewProfileService.CrewProfileDto? dto;
            try
            {
                dto = await System.Text.Json.JsonSerializer.DeserializeAsync<CrewProfileService.CrewProfileDto>(req.Body, CrewProfileService.WebJson, ct);
            }
            catch (System.Text.Json.JsonException)
            {
                return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON for crew profile.");
            }
            if (dto is null) return Wire.Error(400, ApiErrorError.InvalidBody, "Crew profile body is required.");
            var (saved, problem) = crew.Save(dto);
            if (saved is null) return Wire.Error(400, ApiErrorError.InvalidBody, problem ?? "Invalid crew profile.");
            var builtIn = crew.BuiltInProfile();
            return Results.Json(new { profile = saved, builtIn, diff = crew.ComputeDiff(saved, builtIn) }, CrewProfileService.WebJson);
        });
        app.MapPost("/api/crew/reset", (CrewProfileService crew) =>
        {
            var builtIn = crew.ResetToBuiltIn();
            return Results.Json(new { profile = builtIn, builtIn, diff = crew.ComputeDiff(builtIn, builtIn) }, CrewProfileService.WebJson);
        });
        app.MapPost("/api/crew/dry-run", async (HttpRequest req, CrewProfileService crew, CancellationToken ct) =>
        {
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var prompt = body?["prompt"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(prompt)) return Wire.Error(400, ApiErrorError.InvalidBody, "Dry run needs a non-empty prompt.");
            return Results.Json(crew.DryRun(prompt), CrewProfileService.WebJson);
        });
        app.MapGet("/api/runs/{id}/crew", async (string id, CrewProfileService crew, CancellationToken ct) =>
            Results.Json(new { runId = id, profileId = await crew.GetRunProfileIdAsync(id, ct) ?? "builtin" }, CrewProfileService.WebJson));

        app.MapPost("/api/data/prune", async (HttpRequest req, SettingsStore store, DataSafetyService dataSafety, CancellationToken ct) =>
        {
            var s = await store.GetAsync(ct);
            int? overrideDays = null;
            if (req.ContentLength is > 0)
            {
                try
                {
                    var node = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject;
                    if (node?["retentionDays"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out var d) && d >= 0)
                        overrideDays = d;
                }
                catch { }
            }
            var days = overrideDays ?? s.RetentionDays ?? 30;
            return Results.Json(await dataSafety.PruneOldRunsAsync(days, ct), CrewProfileService.WebJson);
        });
        app.MapPost("/api/data/backup", (DataSafetyService dataSafety) =>
            Results.Json(dataSafety.CreateBackup(), CrewProfileService.WebJson));

        app.MapGet("/api/vault/skills", (string? q, ReadOnlyTools ro) =>
        {
            var outcome = string.IsNullOrWhiteSpace(q) ? ro.ListSelectedSkills() : ro.SearchSkills(q.Trim());
            if (outcome.Result is null)
                return Results.Json(new { skills = Array.Empty<object>(), error = outcome.Message }, CrewProfileService.WebJson);
            return Results.Json(outcome.Result, CrewProfileService.WebJson);
        });
        app.MapGet("/api/sandbox/status", async (Krevu.Api.Sandbox.SandboxService sb, RunQueueService queue, CancellationToken ct) =>
        {
            var running = await sb.AvailableAsync(ct);
            var containers = running ? await sb.ContainersAsync(ct) : [];
            return Results.Json(new { dockerRunning = running, containers, queuedRuns = queue.QueuedCount }, CrewProfileService.WebJson);
        });
        app.MapPost("/api/sandbox/prune", async (Krevu.Api.Sandbox.SandboxService sb, KrevuDb db, CancellationToken ct) =>
        {
            var running = await sb.AvailableAsync(ct);
            if (!running) return Results.Json(new { dockerRunning = false, removed = 0 }, CrewProfileService.WebJson);
            var activeIds = (await db.Runs.AsNoTracking()
                .Where(r => !RunState.Finished.Contains(r.Phase))
                .Select(r => r.Id)
                .ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            var removed = await sb.PruneStaleAsync(activeIds, ct);
            return Results.Json(new { dockerRunning = true, removed }, CrewProfileService.WebJson);
        });
        app.MapGet("/api/sandbox/detect", async (string projectId, ProjectService projects, CancellationToken ct) =>
        {
            if (await projects.FindAsync(projectId, ct) is not { } project)
                return Wire.NotFound($"project {projectId}");
            if (!Directory.Exists(project.Folder))
                return Wire.Error(404, ApiErrorError.NotFound, "The project folder does not exist.");
            var spec = Krevu.Api.Sandbox.SandboxSpec.Detect(project.Folder);
            return Results.Json(new
            {
                spec.Stack,
                spec.Check,
                spec.Test,
                spec.Install,
                spec.InstallManager,
                spec.InstallProblem,
                spec.HasDependencies,
                spec.Serve,
                spec.Port,
                configJson = spec.ToConfigJson(),
            }, CrewProfileService.WebJson);
        });
        // Write-only: the key goes to the secret store. No endpoint returns it.
        app.MapPut("/api/secrets/model-key", async (HttpRequest req, SettingsStore s, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<StoreModelKeyRequest>(req);
            if (body.Problem is not null) return body.Problem;
            await s.AddModelKeyAsync(body.Value!.Provider, body.Value.Key, ct);
            return Results.NoContent();
        });
        app.MapPost("/api/secrets/model-key/test", async (HttpRequest req, ModelKeyTest test, CancellationToken ct) =>
        {
            var body = req.ContentLength is null or 0 ? new Body<TestModelKeyRequest>(new TestModelKeyRequest(), null) : await Wire.ReadAsync<TestModelKeyRequest>(req);
            if (body.Problem is not null) return body.Problem;
            return Wire.Json(await test.RunAsync(body.Value!, ct));
        });
        app.MapDelete("/api/secrets/model-key/{id}", async (string id, SettingsStore s, CancellationToken ct) =>
            await s.RemoveModelKeyAsync(id, ct) ? Results.NoContent() : Wire.NotFound($"model key {id}"));

        // --- internal (worker only; Guards checks the token first) ---
        app.MapPost("/internal/events", async (HttpRequest req, EventHub hub, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<RunEvent>(req);
            if (body.Problem is not null) return body.Problem;
            var seq = await hub.AppendAsync(body.Value!, ct);
            return seq is { } s ? Wire.Json(new EventAck { Seq = s }) : Wire.NotFound("run for this event");
        });
        app.MapPost("/internal/tool", async (HttpRequest req, KrevuDb db, ToolPolicy policy, RunService runs, ProjectService projects,
            TimeProvider time, CancellationToken ct) =>
        {
            var body = await Wire.ReadAsync<ToolMessage>(req);
            if (body.Problem is not null) return body.Problem;
            if (body.Value is not ToolRequest tr)
                return Wire.Error(400, ApiErrorError.InvalidBody, "The worker sends tool_request here.", ["$.type: expected tool_request"]);
            if (await runs.FindAsync(tr.RunId, ct) is not { } run || await projects.FindAsync(run.ProjectId, ct) is not { } project)
                return Wire.NotFound($"run {tr.RunId}");
            return Wire.Json<ToolResponse>(await policy.HandleAsync(tr, project.Folder, db, time, ct));
        });
        // Read-only fs.list / fs.read for project-level Architect drafting (before any run exists), checked by PathGuard.
        app.MapPost("/internal/project-tool", async (HttpRequest req, ProjectService projects, PathGuard guard, CancellationToken ct) =>
        {
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var projectId = body?["projectId"]?.GetValue<string>();
            var tool = body?["tool"]?.GetValue<string>();
            var args = body?["arguments"] as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
            if (string.IsNullOrEmpty(projectId) || tool is not ("fs.list" or "fs.read" or "fs.search"))
                return Wire.Error(400, ApiErrorError.InvalidBody, "projectId and read-only fs.list/fs.read/fs.search are required.");
            if (await projects.FindAsync(projectId, ct) is not { } project)
                return Wire.NotFound($"project {projectId}");
            if (tool == "fs.search")
            {
                var q = args["query"] is System.Text.Json.Nodes.JsonValue qv && qv.TryGetValue<string>(out var qs) ? qs : null;
                var searchOutcome = ReadOnlyTools.SearchText(project.Folder, q);
                return Wire.Json<ToolResponse>(searchOutcome.Result is not null
                    ? new ToolResult { ContractVersion = Contract.Version, RequestId = "req_draft", RunId = "run_draft0", Result = searchOutcome.Result }
                    : new ToolError { ContractVersion = Contract.Version, RequestId = "req_draft", RunId = "run_draft0", Code = Wire.ParseEnum<ToolErrorCode>(searchOutcome.Code ?? "failed"), Message = searchOutcome.Message ?? "Failed." });
            }
            var rel = args["path"] is System.Text.Json.Nodes.JsonValue pv && pv.TryGetValue<string>(out var ps) ? ps : ".";
            var check = guard.Check(project.Folder, rel);
            if (!check.Inside || check.FullPath is null)
                return Wire.Json<ToolResponse>(new ToolError { ContractVersion = Contract.Version, RequestId = "req_draft", RunId = "run_draft0", Code = ToolErrorCode.Denied, Message = $"{rel}: {check.Reason}" });
            int? IntArg(string k) => args[k] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out var n) ? n : null;
            var outcome = tool == "fs.list"
                ? ReadOnlyTools.FsList(check.FullPath, rel)
                : ReadOnlyTools.FsRead(check.FullPath, rel, IntArg("startLine"), IntArg("endLine"));
            return Wire.Json<ToolResponse>(outcome.Result is not null
                ? new ToolResult { ContractVersion = Contract.Version, RequestId = "req_draft", RunId = "run_draft0", Result = outcome.Result }
                : new ToolError { ContractVersion = Contract.Version, RequestId = "req_draft", RunId = "run_draft0", Code = Wire.ParseEnum<ToolErrorCode>(outcome.Code ?? "failed"), Message = outcome.Message ?? "Failed." });
        });
        app.MapGet("/internal/runs/{id}/user-edits", (string id, IdeSyncService sync) =>
            Results.Json(new { paths = sync.TakeUserEditsForAgent(id) }));
        app.MapPost("/internal/runs/{id}/project-map", async (string id, HttpRequest req, RunService runs, KrevuOptions opt, CancellationToken ct) =>
        {
            if (await runs.FindAsync(id, ct) is null) return Wire.NotFound($"run {id}");
            System.Text.Json.Nodes.JsonObject? body;
            try { body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(req.Body).ReadToEndAsync(ct)) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { return Wire.Error(400, ApiErrorError.InvalidBody, "Invalid JSON."); }
            var md = body?["markdown"]?.GetValue<string>() ?? "";
            if (md.Length > 16 * 1024) md = md[..(16 * 1024)];
            md = Logging.Redactor.Text(SecretMask.Text(md));
            var dir = Path.Combine(opt.DataDir, "run-files", id);
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(Path.Combine(dir, "project-map.md"), md, ct);
            return Results.Json(new { ok = true, bytes = Encoding.UTF8.GetByteCount(md) });
        });
    }

    /// <summary>
    /// WS /api/runs/{id}/stream?afterSeq=n: the stored events after n, then each new one,
    /// one SequencedEvent per text message.
    /// </summary>
    private static async Task Stream(HttpContext ctx, string id, EventHub hub, RunService runs)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            await Wire.Error(400, ApiErrorError.InvalidBody, "This endpoint is a WebSocket.").ExecuteAsync(ctx);
            return;
        }
        if (await runs.FindAsync(id, ctx.RequestAborted) is null)
        {
            await Wire.NotFound($"run {id}").ExecuteAsync(ctx);
            return;
        }
        var afterSeq = int.TryParse(ctx.Request.Query["afterSeq"], out var a) && a > 0 ? a : 0;
        using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
        using var sub = await hub.SubscribeAsync(id, afterSeq, ctx.RequestAborted);
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);

        // The client sends nothing; reading only notices when it goes away.
        var reading = Task.Run(async () =>
        {
            var buf = new byte[256];
            try
            {
                while (socket.State == WebSocketState.Open)
                    if ((await socket.ReceiveAsync(buf, closed.Token)).MessageType == WebSocketMessageType.Close) break;
            }
            catch (Exception) { }
            closed.Cancel();
        });

        try
        {
            foreach (var e in sub.Replay) await Send(socket, e, closed.Token);
            await foreach (var e in sub.Live.ReadAllAsync(closed.Token)) await Send(socket, e, closed.Token);
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); } catch (WebSocketException) { }
        await reading;
    }

    private static Task Send(WebSocket socket, SequencedEvent e, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(KrevuJson.Write(e)), WebSocketMessageType.Text, true, ct);
}
