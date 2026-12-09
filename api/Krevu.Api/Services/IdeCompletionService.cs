using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Api.Worker;
using Krevu.Contracts;

namespace Krevu.Api.Services;

public sealed record IdeCompleteRequest(string? Path, string? Prefix, string? Suffix = null, string? LanguageId = null);

public sealed record IdeCompleteWorkerResult(bool Ok, int StatusCode, string? ErrorCode, string? ErrorMessage, string Text, double Cost, int Tokens);

public interface IIdeCompleter
{
    Task<IdeCompleteWorkerResult> CompleteAsync(string runId, IdeCompleteRequest req, double costCap, double spent, CancellationToken ct);
}

public sealed class WorkerIdeCompleter(WorkerLink link, IHttpClientFactory http, ILogger<WorkerIdeCompleter> log) : IIdeCompleter
{
    public async Task<IdeCompleteWorkerResult> CompleteAsync(string runId, IdeCompleteRequest req, double costCap, double spent, CancellationToken ct)
    {
        if (link.State != WorkerState.Running || link.Token is not { } token)
            return new(false, StatusCodes.Status503ServiceUnavailable, "internal", "The worker is not running.", "", 0, 0);

        var payload = new JsonObject
        {
            ["runId"] = runId,
            ["path"] = req.Path ?? "untitled",
            ["prefix"] = req.Prefix ?? "",
            ["suffix"] = req.Suffix ?? "",
            ["languageId"] = req.LanguageId,
            ["costCap"] = costCap,
            ["spent"] = spent,
        }.ToJsonString();

        using var msg = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{link.Port}/ide/complete")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            using var res = await http.CreateClient("worker").SendAsync(msg, cts.Token);
            var text = await res.Content.ReadAsStringAsync(cts.Token);
            var node = JsonNode.Parse(text) as JsonObject;
            if (!res.IsSuccessStatusCode)
            {
                var errCode = node?["error"]?.GetValue<string>() ?? "internal";
                var errMsg = node?["message"]?.GetValue<string>() ?? $"Completion failed (HTTP {(int)res.StatusCode}).";
                return new(false, (int)res.StatusCode, errCode, errMsg, "", 0, 0);
            }
            var completion = node?["text"] is JsonValue tv && tv.TryGetValue<string>(out var s) ? s : "";
            var cost = node?["cost"] is JsonValue cv && cv.TryGetValue<double>(out var d) ? d : 0.0;
            var tokens = node?["tokens"] is JsonValue kv && kv.TryGetValue<int>(out var n) ? n : 0;
            return new(true, StatusCodes.Status200OK, null, null, completion, cost, tokens);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            log.LogWarning("IDE completion call to worker failed: {Message}", e.Message);
            return new(false, StatusCodes.Status503ServiceUnavailable, "internal", "Could not reach the worker for IDE completion.", "", 0, 0);
        }
    }
}

/// <summary>
/// Server-side gate for IDE inline completion: off by default in Settings, cost-checked BEFORE
/// contacting the worker, never leaks keys or secrets, and updates the run's cost ledger.
/// </summary>
public sealed class IdeCompletionService(IServiceScopeFactory scopes, IIdeCompleter completer, EventHub hub)
{
    public sealed record HttpOutcome(int StatusCode, object Body);

    public async Task<HttpOutcome> CompleteAsync(string runId, IdeCompleteRequest req, CancellationToken ct)
    {
        if (req.Prefix is null)
            return new(StatusCodes.Status400BadRequest, new { error = "invalid_body", message = "prefix is required." });

        using var scope = scopes.CreateScope();
        var settings = await scope.ServiceProvider.GetRequiredService<SettingsStore>().GetAsync(ct);
        if (settings.IdeCompletionEnabled != true)
            return new(StatusCodes.Status403Forbidden, new { error = "forbidden", message = "IDE completion is off in Settings." });

        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var run = await db.Runs.FindAsync([runId], ct);
        if (run is null)
            return new(StatusCodes.Status404NotFound, new { error = "not_found", message = $"run {runId} was not found." });

        if (RunState.Finished.Contains(run.Phase))
            return new(StatusCodes.Status409Conflict, new { error = "conflict", message = "The run has already ended." });

        if (run.Cost >= run.CostCap)
            return new(StatusCodes.Status402PaymentRequired, new { error = "cost_cap", message = $"Cost cap ${run.CostCap:F2} reached for this run." });

        var answer = await completer.CompleteAsync(runId, req, run.CostCap, run.Cost, ct);
        if (!answer.Ok)
            return new(answer.StatusCode, new { error = answer.ErrorCode ?? "internal", message = answer.ErrorMessage ?? "Completion failed." });

        var safeText = Logging.Redactor.Text(SecretMask.Text(answer.Text));
        if (answer.Cost > 0 || answer.Tokens > 0)
        {
            var totalCost = Math.Round(run.Cost + answer.Cost, 6);
            var payload = new JsonObject
            {
                ["cost"] = totalCost,
                ["tokens"] = answer.Tokens,
                ["cap"] = run.CostCap,
                ["remaining"] = Math.Round(Math.Max(0.0, run.CostCap - totalCost), 6),
            };
            await hub.AppendAsync(hub.Make("cost.updated", runId, payload), ct);
        }

        return new(StatusCodes.Status200OK, new { text = safeText, cost = answer.Cost, tokens = answer.Tokens });
    }
}
