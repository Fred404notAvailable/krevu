using System.Net;
using System.Text;

namespace Krevu.Api.Tests;

/// <summary>
/// Phase 6 Step 4 and Step 5 test 9: the scripts that spend real money cannot run by accident.
/// first-real-run.ps1 and eval.ps1 -Live refuse without -Confirm, refuse under test-all even with it, and never
/// print the key. With -Confirm, first-run talks only to the API it is given: here a stand-in that answers the
/// "Test key" call with 401, so nothing is ever called for real.
/// </summary>
public class GuardedScriptsTests
{
    private const string FakeKey = "sk-not-a-real-key-for-the-guard-test-7Qx9";

    private static void NoKey(string output)
    {
        Assert.DoesNotContain(FakeKey, output);
        Assert.DoesNotContain(FakeKey[..^4], output);
    }

    [Fact]
    public async Task FirstRealRunRefusesWithoutConfirm()
    {
        var (code, output) = await ScriptRunner.RunAsync("first-real-run.ps1", [], new Dictionary<string, string?>
        {
            ["KREVU_DEEPSEEK_API_KEY"] = FakeKey, ["KREVU_TEST_ALL"] = null,
        });
        Assert.Equal(2, code);
        Assert.Contains("Run again with -Confirm", output);
        Assert.Contains("Nothing was run", output);
        Assert.Contains("$0.25", output);
        NoKey(output);
    }

    [Fact]
    public async Task FirstRealRunNeverRunsUnderTestAll()
    {
        var (code, output) = await ScriptRunner.RunAsync("first-real-run.ps1", ["-Confirm", "-Api", "http://127.0.0.1:9"], new Dictionary<string, string?>
        {
            ["KREVU_DEEPSEEK_API_KEY"] = FakeKey, ["KREVU_TEST_ALL"] = "1",
        });
        Assert.Equal(2, code);
        Assert.Contains("never runs under test-all", output);
        NoKey(output);
    }

    [Fact]
    public async Task FirstRealRunStopsOnARefusedKeyAndAsksToCheckTheKeyAndTheBalance()
    {
        // A stand-in API: up, the real model, a DeepSeek key stored, and the test call refused with 401.
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var paths = new List<string>();
        var serve = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); } catch { return; }
                var path = ctx.Request.Url!.AbsolutePath;
                lock (paths) paths.Add($"{ctx.Request.HttpMethod} {path}");
                var body = path switch
                {
                    "/health" => """{"status":"ok","api":"ok","database":"ok","worker":"running"}""",
                    "/api/settings" => """{"costCap":2,"modelKeys":[{"id":"k1","provider":"DeepSeek","addedAt":"2026-12-04T10:00:00.000Z"}]}""",
                    "/api/secrets/model-key/test" => """{"ok":false,"called":true,"message":"DeepSeek refused the key (401). Check it and save it again."}""",
                    _ => "{}",
                };
                var bytes = Encoding.UTF8.GetBytes(body);
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });

        var (code, output) = await ScriptRunner.RunAsync("first-real-run.ps1", ["-Confirm", "-Api", $"http://127.0.0.1:{port}"], new Dictionary<string, string?>
        {
            ["KREVU_DEEPSEEK_API_KEY"] = FakeKey, ["KREVU_TEST_ALL"] = null,
        });
        listener.Stop();
        Assert.Equal(3, code);
        Assert.Contains("HTTP 401", output);
        Assert.Contains("Check the key and the account balance in the DeepSeek console", output);
        Assert.Contains("Nothing was run", output);
        NoKey(output);
        // It stopped before any project, chat or run was made.
        lock (paths) Assert.Equal(["GET /health", "GET /api/settings", "POST /api/secrets/model-key/test"], paths);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1")]
    public async Task TheLiveEvaluationRefusesWithoutConfirmAndUnderTestAll(string? testAll)
    {
        var (code, output) = await ScriptRunner.RunAsync("eval.ps1", testAll is null ? ["-Live"] : ["-Live", "-Confirm"], new Dictionary<string, string?>
        {
            ["KREVU_DEEPSEEK_API_KEY"] = FakeKey, ["KREVU_TEST_ALL"] = testAll,
        });
        Assert.Equal(2, code);
        Assert.Contains("Nothing was run", output);
        if (testAll is null)
        {
            Assert.Contains("Worst case: $2.00", output);
            Assert.Contains("Key: ...7Qx9", output);                     // at most the last 4 characters
        }
        else Assert.Contains("never runs under test-all", output);
        NoKey(output);
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
