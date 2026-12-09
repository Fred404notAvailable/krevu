using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Krevu.Api.Http;
using Krevu.Api.Sandbox;
using Krevu.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

[Collection("ProcessEnvironment")]
public sealed class PreviewWindowTests
{
    [Fact]
    public void ResolvePreviewCommand_RespectsPrecedence_ManifestScriptsEntrypointsAndStaticRoots()
    {
        var baseSpec = new SandboxSpec("node", null, null, null, "", null) with { Port = 8080 };

        // 1. Explicit .krevu/sandbox.json serve takes top precedence
        var withServe = baseSpec with { Serve = "npm run custom-dev", Port = 5173 };
        var (cmd1, port1) = SandboxSpec.ResolvePreviewCommand(withServe, new HashSet<string>(["package.json", "index.html"]), """{"scripts":{"dev":"vite"}}""");
        Assert.Equal("npm run custom-dev", cmd1);
        Assert.Equal(5173, port1);

        // 2. package.json scripts (dev -> preview -> start)
        var (cmd2, port2) = SandboxSpec.ResolvePreviewCommand(baseSpec, new HashSet<string>(["package.json", "index.html"]), """{"scripts":{"start":"node s.js","dev":"vite --port 5173"}}""");
        Assert.Contains("npm run --silent dev", cmd2);
        Assert.Equal(8080, port2);

        // 3. Node server entrypoint detected via isHttpEntry (skips factory-only server.js, picks actual listener)
        var (cmd3, _) = SandboxSpec.ResolvePreviewCommand(baseSpec, new HashSet<string>(["src/server.js", "src/status-server.ts", "public/index.html"]), """{"name":"x"}""", p => p == "src/status-server.ts");
        Assert.Equal("PORT=8080 HOST=127.0.0.1 node src/status-server.ts", cmd3);
        var (cmdCustomJs, _) = SandboxSpec.ResolvePreviewCommand(baseSpec, new HashSet<string>(["src/server.js", "src/login-portal.ts", "tests/login.test.ts"]), """{"name":"x"}""", p => p == "src/login-portal.ts" || p == "tests/login.test.ts");
        Assert.Equal("PORT=8080 HOST=127.0.0.1 node src/login-portal.ts", cmdCustomJs);

        // 4. Python and .NET entrypoints
        var (cmdPy, _) = SandboxSpec.ResolvePreviewCommand(baseSpec with { Stack = "python" }, new HashSet<string>(["app.py", "public/index.html"]));
        Assert.Equal("PORT=8080 HOST=127.0.0.1 python3 app.py", cmdPy);
        var (cmdNet, _) = SandboxSpec.ResolvePreviewCommand(baseSpec with { Stack = "dotnet" }, new HashSet<string>(["WebApp.csproj"]));
        Assert.Equal("ASPNETCORE_URLS=http://127.0.0.1:8080 dotnet run --no-launch-profile", cmdNet);

        // 4. Static roots fallback (dist -> build -> public -> .)
        var (cmd4, _) = SandboxSpec.ResolvePreviewCommand(baseSpec, new HashSet<string>(["dist/index.html", "index.html"]));
        Assert.Contains(" dist ", cmd4);
        var (cmd5, _) = SandboxSpec.ResolvePreviewCommand(baseSpec, new HashSet<string>(["index.html"]));
        Assert.DoesNotContain(" dist ", cmd5);
    }

