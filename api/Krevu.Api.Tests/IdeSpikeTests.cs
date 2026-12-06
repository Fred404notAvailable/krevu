using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Krevu.Api.Sandbox;
using Krevu.Contracts;
using Xunit.Abstractions;

namespace Krevu.Api.Tests;

[Trait("Category", "Docker")]
[Collection("ProcessEnvironment")]
public sealed class IdeSpikeTests(ITestOutputHelper output) : IDisposable
{
    private const string SecretKey = "sk-deepseek-IDE-SPIKE-SECRET-42";
    private readonly string? _beforeKey = Environment.GetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY");

    public void Dispose() => Environment.SetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY", _beforeKey);

    private static Dictionary<string, string> HashDirectory(string root)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            map[rel] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
        }
        return map;
    }

    [DockerFact]
    public async Task IdeRunsInIsolatedSandboxProxiedWithTokenAndOriginDiesWithRunAndMeasuresResources()
    {
        Environment.SetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY", SecretKey);
        using var f = new KrevuFactory(
            settings: new Dictionary<string, string?> { ["Krevu:AllowedOrigins"] = "http://127.0.0.1:5173" },
            record: true,
            kestrel: true);
        var c = f.CreateClient();

        var folder = Path.Combine(f.DataDir, "work", "ide-spike-proj");
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        await File.WriteAllTextAsync(Path.Combine(folder, "package.json"), "{\"name\":\"ide-spike\",\"type\":\"module\"}\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "src", "index.ts"), "export const v = 1;\n");
        var beforeHashes = HashDirectory(folder);

        await c.PutAsync("/api/secrets/model-key", TestApi.Body(new JsonObject { ["provider"] = "DeepSeek", ["key"] = SecretKey }));
        var proj = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = proj.Id, ["prompt"] = "Open IDE spike" })));
        var start = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "Open IDE spike" })));
        Assert.True(start.Ok);
        var runId = start.RunId!;

        // 1. Start IDE session and capture real metrics (startup time, image size, memory usage).
        var sessRes = await c.PostAsync($"/api/runs/{runId}/ide/session", null);
        Assert.Equal(HttpStatusCode.OK, sessRes.StatusCode);
        var sess = JsonNode.Parse(await sessRes.Content.ReadAsStringAsync())!.AsObject();
        var token = (string)sess["sessionToken"]!;
        var containerName = (string)sess["containerName"]!;
        var startupMs = (long)sess["startupMs"]!;
        var imageBytes = (long)sess["imageSizeBytes"]!;
        var memUsage = (string)sess["memoryUsage"]!;
        output.WriteLine($"IDE_SPIKE_METRICS startupMs={startupMs} imageBytes={imageBytes} memoryUsage={memUsage}");
        Assert.True(imageBytes > 100_000_000);

        // 2. Unauthenticated & wrong-token requests are refused with 401.
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync($"/api/runs/{runId}/ide/")).StatusCode);
        using (var wrongReq = new HttpRequestMessage(HttpMethod.Get, $"/api/runs/{runId}/ide/"))
        {
            wrongReq.Headers.Add("X-Krevu-Ide-Token", "wrong-token");
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(wrongReq)).StatusCode);
        }

        // 3. Disallowed Origin and cross-site Sec-Fetch-Site are refused with 403.
        using (var badOrigin = new HttpRequestMessage(HttpMethod.Get, $"/api/runs/{runId}/ide/"))
        {
            badOrigin.Headers.Add("Origin", "https://evil.example");
            badOrigin.Headers.Add("X-Krevu-Ide-Token", token);
            Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(badOrigin)).StatusCode);
        }
        using (var crossSite = new HttpRequestMessage(HttpMethod.Get, $"/api/runs/{runId}/ide/"))
        {
            crossSite.Headers.Add("Sec-Fetch-Site", "cross-site");
            crossSite.Headers.Add("X-Krevu-Ide-Token", token);
            Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(crossSite)).StatusCode);
        }

        // 4. Valid token + allowed Origin returns code-server workbench HTML without X-Frame-Options blocking iframe and sets cookie.
        string html;
        using (var okReq = new HttpRequestMessage(HttpMethod.Get, $"/api/runs/{runId}/ide/?krevu_ide_token={token}&folder=/workspace"))
        {
            okReq.Headers.Add("Origin", "http://127.0.0.1:5173");
            var okRes = await c.SendAsync(okReq);
            Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
            Assert.False(okRes.Headers.Contains("X-Frame-Options"));
            Assert.Contains("frame-ancestors", string.Join(" ", okRes.Headers.GetValues("Content-Security-Policy")));
            html = await okRes.Content.ReadAsStringAsync();
            Assert.Contains("code-server", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(SecretKey, html);
            Assert.DoesNotContain(folder, html);
        }

        // 5. WebSocket through the real Kestrel proxy: fails without token or bad Origin, succeeds with valid token + Origin.
        var baseUri = c.BaseAddress!;
        var wsUri = new UriBuilder(baseUri)
        {
            Scheme = "ws",
            Path = $"/api/runs/{runId}/ide/",
            Query = $"krevu_ide_token={token}&folder=/workspace",
        }.Uri;

        using (var wsBadOrigin = new ClientWebSocket())
        {
            wsBadOrigin.Options.SetRequestHeader("Origin", "https://evil.example");
            await Assert.ThrowsAsync<WebSocketException>(() => wsBadOrigin.ConnectAsync(wsUri, CancellationToken.None));
        }
        using (var wsNoToken = new ClientWebSocket())
        {
            wsNoToken.Options.SetRequestHeader("Origin", "http://127.0.0.1:5173");
            var noTokUri = new UriBuilder(baseUri) { Scheme = "ws", Path = $"/api/runs/{runId}/ide/" }.Uri;
            await Assert.ThrowsAsync<WebSocketException>(() => wsNoToken.ConnectAsync(noTokUri, CancellationToken.None));
        }
        using (var wsOk = new ClientWebSocket())
        {
            var vsWsUri = new UriBuilder(baseUri)
            {
                Scheme = "ws",
                Path = $"/api/runs/{runId}/ide/",
                Query = $"krevu_ide_token={token}&reconnectionToken=spike-1&reconnection=false&skipWebSocketFrames=false",
            }.Uri;
            wsOk.Options.SetRequestHeader("Origin", "http://127.0.0.1:5173");
            await wsOk.ConnectAsync(vsWsUri, CancellationToken.None);
            Assert.Equal(WebSocketState.Open, wsOk.State);
            await wsOk.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "spike ok", CancellationToken.None);
        }

        // 6. Verify container sandbox policy, zero host ports, no outbound network, no host path or secret.
        var docker = new DockerCli();
        var portCheck = await docker.RunAsync(["port", containerName], timeout: TimeSpan.FromSeconds(15));
        Assert.True(string.IsNullOrWhiteSpace(portCheck.Text), "IDE container must expose zero host ports: " + portCheck.Text);

        var inspectText = (await docker.RunAsync(["inspect", containerName], timeout: TimeSpan.FromSeconds(15))).Text;
        var inspect = JsonNode.Parse(inspectText)!.AsArray()[0]!;
        Assert.Equal("none", (string?)inspect["HostConfig"]?["NetworkMode"]);
        Assert.True((bool?)inspect["HostConfig"]?["ReadonlyRootfs"]);
        Assert.Equal("1000:1000", (string?)inspect["Config"]?["User"]);
        Assert.Contains("no-new-privileges", inspect["HostConfig"]?["SecurityOpt"]?.ToJsonString() ?? "");
        Assert.Contains("ALL", inspect["HostConfig"]?["CapDrop"]?.ToJsonString() ?? "");
        Assert.Empty(inspect["HostConfig"]?["Binds"]?.AsArray() ?? []);
        Assert.DoesNotContain(SecretKey, inspectText);
        Assert.DoesNotContain(folder.Replace('\\', '/'), inspectText.Replace('\\', '/'));

        // Terminal inside container: runs as uid 1000, no network egress, sees copy-in /workspace, no secret in env.
        var termCheck = await docker.RunAsync(
        [
            "exec", "-u", "1000:1000", containerName, "sh", "-c",
            "id -u && env && (node -e \"fetch('https://example.com').then(()=>process.exit(2)).catch(()=>process.exit(0))\")",
        ], timeout: TimeSpan.FromSeconds(20));
        Assert.True(termCheck.Ok, termCheck.Stderr);
        Assert.StartsWith("1000", termCheck.Text.Trim());
        Assert.DoesNotContain(SecretKey, termCheck.Text);
        Assert.DoesNotContain("KREVU_DEEPSEEK_API_KEY", termCheck.Text);

        // 7. Edit inside sandbox copy (/workspace/src/index.ts); host project folder hash must stay identical!
        var editInContainer = await docker.RunAsync(
        [
            "exec", "-u", "1000:1000", containerName, "sh", "-c",
            "printf 'export const v = 99;\n' > /workspace/src/index.ts && cat /workspace/src/index.ts",
        ], timeout: TimeSpan.FromSeconds(15));
        Assert.True(editInContainer.Ok);
        Assert.Contains("v = 99", editInContainer.Text);

        var sbxDiff = await f.Service<SandboxService>().DiffAsync(runId);
        Assert.Contains(sbxDiff, d => d.Path == "src/index.ts");
        var afterHashes = HashDirectory(folder);
        Assert.Equal(beforeHashes, afterHashes);

        // 7b. Pinned language & Krevu extensions are baked into read-only /opt/krevu-extensions; runtime installs fail.
        var extList = await docker.RunAsync(["exec", "-u", "1000:1000", containerName, "code-server", "--extensions-dir", "/opt/krevu-extensions", "--list-extensions"], timeout: TimeSpan.FromSeconds(15));
        Assert.True(extList.Ok, extList.Stderr);
        Assert.Contains("detachhead.basedpyright", extList.Text);
        Assert.Contains("nromanov.dotrush", extList.Text);
        Assert.Contains("krevu.krevu-assist", extList.Text);
        var extInstallFail = await docker.RunAsync(["exec", "-u", "1000:1000", containerName, "code-server", "--extensions-dir", "/opt/krevu-extensions", "--install-extension", "ms-python.python"], timeout: TimeSpan.FromSeconds(15));
        Assert.False(extInstallFail.Ok);

        // 8. Stop run -> IDE container and sandbox container die with the run, and session token is revoked (401).
        Assert.True((await c.PostAsync($"/api/runs/{runId}/stop", null)).IsSuccessStatusCode);
        var ps = await docker.RunAsync(["ps", "-a", "--filter", $"label=krevu.run={runId}", "--format", "{{.Names}}"], timeout: TimeSpan.FromSeconds(15));
        Assert.DoesNotContain(containerName, ps.Text);
        Assert.DoesNotContain(SandboxService.ContainerName(runId), ps.Text);

        using var afterStop = new HttpRequestMessage(HttpMethod.Get, $"/api/runs/{runId}/ide/");
        afterStop.Headers.Add("X-Krevu-Ide-Token", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(afterStop)).StatusCode);

        Assert.DoesNotContain(f.Logs.Lines, l => l.Contains(SecretKey, StringComparison.Ordinal));
    }
}
