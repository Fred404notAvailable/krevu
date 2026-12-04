using System.Text.Json.Nodes;
using Krevu.Api.Services;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

/// <summary>
/// Step 8, test 1: a small to-do project in each stack (Node, .NET, Python), through the real API, the
/// graph worker on the scripted model, and the Docker sandbox: plan, approve, the Developer writes the
/// files, QA runs the project's real tests and they pass, Gate 2 shows the right diff, approve, and the
/// files appear in the project.
/// </summary>
[Trait("Category", "Docker")]
public sealed class StackRunTests : IDisposable
{
    private readonly VaultFixture _vault = new();
    private readonly List<string> _cleanup = [];

    public void Dispose()
    {
        _vault.Dispose();
        foreach (var p in _cleanup) try { File.Delete(p); } catch (IOException) { }
    }

    /// <summary>One stack: the project before, the plan, and what each task writes.</summary>
    public sealed record Stack(string Name, Dictionary<string, string> Project, JsonObject Plan, Dictionary<string, (string Path, string Content)[]> Writes, int Tests);

    private static JsonObject Task(string id, string sub, string[] files, string[] deps) => new()
    {
        ["id"] = id, ["title"] = $"Task {id}", ["description"] = $"Write {string.Join(", ", files)}.", ["subagent"] = sub,
        ["filesAllowed"] = new JsonArray([.. files.Select(f => (JsonNode)f)]), ["dependsOn"] = new JsonArray([.. deps.Select(d => (JsonNode)d)]),
        ["acceptance"] = new JsonArray("The tests pass"),
    };

    private static JsonObject Plan(params JsonObject[] tasks) => new() { ["summary"] = "A to-do list with add and done.", ["risks"] = new JsonArray(), ["tasks"] = new JsonArray(tasks) };

    public static Stack Node() => new("node",
        new()
        {
            ["package.json"] = """{ "name": "todo", "private": true, "type": "module", "scripts": { "build": "node --check src/todo.js", "test": "node --test --test-reporter=tap" } }""" + "\n",
            ["src/todo.js"] = "export const items = [];\n",
        },
        Plan(Task("list", "api_backend", ["src/todo.js"], []), Task("tests", "test_engineer", ["test/todo.test.js"], ["list"])),
        new()
        {
            ["list"] = [("src/todo.js", "export function add(list, text) {\n  return [...list, { text, done: false }];\n}\n\nexport function done(list, i) {\n  return list.map((t, j) => (j === i ? { ...t, done: true } : t));\n}\n")],
            ["tests"] = [("test/todo.test.js", "import { test } from 'node:test';\nimport assert from 'node:assert/strict';\nimport { add, done } from '../src/todo.js';\n\ntest('add', () => assert.deepEqual(add([], 'milk'), [{ text: 'milk', done: false }]));\ntest('done', () => assert.equal(done(add([], 'milk'), 0)[0].done, true));\n")],
        }, 2);

    public static Stack Python() => new("python",
        new()
        {
            ["todo.py"] = "ITEMS = []\n",
            ["README.md"] = "# todo\n",
        },
        Plan(Task("list", "api_backend", ["todo.py"], []), Task("tests", "test_engineer", ["test_todo.py"], ["list"])),
        new()
        {
            ["list"] = [("todo.py", "def add(items, text):\n    return items + [{\"text\": text, \"done\": False}]\n\n\ndef done(items, i):\n    return [dict(t, done=True) if j == i else t for j, t in enumerate(items)]\n")],
            ["tests"] = [("test_todo.py", "import unittest\n\nfrom todo import add, done\n\n\nclass TodoTests(unittest.TestCase):\n    def test_add(self):\n        self.assertEqual(add([], \"milk\"), [{\"text\": \"milk\", \"done\": False}])\n\n    def test_done(self):\n        self.assertTrue(done(add([], \"milk\"), 0)[0][\"done\"])\n\n\nif __name__ == \"__main__\":\n    unittest.main()\n")],
        }, 2);

