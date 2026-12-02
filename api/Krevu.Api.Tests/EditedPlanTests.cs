using System.Net;
using System.Text.Json.Nodes;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

/// <summary>Step 6: an edited plan sent to the API is checked with the same rules as the Architect's.</summary>
public class EditedPlanTests
{
    private static JsonObject Plan(Action<JsonObject>? change = null)
    {
        var p = JsonNode.Parse(File.ReadAllText(Path.Combine(TestApi.FixturesDir, "plan", "plan.json")))!.AsObject();
        change?.Invoke(p);
        return p;
    }

    private static async Task<(KrevuFactory F, HttpClient C, string RunId)> AtGate()
    {
        var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        await TestApi.Worker(f, token).PostAsync("/internal/events", TestApi.Body(TestApi.Event("gate.opened", runId, p => p["gateId"] = "gate_p")));
        return (f, f.CreateClient(), runId);
    }

    private static Task<HttpResponseMessage> Edit(HttpClient c, string runId, JsonObject plan) =>
        c.PostAsync($"/api/runs/{runId}/gates/gate_p", TestApi.Body(new JsonObject { ["decision"] = "edit", ["editedPlan"] = plan }));

    [Fact]
    public async Task AValidEditedPlanGoesToTheWorker()
    {
        var (f, c, runId) = await AtGate();
        using var _ = f;
        Assert.Equal(HttpStatusCode.NoContent, (await Edit(c, runId, Plan())).StatusCode);
        var resume = Assert.IsType<ResumeRun>(f.Worker.Commands.Last());
        Assert.Equal(GateDecision.Edit, resume.Decision);
        Assert.NotNull(resume.EditedPlan);
    }

    [Theory]
    [InlineData("parallel")]
    [InlineData("cycle")]
    [InlineData("escape")]
    [InlineData("backslash")]
    [InlineData("missing")]
    public async Task AnInvalidEditedPlanIsRefusedWithAClearMessage(string kind)
    {
        var (f, c, runId) = await AtGate();
        using var _ = f;
        var tasks = Plan()["tasks"]!.AsArray();
        var plan = Plan(p =>
        {
            var t = p["tasks"]!.AsArray();
            switch (kind)
            {
                case "parallel": t[1]!["filesAllowed"] = new JsonArray(t[0]!["filesAllowed"]![0]!.DeepClone()); break;
                case "cycle": t[0]!["dependsOn"] = new JsonArray((string)t[^1]!["id"]!); break;
                case "escape": t[0]!["filesAllowed"] = new JsonArray("../../evil.ts"); break;
                case "backslash": t[0]!["filesAllowed"] = new JsonArray("src\\db.ts"); break;
                case "missing": t[0]!.AsObject().Remove("acceptance"); break;
            }
        });
        var res = await Edit(c, runId, plan);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("invalid_body", body);
        if (kind is "escape" or "backslash") Assert.Contains("Your edited plan was refused", body);
        Assert.DoesNotContain(f.Worker.Commands, cmd => cmd is ResumeRun);
        // The gate is still open: the person can try again.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsync($"/api/runs/{runId}/gates/gate_p", TestApi.Body("""{"decision":"approve"}"""))).StatusCode);
        Assert.True(tasks.Count > 1);
    }
}