    [Fact]
    public void NormalizeLocalSetCookie_StripsSecureAndDomain_KeepsHttpOnlyAndPath()
    {
        var raw = "session=xyz123; Path=/; HttpOnly; Secure; Domain=auth.internal; SameSite=Lax";
        var normalized = IdeProxy.NormalizeLocalSetCookie(raw);

        Assert.Contains("session=xyz123", normalized);
        Assert.Contains("Path=/", normalized);
        Assert.Contains("HttpOnly", normalized);
        Assert.Contains("SameSite=Lax", normalized);
        Assert.DoesNotContain("Secure", normalized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Domain=", normalized, StringComparison.OrdinalIgnoreCase);
    }

    [DockerFact]
    [Trait("Category", "Docker")]
    public async Task StandaloneWindowProxy_DiscoversCustomPort_PreservesRootUrls_Cookies_And_StopsCleanly()
    {
        using var f = new KrevuFactory(
            settings: new Dictionary<string, string?> { ["Krevu:AllowedOrigins"] = "http://127.0.0.1:5173" },
            record: true,
            kestrel: true);
        var apiClient = f.CreateClient();
        var folder = Path.Combine(f.DataDir, "work", "prev-win-app");
        Directory.CreateDirectory(folder);

        // App intentionally listens on hardcoded port 3456 (not $PORT) to verify port discovery,
        // serves root-relative assets, and performs cookie-based login + redirect.
        await File.WriteAllTextAsync(Path.Combine(folder, "package.json"), """{"name":"login-app","type":"module"}""" + "\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "server.js"), """
            import http from 'node:http';
            const server = http.createServer((req, res) => {
              if (req.url === '/assets/app.js') {
                res.writeHead(200, { 'Content-Type': 'application/javascript' });
                res.end('window.__krevuAsset = true;\n');
                return;
              }
              if (req.url === '/login' && req.method === 'POST') {
                res.writeHead(302, {
                  'Location': '/dashboard',
                  'Set-Cookie': 'app_auth=alice_ok; Path=/; HttpOnly; Secure; Domain=internal.local; SameSite=Lax'
                });
                res.end();
                return;
              }
              if (req.url === '/dashboard') {
                const cookie = req.headers.cookie || '';
                if (!cookie.includes('app_auth=alice_ok')) {
                  res.writeHead(401, { 'Content-Type': 'text/plain' });
                  res.end('Unauthorized');
                  return;
                }
                res.writeHead(200, { 'Content-Type': 'text/html' });
                res.end('<h1>Dashboard: Welcome alice</h1>');
                return;
              }
              res.writeHead(200, { 'Content-Type': 'text/html' });
              res.end('<html><body><form method="POST" action="/login"><button>Sign in</button></form><script src="/assets/app.js"></script></body></html>');
            });
            server.listen(3456, '127.0.0.1');
            """);

        var proj = await TestApi.Read<Project>(await apiClient.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));
        var chat = await TestApi.Read<Chat>(await apiClient.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = proj.Id, ["prompt"] = "Login preview test" })));
        var start = await TestApi.Read<StartRunResult>(await apiClient.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "Login preview test" })));
        Assert.True(start.Ok);
        var runId = start.RunId!;

        var sandbox = f.Services.GetRequiredService<SandboxService>();
        await sandbox.EnsureAsync(runId, folder);

        var sessionRes = await apiClient.PostAsync($"/api/runs/{runId}/preview/session", null);
        Assert.Equal(HttpStatusCode.OK, sessionRes.StatusCode);
        var json = JsonNode.Parse(await sessionRes.Content.ReadAsStringAsync())!.AsObject();
        var windowUrl = (string)json["windowUrl"]!;
        var hostPort = (int)json["hostPort"]!;
        var containerPort = (int)json["port"]!;

        Assert.Equal(3456, containerPort);
        Assert.True(hostPort > 0);
        Assert.StartsWith($"http://127.0.0.1:{hostPort}/_krevu_preview?token=", windowUrl);

        var originBase = $"http://127.0.0.1:{hostPort}";

        // Direct unauthenticated request is rejected.
        using (var anon = new HttpClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync($"{originBase}/")).StatusCode);

            using var crossSite = new HttpRequestMessage(HttpMethod.Get, $"{originBase}/");
            crossSite.Headers.Add("Sec-Fetch-Site", "cross-site");
            Assert.Equal(HttpStatusCode.Forbidden, (await anon.SendAsync(crossSite)).StatusCode);
        }

        // Real browser-style flow: bootstrap cookie -> root asset -> POST /login -> cookie stripped of Secure/Domain -> GET /dashboard.
        var cookies = new CookieContainer();
        using var browserHandler = new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = true };
        using var browser = new HttpClient(browserHandler);

        var home = await browser.GetAsync(windowUrl);
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        var homeHtml = await home.Content.ReadAsStringAsync();
        Assert.Contains("/assets/app.js", homeHtml);

        var asset = await browser.GetAsync($"{originBase}/assets/app.js");
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Contains("window.__krevuAsset = true", await asset.Content.ReadAsStringAsync());

        var loginResp = await browser.PostAsync($"{originBase}/login", new FormUrlEncodedContent([new KeyValuePair<string, string>("user", "alice")]));
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        Assert.Contains("Dashboard: Welcome alice", await loginResp.Content.ReadAsStringAsync());

        // Stop preview closes the ephemeral host port cleanly.
        var stopRes = await apiClient.PostAsync($"/api/runs/{runId}/preview/stop", null);
        Assert.Equal(HttpStatusCode.OK, stopRes.StatusCode);

        using var afterStop = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        await Assert.ThrowsAsync<HttpRequestException>(() => afterStop.GetAsync($"{originBase}/"));

        await apiClient.PostAsync($"/api/runs/{runId}/stop", null);
        Assert.Empty(await sandbox.ContainersAsync());
    }

    [DockerFact]
    [Trait("Category", "Docker")]
    public async Task PostRunPreview_ServesCommittedRunBranchEvenWhenMainWorkingTreeIsUnmerged()
    {
        using var f = new KrevuFactory(
            settings: new Dictionary<string, string?> { ["Krevu:AllowedOrigins"] = "http://127.0.0.1:5173" },
            record: true,
            kestrel: true);
        var folder = Path.Combine(f.DataDir, "work", "prev-branch-app");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "package.json"), "{\"name\":\"site\",\"type\":\"module\"}\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "index.html"), "<h1>Placeholder Main</h1>\n");

        static async Task RunGit(string wd, params string[] args)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("git")
            {
                WorkingDirectory = wd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi)!;
            await p.WaitForExitAsync();
            Assert.Equal(0, p.ExitCode);
        }

        await RunGit(folder, "init", "-b", "main");
        await RunGit(folder, "config", "user.name", "Test");
        await RunGit(folder, "config", "user.email", "test@local");
        await RunGit(folder, "add", "-A");
        await RunGit(folder, "commit", "-m", "init main");

        var apiClient = f.CreateClient();
        var proj = await TestApi.Read<Project>(await apiClient.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));
        var chat = await TestApi.Read<Chat>(await apiClient.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = proj.Id, ["prompt"] = "Branch preview" })));
        var start = await TestApi.Read<StartRunResult>(await apiClient.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "Branch preview" })));
        var runId = start.RunId!;

        // Simulate Done run whose changes were committed onto krevu/run-<short> while main stayed at Placeholder Main.
        var branch = Krevu.Api.Services.GitTools.BranchFor(runId);
        await RunGit(folder, "checkout", "-b", branch);
        await File.WriteAllTextAsync(Path.Combine(folder, "index.html"), "<h1>Kalasalingam Marks Branch</h1>\n");
        await RunGit(folder, "add", "-A");
        await RunGit(folder, "commit", "-m", "Run result");
        await RunGit(folder, "checkout", "main");

        var sandbox = f.Services.GetRequiredService<SandboxService>();
        var previewHost = f.Services.GetRequiredService<PreviewHostService>();
        var info = await previewHost.StartAsync(runId, folder, isFinished: true);

        using var browser = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = true });
        var html = await browser.GetStringAsync(info.WindowUrl);
        Assert.Contains("Kalasalingam Marks Branch", html);
        Assert.DoesNotContain("Placeholder Main", html);

        await previewHost.StopAsync(runId);
        Assert.Empty(await sandbox.ContainersAsync());
    }
}