    /// <summary>.NET without NuGet packages (the sandbox builds offline): the tests are a console program that prints TAP.</summary>
    public static Stack Dotnet() => new("dotnet",
        new()
        {
            [".krevu/sandbox.json"] = """{ "stack": "dotnet", "check": "dotnet build tests/TodoTests -nologo -v q -clp:ErrorsOnly", "test": "dotnet run --project tests/TodoTests -v q" }""" + "\n",
            ["src/Todo.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>\n</Project>\n",
            ["src/Todo.cs"] = "namespace Todo;\n\npublic static class List { }\n",
            ["tests/TodoTests/TodoTests.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>\n  <ItemGroup><ProjectReference Include=\"../../src/Todo.csproj\" /></ItemGroup>\n</Project>\n",
            ["tests/TodoTests/Program.cs"] = "System.Console.WriteLine(\"1..0\");\n",
        },
        Plan(Task("list", "api_backend", ["src/Todo.cs"], []), Task("tests", "test_engineer", ["tests/TodoTests/Program.cs"], ["list"])),
        new()
        {
            ["list"] = [("src/Todo.cs", "namespace Todo;\n\npublic sealed record Item(string Text, bool Done);\n\npublic static class List\n{\n    public static Item[] Add(Item[] items, string text) => [.. items, new Item(text, false)];\n    public static Item[] Done(Item[] items, int i) => [.. items.Select((t, j) => j == i ? t with { Done = true } : t)];\n}\n")],
            ["tests"] = [("tests/TodoTests/Program.cs", "using Todo;\n\nvar failed = 0;\nvar n = 0;\nvoid Test(string name, bool ok) { n++; System.Console.WriteLine((ok ? \"ok \" : \"not ok \") + n + \" - \" + name); if (!ok) failed++; }\nTest(\"add\", List.Add([], \"milk\").Single() == new Item(\"milk\", false));\nTest(\"done\", List.Done(List.Add([], \"milk\"), 0)[0].Done);\nSystem.Console.WriteLine(\"1..\" + n);\nreturn failed == 0 ? 0 : 1;\n")],
        }, 2);

    private static JsonArray Turns(params JsonObject[] turns) => new([.. turns]);
    private static JsonObject Calls(params (string Name, JsonObject Args)[] calls) => new()
    {
        ["tool_calls"] = new JsonArray([.. calls.Select(c => (JsonNode)new JsonObject { ["name"] = c.Name, ["arguments"] = c.Args })]),
    };

    /// <summary>The scripted model for the stack: the plan, and each task's writes then finish.</summary>
    private string Script(Stack s)
    {
        var script = new JsonObject
        {
            ["prompt_optimizer/select"] = new JsonArray(new JsonObject { ["json"] = new JsonObject { ["skills"] = new JsonArray(new JsonObject { ["name"] = "api-design-principles", ["reason"] = "A small API." }) } }),
            ["architect/plan"] = new JsonArray(new JsonObject { ["json"] = s.Plan.DeepClone() }),
        };
        foreach (var (task, writes) in s.Writes)
            script[$"developer/task:{task}"] = Turns(
                Calls([.. writes.Select(w => ("fs_write", new JsonObject { ["path"] = w.Path, ["content"] = w.Content }))]),
                Calls(("finish", new JsonObject { ["summary"] = $"{task} done" })));
        var path = Path.Combine(Path.GetTempPath(), $"krevu-script-{s.Name}-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, script.ToJsonString());
        _cleanup.Add(path);
        return path;
    }

    [DockerFact] public Task NodeToDo() => Run(Node());
    [DockerFact] public Task PythonToDo() => Run(Python());
    [DockerFact] public Task DotnetToDo() => Run(Dotnet());

    private async Task Run(Stack s)
    {
        using var f = new KrevuFactory(new()
        {
            ["Krevu:Worker:Enabled"] = "true",
            ["Krevu:Worker:Python"] = KrevuFactory.Python,
            ["Krevu:Worker:WorkingDir"] = Path.Combine(KrevuFactory.RepoRoot, "worker"),
            ["Krevu:Worker:Env:KREVU_WORKER_SPEED"] = "0",
            ["Krevu:Worker:Env:KREVU_WORKER_ENGINE"] = "graph",
            ["Krevu:Worker:Env:KREVU_MODEL_SCRIPT"] = Script(s),
            ["Krevu:Worker:MaxBackoffSeconds"] = "1",
            ["Krevu:Vault:DataDir"] = _vault.DataDir,
        }, kestrel: true);
        var c = f.CreateClient();
        var link = f.Service<Krevu.Api.Worker.WorkerLink>();
        await Wait.Until(() => link.State == Krevu.Api.Worker.WorkerState.Running, "the worker", f);

        var folder = Path.Combine(f.DataDir, "work", s.Name);
        foreach (var (p, content) in s.Project)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, p))!);
            File.WriteAllText(Path.Combine(folder, p), content);
        }
        // The project is a git repository on main, with another branch: neither may change.
        var git = f.Service<GitTools>();
        async Task<string> Git(params string[] args)
        {
            var (code, stdout, stderr) = await git.RunAsync(folder, args, CancellationToken.None);
            Assert.True(code == 0, $"git {string.Join(' ', args)}: {stderr}");
            return stdout.Trim();
        }
        await Git("init", "-q", "-b", "main");
        await Git("add", "-A");
        await Git("-c", "user.name=Person", "-c", "user.email=person@example.test", "commit", "-q", "-m", "the to-do project");
        await Git("branch", "other");
        var refsBefore = await Git("for-each-ref", "--format=%(refname) %(objectname)");
        var project = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "A to-do list" })));
        var start = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "A to-do list" })));
        Assert.True(start.Ok, $"{start.Reason}");
        var runId = start.RunId!;
        var before = WorkTree(folder);

        var gate1 = await GraphWait.For(f, c, runId, "gate.opened");
        await GraphWait.Answer(c, runId, gate1);
        var review = await GraphWait.For(f, c, runId, "gate.opened", 2, TimeSpan.FromMinutes(6));
        var events = await GraphWait.Events(c, runId);
        Assert.Equal(before, WorkTree(folder));

        // QA ran the project's own tests in the stack's sandbox, and they passed the first time.
        var passed = events.Single(e => (string)e["type"]! == "tests.passed")["payload"]!["results"]!.AsArray();
        Assert.Equal(s.Tests, passed.Count);
        Assert.DoesNotContain(events, e => (string)e["type"]! is "tests.failed" or "heal.attempt");

        // Gate 2: the diff is exactly what the tasks wrote.
        var opened = events.Last(e => (string)e["type"]! == "review.opened")["payload"]!;
        var written = s.Writes.Values.SelectMany(w => w).ToDictionary(w => w.Path, w => w.Content);
        var diff = opened["diff"]!.AsArray().ToDictionary(d => (string)d!["path"]!, d => d!);
        Assert.Equal(written.Keys.Order(StringComparer.Ordinal), diff.Keys.Order(StringComparer.Ordinal));
        foreach (var (p, content) in written)
        {
            var d = diff[p];
            Assert.Equal(s.Project.ContainsKey(p) ? "changed" : "added", (string)d["status"]!);
            Assert.Equal(content.TrimEnd('\n').Split('\n').Length - (s.Project.TryGetValue(p, out var old) ? CommonLines(old, content) : 0), (int)d["added"]!);
        }

        // Security found nothing open and Review approved.
        Assert.DoesNotContain(events.Last(e => (string)e["type"]! == "security.findings")["payload"]!["findings"]!.AsArray(),
            x => ((string?)x!["state"] ?? "open") == "open");
        Assert.Equal("approve", (string)events.Last(e => (string)e["type"]! == "review.verdict")["payload"]!["verdict"]!);
        Assert.True((bool)opened["git"]!["repository"]!);

        var answer = await c.PostAsync($"/api/runs/{runId}/gates/{review["payload"]!["gateId"]}", TestApi.Body(new JsonObject
        {
            ["decision"] = "approve", ["gitAuthor"] = new JsonObject { ["name"] = "Krevu Test", ["email"] = "krevu@example.test" },
        }));
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync());
        var finished = await GraphWait.For(f, c, runId, "run.finished");
        Assert.Null(finished["payload"]!["outcome"]);

        // The commit is on krevu/run-<id>, on top of main, with exactly the written files.
        var commit = (await GraphWait.Events(c, runId)).Single(e => (string)e["type"]! == "commit.created")["payload"]!;
        var branch = (string)commit["branch"]!;
        Assert.Equal(GitTools.BranchFor(runId), branch);
        Assert.Equal(await Git("rev-parse", "main"), await Git("rev-parse", $"{branch}^"));
        foreach (var (p, content) in written)
            Assert.Equal(content.TrimEnd('\n'), await Git("show", $"{branch}:{p}"));
        Assert.Equal(written.Keys.Order(StringComparer.Ordinal), (await Git("diff", "--name-only", "main", branch)).Split('\n').Order(StringComparer.Ordinal));
        // main, other and the working tree are as before; nothing was pushed (there is no remote to push to).
        Assert.Equal(refsBefore, string.Join('\n', (await Git("for-each-ref", "--format=%(refname) %(objectname)")).Split('\n')
            .Where(l => !l.StartsWith($"refs/heads/{branch} ", StringComparison.Ordinal))));
        Assert.Equal("main", await Git("symbolic-ref", "--short", "HEAD"));
        Assert.Equal("", await Git("status", "--porcelain"));
        Assert.Equal(before, WorkTree(folder));
        Assert.Equal("", await Git("remote"));
        await Wait.Until(async () => (await f.Service<Krevu.Api.Sandbox.SandboxService>().ContainersAsync()).Count == 0, "no container left", f);
    }

    /// <summary>The project's files and their hashes, without git's own folder.</summary>
    private static string WorkTree(string folder) => string.Join("\n", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .Select(p => Path.GetRelativePath(folder, p).Replace('\\', '/')).Where(p => !p.StartsWith(".git/", StringComparison.Ordinal))
        .Order(StringComparer.Ordinal).Select(p => p + ":" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, p))))));

    private static int CommonLines(string a, string b) =>
        a.TrimEnd('\n').Split('\n').Count(l => b.TrimEnd('\n').Split('\n').Contains(l));
}

