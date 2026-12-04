using System.Net;
using System.Text.Json.Nodes;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

/// <summary>Phase 5 Step 4: Approve at Gate 2 is refused while a critical finding in an exported file is open and not acknowledged.</summary>
public class Gate2AcknowledgeTests
{
    private const string Critical = "sf_3c1e9a0b7d22";   // open, src/users.ts, in the fixture

    private static async Task<(KrevuFactory F, HttpClient C, string RunId)> AtGate2()
    {
        var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        var w = TestApi.Worker(f, token);
        await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("security.findings.scan", runId)));
        await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("gate.opened", runId, p => { p["gateId"] = "gate_r"; p["kind"] = "review"; })));
        return (f, f.CreateClient(), runId);
    }

    private static Task<HttpResponseMessage> Answer(HttpClient c, string runId, JsonObject body) =>
        c.PostAsync($"/api/runs/{runId}/gates/gate_r", TestApi.Body(body));

    [Fact]
    public async Task ApproveIsRefusedUntilTheCriticalFindingIsAcknowledged()
    {
        var (f, c, runId) = await AtGate2();
        using var _ = f;
        var res = await Answer(c, runId, new JsonObject { ["decision"] = "approve" });
        var body = await res.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains("Acknowledge each critical security finding", body);
        Assert.Contains(Critical, body);
        Assert.DoesNotContain("sf_9f00c2e1aa41", body);                 // fixed: no longer blocks
        Assert.DoesNotContain(f.Worker.Commands, cmd => cmd is ResumeRun);

        // The gate is still open: acknowledging it lets Approve through, and the worker hears which.
        Assert.Equal(HttpStatusCode.NoContent, (await Answer(c, runId, Ack(Critical, "  The command is a fixed string.  "))).StatusCode);
        var resume = Assert.IsType<ResumeRun>(f.Worker.Commands.Last());
        var a = Assert.Single(resume.Acknowledged!);
        Assert.Equal(Critical, a.Id);
        Assert.Equal("The command is a fixed string.", a.Reason);
    }

    private static JsonObject Ack(string id, string? reason)
    {
        var item = new JsonObject { ["id"] = id };
        if (reason is not null) item["reason"] = reason;
        return new JsonObject { ["decision"] = "approve", ["acknowledged"] = new JsonArray(item) };
    }

    // Phase 6 Step A: each acknowledgement needs a reason of 3 to 200 characters, on one line. The contract refuses most
    // bad reasons when the body is read; a reason of only spaces passes the schema and RunService refuses it.
    [Theory]
    [InlineData(null, "does not follow the contract")]
    [InlineData("", "does not follow the contract")]
    [InlineData("   ", "Say why you accept finding")]
    [InlineData("ok", "does not follow the contract")]
    [InlineData("line one\nline two", "does not follow the contract")]
    public async Task AnAcknowledgementWithoutAGoodReasonIsRefused(string? reason, string says)
    {
        var (f, c, runId) = await AtGate2();
        using var _ = f;
        var res = await Answer(c, runId, Ack(Critical, reason));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains(says, await res.Content.ReadAsStringAsync());
        Assert.DoesNotContain(f.Worker.Commands, cmd => cmd is ResumeRun);
    }

    [Fact]
    public async Task AReasonOver200CharactersIsRefusedAnd200IsAccepted()
    {
        var (f, c, runId) = await AtGate2();
        using var _ = f;
        var res = await Answer(c, runId, Ack(Critical, new string('x', 201)));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("does not follow the contract", await res.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await Answer(c, runId, Ack(Critical, new string('x', 200)))).StatusCode);
    }

    [Fact]
    public async Task ABareIdIsNoLongerAnAcknowledgement()
    {
        var (f, c, runId) = await AtGate2();
        using var _ = f;
        var res = await Answer(c, runId, new JsonObject { ["decision"] = "approve", ["acknowledged"] = new JsonArray(Critical) });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task LeavingTheFileOutNeedsNoAcknowledgement()
    {
        var (f, c, runId) = await AtGate2();
        using var _ = f;
        var res = await Answer(c, runId, new JsonObject { ["decision"] = "approve", ["approvedPaths"] = new JsonArray("src/db.ts") });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
    }

    [Theory]
    [InlineData("reject")]
    [InlineData("edit")]
    public async Task RejectAndRequestChangesStillWork(string decision)
    {
        var (f, c, runId) = await AtGate2();
        using var _ = f;
        Assert.Equal(HttpStatusCode.NoContent, (await Answer(c, runId, new JsonObject { ["decision"] = decision, ["comment"] = "Use execFile." })).StatusCode);
    }
}
