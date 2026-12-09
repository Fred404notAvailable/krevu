using System.Security.Cryptography;
using System.Text;
using Krevu.Api.Sandbox;
using Krevu.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Krevu.Api.Tests;

/// <summary>
/// A test that needs Docker: skipped (with the reason) when the engine is not running. Every such
/// test also carries the trait Category=Docker, so they can be left out on purpose:
/// <c>dotnet test --filter Category!=Docker</c>.
/// </summary>
public sealed class DockerFactAttribute : FactAttribute
{
    private static readonly Lazy<bool> Up = new(() => new DockerCli().AvailableAsync().GetAwaiter().GetResult());

    public DockerFactAttribute()
    {
        if (!Up.Value) Skip = "Docker is not running (these tests need Docker Desktop).";
    }
}

/// <summary>A SandboxService of its own (its own instance label) and a small Node project in a temp folder.</summary>
public sealed class SandboxFixture : IDisposable
{
    public string Project { get; } = Directory.CreateTempSubdirectory("krevu-sbx-proj-").FullName;
    public SandboxService Sandbox { get; }
    public string RunId { get; } = "run_sbx" + Guid.NewGuid().ToString("N")[..8];

    public SandboxFixture(string memory = "512m", int outputCap = 64 * 1024)
    {
        var instance = "t" + Guid.NewGuid().ToString("N")[..11];
        Sandbox = Make(instance, memory, outputCap);
        File.WriteAllText(Path.Combine(Project, "package.json"), """{ "name": "todo", "version": "1.0.0", "scripts": { "test": "node --test" } }""" + "\n");
        Directory.CreateDirectory(Path.Combine(Project, "src"));
        File.WriteAllText(Path.Combine(Project, "src", "todo.js"), "export function add(list, text) {\n  return [...list, { text, done: false }];\n}\n");
        File.WriteAllText(Path.Combine(Project, "README.md"), "# todo\n");
        Directory.CreateDirectory(Path.Combine(Project, "node_modules", "left-out"));
        File.WriteAllText(Path.Combine(Project, "node_modules", "left-out", "index.js"), "module.exports = 1;\n");
    }

    public SandboxService Make(string instance, string memory = "512m", int outputCap = 64 * 1024) =>
        new(new SandboxOptions
        {
            Dir = Path.Combine(KrevuFactory.RepoRoot, "sandbox"), Instance = instance, Memory = memory, OutputCap = outputCap,
            CommandTimeout = TimeSpan.FromSeconds(60),
        }, new DockerCli(), new PathGuard([KrevuFactory.RepoRoot]), NullLogger<SandboxService>.Instance);

