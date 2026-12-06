using System.Net;
using Krevu.Api.Mcp;

namespace Krevu.Api.Tests;

/// <summary>Phase 7 Step 4 and Step 5 test 10: the screenshot endpoint serves only that run's files, by ID, to the web app only.</summary>
public class RunFilesEndpointTests
{
    private static readonly byte[] Png = Convert.FromHexString("89504E470D0A1A0A0000000D4948445200000001000000010806000000" +
        "1F15C4890000000D49444154789C6360000002000154A24F5D0000000049454E44AE426082");

    private static HttpRequestMessage Get(string url, bool header = true, string? origin = null)
    {
        var m = new HttpRequestMessage(HttpMethod.Get, url);
        if (header) m.Headers.Add("X-Krevu-Client", "web");
        if (origin is not null) m.Headers.Add("Origin", origin);
        return m;
    }

    [Fact]
    public async Task ARunsScreenshotIsServedByItsIdAndNothingElseIs()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var (_, _, runId) = await TestApi.StartRun(f);
        var (_, _, otherRun) = await TestApi.StartRun(f);
        var files = f.Service<RunFiles>();
        var id = await files.SaveAsync(runId, Png, "image/png");
        var others = await files.SaveAsync(otherRun, Png, "image/png");

        var ok = await c.SendAsync(Get($"/api/runs/{runId}/files/{id}"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("image/png", ok.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Png, await ok.Content.ReadAsByteArrayAsync());

        // Without the web app's header (a bare <img src> from any page): refused.
        Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(Get($"/api/runs/{runId}/files/{id}", header: false))).StatusCode);
        // From an origin that may not use the API: refused before the endpoint.
        Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(Get($"/api/runs/{runId}/files/{id}", origin: "http://evil.example"))).StatusCode);
        // Another run's file through this run, a made-up ID, traversal, and a database file: not found.
        foreach (var bad in new[]
        {
            $"/api/runs/{runId}/files/{others}", $"/api/runs/{runId}/files/f_00000000000000000000.png",
            $"/api/runs/{runId}/files/..%2F..%2Fkrevu.db", $"/api/runs/{runId}/files/%2E%2E%5Ckrevu.db",
            $"/api/runs/..%2F{runId}/files/{id}", $"/api/runs/{runId}/files/krevu.db",
        })
            Assert.Equal(HttpStatusCode.NotFound, (await c.SendAsync(Get(bad))).StatusCode);
        // The other run serves its own.
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(Get($"/api/runs/{otherRun}/files/{others}"))).StatusCode);
    }
}