/// <summary>Waiting on a run's events through the API (shared by the graph-run tests).</summary>
public static class GraphWait
{
    public static async Task<List<JsonObject>> Events(HttpClient c, string runId) =>
        JsonNode.Parse(await c.GetStringAsync($"/api/runs/{runId}/events"))!["events"]!.AsArray().Select(e => e!["event"]!.AsObject()).ToList();

    public static async Task<JsonObject> For(KrevuFactory f, HttpClient c, string runId, string type, int count = 1, TimeSpan? timeout = null)
    {
        List<JsonObject> events = [];
        await Wait.Until(async () => (events = await Events(c, runId)).Count(e => (string)e["type"]! == type) >= count
                                     || events.Any(e => (string)e["type"]! is "run.failed" or "run.stopped"),
            $"{type} #{count}", f, async () => string.Join(", ", (await Events(c, runId)).Select(e => (string)e["type"]!)), (int)(timeout?.TotalSeconds ?? 60));
        var hit = events.Where(e => (string)e["type"]! == type).Skip(count - 1).FirstOrDefault();
        Assert.True(hit is not null, $"the run ended first: {string.Join(", ", events.Select(e => (string)e["type"]!))} :: {events[^1].ToJsonString()}");
        return hit!;
    }

    public static async Task Answer(HttpClient c, string runId, JsonObject gate, string decision = "approve")
    {
        var body = new JsonObject { ["decision"] = decision };
        // Gate 2 in a folder that is not a repository asks what to do with the commit: these tests skip it.
        if ((string?)gate["payload"]!["kind"] == "review" && decision == "approve") body["commit"] = "skip";
        var res = await c.PostAsync($"/api/runs/{runId}/gates/{gate["payload"]!["gateId"]}", TestApi.Body(body));
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
    }
}