    public static string Hash(string folder) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(f => Path.GetRelativePath(folder, f) + ":" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f))))))));

    public void Dispose()
    {
        Sandbox.CleanupOrphansAsync().GetAwaiter().GetResult();
        try { Directory.Delete(Project, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Step 1: the sandbox service against real Docker (copy-in, files, exec, diff, export, cleanup).</summary>
[Trait("Category", "Docker")]
public class SandboxServiceTests
{
    [DockerFact]
    public async Task CreateCopiesTheProjectInAndLeavesDependenciesOut()
    {
        using var f = new SandboxFixture();
        var spec = await f.Sandbox.CreateAsync(f.RunId, f.Project);
        Assert.Equal("node", spec.Stack);
        Assert.Equal("npm test --silent", spec.Test);
        Assert.Equal("export function add(list, text) {\n  return [...list, { text, done: false }];\n}\n", Encoding.UTF8.GetString(await f.Sandbox.ReadFileAsync(f.RunId, "src/todo.js")));
        var top = await f.Sandbox.ListAsync(f.RunId, ".");
        Assert.Equal(["README.md", "package.json", "src"], top.Select(e => e.Name));     // node_modules was left out
        Assert.True(top.Single(e => e.Name == "src").Dir);
        Assert.Empty(await f.Sandbox.DiffAsync(f.RunId));

        // The policy the container runs under.
        var inspect = await f.Sandbox.InspectAsync(f.RunId);
        Assert.Contains("\"ReadonlyRootfs\": true", inspect);
        Assert.Contains("\"NetworkMode\": \"none\"", inspect);
        Assert.Contains("\"Privileged\": false", inspect);
        Assert.Contains("\"Init\": true", inspect);
        Assert.Contains("\"User\": \"1000:1000\"", inspect);
        Assert.Contains("no-new-privileges", inspect);
        Assert.DoesNotContain("\"Binds\": [", inspect);         // no host mounts
        var who = await f.Sandbox.ExecAsync(f.RunId, "id -u; touch /etc/x 2>&1; echo done");
        Assert.StartsWith("1000\n", who.Stdout);
        Assert.Contains("Read-only file system", who.Stdout);

        await f.Sandbox.DestroyAsync(f.RunId);
        Assert.Empty(await f.Sandbox.ContainersAsync());
    }

    [DockerFact]
    public async Task WritesStayInTheSandboxUntilExportCopiesTheApprovedPaths()
    {
        using var f = new SandboxFixture();
        await f.Sandbox.CreateAsync(f.RunId, f.Project);
        var before = SandboxFixture.Hash(f.Project);

        await f.Sandbox.WriteFileAsync(f.RunId, "src/todo.js", Encoding.UTF8.GetBytes("export function add(list, text) {\n  if (!text) throw new Error('empty');\n  return [...list, { text, done: false }];\n}\n"));
        await f.Sandbox.WriteFileAsync(f.RunId, "src/done.js", Encoding.UTF8.GetBytes("export const done = (t) => ({ ...t, done: true });\n"));
        await f.Sandbox.WriteFileAsync(f.RunId, "test/deep/folder/x.test.js", Encoding.UTF8.GetBytes("// new folders are made\n"));
        await f.Sandbox.DeleteFileAsync(f.RunId, "README.md");
        Assert.Equal(before, SandboxFixture.Hash(f.Project));      // the project folder is untouched

        var diff = await f.Sandbox.DiffAsync(f.RunId);
        Assert.Equal(["README.md", "src/done.js", "src/todo.js", "test/deep/folder/x.test.js"], diff.Select(d => d.Path));
        Assert.Equal("deleted", diff[0].Status);
        Assert.Equal((0, 1), (diff[0].Added, diff[0].Removed));
        Assert.Equal(("added", 1, 0), (diff[1].Status, diff[1].Added, diff[1].Removed));
        Assert.Equal(("changed", 1, 0), (diff[2].Status, diff[2].Added, diff[2].Removed));
        Assert.Contains("+  if (!text) throw new Error('empty');", LineDiff.Unified(diff[2].Path, diff[2].Before, diff[2].After));

        // Only the approved paths come back; a path the diff does not have is refused.
        var r = await f.Sandbox.ExportAsync(f.RunId, ["src/todo.js", "README.md", "package.json", "../outside.txt"]);
        Assert.Equal(["src/todo.js"], r.Written);
        Assert.Equal(["README.md"], r.Deleted);
        Assert.Equal(["package.json", "../outside.txt"], r.Refused);
        Assert.Contains("throw new Error('empty')", File.ReadAllText(Path.Combine(f.Project, "src", "todo.js")));
        Assert.False(File.Exists(Path.Combine(f.Project, "README.md")));
        Assert.False(File.Exists(Path.Combine(f.Project, "src", "done.js")));
    }

    [DockerFact]
    public async Task AProjectFileThePersonChangedMeanwhileIsAConflictNotOverwritten()
    {
        using var f = new SandboxFixture();
        await f.Sandbox.CreateAsync(f.RunId, f.Project);
        await f.Sandbox.WriteFileAsync(f.RunId, "src/todo.js", Encoding.UTF8.GetBytes("// the crew's version\n"));
        File.WriteAllText(Path.Combine(f.Project, "src", "todo.js"), "// the person's own edit\n");
        var r = await f.Sandbox.ExportAsync(f.RunId, ["src/todo.js"]);
        Assert.Equal(["src/todo.js"], r.Conflicts);
        Assert.Empty(r.Written);
        Assert.Equal("// the person's own edit\n", File.ReadAllText(Path.Combine(f.Project, "src", "todo.js")));
    }

    [DockerFact]
    public async Task ExecReportsExitCodeOutputAndDurationWithCaps()
    {
        using var f = new SandboxFixture(outputCap: 1000);
        await f.Sandbox.CreateAsync(f.RunId, f.Project);
        var r = await f.Sandbox.ExecAsync(f.RunId, "echo out; echo err >&2; exit 3");
        Assert.Equal((3, "out\n", "err\n", false), (r.ExitCode, r.Stdout, r.Stderr, r.TimedOut));
        Assert.True(r.DurationMs >= 0);

        var big = await f.Sandbox.ExecAsync(f.RunId, "head -c 50000 /dev/zero | tr '\\0' 'x'; head -c 3000 /dev/zero | tr '\\0' 'y' >&2");
        Assert.Equal(0, big.ExitCode);
        Assert.Equal(1000, big.Stdout.Length);
        Assert.Equal(50000, big.StdoutBytes);
        Assert.True(big.StdoutTruncated);
        Assert.Equal(new string('y', 1000), big.Stderr);
        Assert.True(big.StderrTruncated);

        var node = await f.Sandbox.ExecAsync(f.RunId, "node --version && npm test 2>&1 | tail -3");
        Assert.Equal(0, node.ExitCode);
        Assert.StartsWith("v24.", node.Stdout);
    }

    [DockerFact]
    public async Task ACommandOverItsTimeLimitIsKilledFromTheHost()
    {
        using var f = new SandboxFixture();
        await f.Sandbox.CreateAsync(f.RunId, f.Project);
        var started = DateTime.UtcNow;
        var r = await f.Sandbox.ExecAsync(f.RunId, "sleep 300 & sleep 300; wait", TimeSpan.FromSeconds(3));
        Assert.True(r.TimedOut);
        Assert.True(r.Killed);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(30));
        // The command and the process it started are gone.
        var ps = await f.Sandbox.ExecAsync(f.RunId, "ps -o args | grep -c '[s]leep 300' || true");
        Assert.Equal("0", ps.Stdout.Trim());
    }

    [DockerFact]
    public async Task AMemoryHogIsStoppedAndTheSandboxCarriesOn()
    {
        using var f = new SandboxFixture(memory: "256m");
        await f.Sandbox.CreateAsync(f.RunId, f.Project);
        var r = await f.Sandbox.ExecAsync(f.RunId, "node -e \"const a=[]; for(;;) a.push(Buffer.alloc(16*1024*1024, 1))\"", TimeSpan.FromSeconds(60));
        Assert.True(r.Killed, $"exit {r.ExitCode}: {r.Stderr}");
        Assert.False(r.TimedOut);
        Assert.Equal(0, (await f.Sandbox.ExecAsync(f.RunId, "true")).ExitCode);
    }

    /// <summary>A direct HTTPS request to the npm registry, no cache and no proxy: "reached" or "blocked".</summary>
    private const string Probe = "node -e \"require('https').get('https://registry.npmjs.org/', r => console.log('reached', r.statusCode)).on('error', e => console.log('blocked', e.code))\"";

    [DockerFact]
    public async Task ThereIsNoNetworkUnlessTheInstallStepAsksAndThenOnlyTheRegistries()
    {
        using var f = new SandboxFixture();
        await f.Sandbox.CreateAsync(f.RunId, f.Project);
        Assert.StartsWith("blocked", (await f.Sandbox.ExecAsync(f.RunId, Probe, TimeSpan.FromSeconds(60))).Stdout);

        var online = await f.Sandbox.ExecAsync(f.RunId, "npm view is-number version --fetch-retries=1 && node -e \"require('https').get('https://example.com', r => console.log('reached', r.statusCode)).on('error', e => console.log('blocked'))\"", TimeSpan.FromSeconds(120), network: true);
        Assert.Equal(0, online.ExitCode);
        Assert.Matches(@"^\d+\.\d+\.\d+", online.Stdout);
        Assert.DoesNotContain("reached", online.Stdout);      // only the registries, through the proxy
        var proxyLog = await f.Sandbox.EgressLogAsync();
        Assert.Contains("ALLOW registry.npmjs.org:443", proxyLog);

        Assert.Equal(["none"], await f.Sandbox.NetworksAsync(f.RunId));
        Assert.StartsWith("blocked", (await f.Sandbox.ExecAsync(f.RunId, Probe, TimeSpan.FromSeconds(60))).Stdout);
    }

    [DockerFact]
    public async Task PathsCannotEscapeTheWorkspace()
    {
        using var f = new SandboxFixture();
        await f.Sandbox.CreateAsync(f.RunId, f.Project);
        foreach (var bad in new[] { "../etc/passwd", "/etc/passwd", "src/../../x", "C:/Windows/win.ini", "con", "a:b" })
        {
            var e = await Assert.ThrowsAsync<SandboxException>(() => f.Sandbox.ReadFileAsync(f.RunId, bad));
            Assert.Equal("denied", e.Code);
            e = await Assert.ThrowsAsync<SandboxException>(() => f.Sandbox.WriteFileAsync(f.RunId, bad, [1]));
            Assert.Equal("denied", e.Code);
        }
        // Links made inside the sandbox cannot be followed out of it.
        await f.Sandbox.ExecAsync(f.RunId, "ln -s /etc/passwd leak && ln -s / root && ln -s /baseline base && ln -s src inside");
        foreach (var link in new[] { "leak", "root/etc/hostname", "base/package.json" })
            Assert.Equal("denied", (await Assert.ThrowsAsync<SandboxException>(() => f.Sandbox.ReadFileAsync(f.RunId, link))).Code);
        Assert.Equal("denied", (await Assert.ThrowsAsync<SandboxException>(() => f.Sandbox.WriteFileAsync(f.RunId, "root/tmp/x", [1]))).Code);
        Assert.Equal("denied", (await Assert.ThrowsAsync<SandboxException>(() => f.Sandbox.ListAsync(f.RunId, "root"))).Code);
        Assert.Contains("add(", Encoding.UTF8.GetString(await f.Sandbox.ReadFileAsync(f.RunId, "inside/todo.js")));   // a link that stays inside is fine
        // The baseline cannot be changed from inside: the diff stays honest.
        var tamper = await f.Sandbox.ExecAsync(f.RunId, "echo x > /baseline/README.md 2>&1; echo code=$?");
        Assert.DoesNotContain("code=0", tamper.Stdout);
    }

    [DockerFact]
    public async Task EachStackHasItsImageAndRunsAsTheSandboxUser()
    {
        using var f = new SandboxFixture();
        var py = Directory.CreateTempSubdirectory("krevu-sbx-py-").FullName;
        var cs = Directory.CreateTempSubdirectory("krevu-sbx-cs-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(py, "requirements.txt"), "pytest==8.4.2\n");
            File.WriteAllText(Path.Combine(py, "todo.py"), "def add(xs, x):\n    return xs + [x]\n");
            File.WriteAllText(Path.Combine(cs, "Todo.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>\n");
            foreach (var (folder, stack, version, expect) in new[] { (f.Project, "node", "node --version", "v24."), (py, "python", "python --version", "Python 3.12."), (cs, "dotnet", "dotnet --version", "10.0.") })
            {
                var run = f.RunId + stack[..2];
                var spec = await f.Sandbox.CreateAsync(run, folder);
                Assert.Equal(stack, spec.Stack);
                var r = await f.Sandbox.ExecAsync(run, version + " && id -un", TimeSpan.FromSeconds(60));
                Assert.Equal(0, r.ExitCode);
                Assert.StartsWith(expect, r.Stdout);
                Assert.EndsWith("krevu\n", r.Stdout);
                await f.Sandbox.DestroyAsync(run);
            }
            Assert.Equal("python -m pytest -q -rA -p no:cacheprovider", SandboxSpec.Detect(py).Test);
            Assert.Null(SandboxSpec.Detect(py).InstallProblem);
            File.WriteAllText(Path.Combine(py, "requirements.txt"), "pytest>=8\n");
            Assert.Contains("not pinned: pytest>=8", SandboxSpec.Detect(py).InstallProblem);
        }
        finally
        {
            Directory.Delete(py, true);
            Directory.Delete(cs, true);
        }
        Assert.Empty(await f.Sandbox.ContainersAsync());
    }

    [DockerFact]
    public async Task OrphansFromACrashAreRemovedOnStart()
    {
        using var f = new SandboxFixture();
        await f.Sandbox.CreateAsync(f.RunId, f.Project);
        await f.Sandbox.CreateAsync(f.RunId + "b", f.Project);
        Assert.Equal(2, (await f.Sandbox.ContainersAsync()).Count);
        // A new API on the same data folder (same instance) starts: it knows none of them.
        var restarted = f.Make(f.Sandbox.Options.Instance);
        Assert.Equal(2, await restarted.CleanupOrphansAsync());
        Assert.Empty(await restarted.ContainersAsync());
        Assert.False(restarted.Exists(f.RunId));
    }

    [DockerFact]
    public async Task CreateAllowsEmptyProjectFolderWithoutTarShortRead()
    {
        using var f = new SandboxFixture();
        var emptyDir = Directory.CreateTempSubdirectory("krevu-empty-proj-").FullName;
        try
        {
            var spec = await f.Sandbox.CreateAsync(f.RunId, emptyDir);
            Assert.Equal("node", spec.Stack);
            Assert.Null(spec.Test);
            await f.Sandbox.WriteFileAsync(f.RunId, "index.html", "<h1>Fresh</h1>\n"u8.ToArray());
            await f.Sandbox.WriteFileAsync(f.RunId, "package.json", "{\"name\":\"fresh\",\"type\":\"module\",\"scripts\":{\"test\":\"node --test\"}}\n"u8.ToArray());
            var refreshed = await f.Sandbox.RefreshSpecAsync(f.RunId);
            Assert.Equal("npm test --silent", refreshed.Test);
            var r = await f.Sandbox.ExecAsync(f.RunId, "cat index.html", TimeSpan.FromSeconds(10));
            Assert.Equal(0, r.ExitCode);
            Assert.Contains("Fresh", r.Stdout);
            await f.Sandbox.DestroyAsync(f.RunId);
        }
        finally
        {
            try { Directory.Delete(emptyDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
