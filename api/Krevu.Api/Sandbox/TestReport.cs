using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Krevu.Api.Sandbox;

public sealed record TestCase(string Name, string Outcome);
public sealed record TestFailure(string Name, string Message, string? Location);

/// <summary>
/// A test run's result as data (test.run): passed, the tests by name, the first failure messages,
/// and the files the failures point at. Reads the formats the sandbox's stacks print: TAP
/// (node --test, and any runner that prints TAP), Python's unittest -v, pytest -rA, and
/// dotnet test's console logger. When none matches, the exit code alone decides.
/// </summary>
public sealed partial record TestReport(bool Passed, int ExitCode, bool TimedOut, string Format, IReadOnlyList<TestCase> Tests,
    IReadOnlyList<TestFailure> Failures, IReadOnlyList<string> FailingFiles, string Log, long DurationMs)
{
    public int PassedCount => Tests.Count(t => t.Outcome == "passed");
    public int FailedCount => Tests.Count(t => t.Outcome == "failed");
    public IReadOnlyList<string> Skipped => [.. Tests.Where(t => t.Outcome == "skipped").Select(t => t.Name)];

    /// <summary>Failures shown in full; the rest are counted.</summary>
    public const int MaxFailures = 5;
    /// <summary>The log's tail is kept, up to this many characters.</summary>
    public const int MaxLog = 8000;

    public static TestReport From(ExecResult r, IReadOnlyCollection<string> workspaceFiles)
    {
        var output = r.Stdout + (r.Stderr.Length > 0 ? "\n" + r.Stderr : "");
        var (format, tests, failures) = Tap(output) ?? Unittest(output) ?? Pytest(output) ?? Dotnet(output) ?? ("none", [], []);
        var passed = !r.TimedOut && r.ExitCode == 0 && !tests.Any(t => t.Outcome == "failed");
        if (!passed && failures.Count == 0)
            failures = [new TestFailure("(the test command)", r.TimedOut ? "The tests passed their time limit and were stopped." : $"The test command exited with code {r.ExitCode}.", null)];
        var log = output.Length > MaxLog ? "[...]\n" + output[^MaxLog..] : output;
        return new TestReport(passed, r.ExitCode, r.TimedOut, format, tests, failures, passed ? [] : FilesIn(output, failures, workspaceFiles), log, r.DurationMs);
    }

    public JsonObject ToJson() => new()
    {
        ["passed"] = Passed, ["exitCode"] = ExitCode, ["timedOut"] = TimedOut, ["format"] = Format,
        ["total"] = Tests.Count, ["passedCount"] = PassedCount, ["failedCount"] = FailedCount, ["skipped"] = new JsonArray([.. Skipped.Select(s => (JsonNode)s)]),
        ["tests"] = new JsonArray([.. Tests.Select(t => (JsonNode)new JsonObject { ["name"] = t.Name, ["outcome"] = t.Outcome })]),
        ["failures"] = new JsonArray([.. Failures.Take(MaxFailures).Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["message"] = Cut(f.Message, 1500), ["location"] = f.Location })]),
        ["moreFailures"] = Math.Max(0, Failures.Count - MaxFailures),
        ["failingFiles"] = new JsonArray([.. FailingFiles.Select(f => (JsonNode)f)]),
        ["log"] = Log, ["durationMs"] = DurationMs,
    };

    private static string Cut(string s, int n) => s.Length <= n ? s : s[..n] + "...";

    /// <summary>Workspace files named in the failures and the log ("/workspace/src/x.js:3", "src\x.py", "x.cs(12,5)").</summary>
    private static List<string> FilesIn(string output, IReadOnlyList<TestFailure> failures, IReadOnlyCollection<string> files)
    {
        var text = string.Join("\n", failures.Select(f => f.Message + "\n" + f.Location)) + "\n" + output;
        var found = new List<string>();
        foreach (Match m in PathLike().Matches(text))
        {
            var p = m.Value.Replace('\\', '/');
            if (p.StartsWith("file:///", StringComparison.Ordinal)) p = p[7..];
            if (p.StartsWith("/workspace/", StringComparison.Ordinal)) p = p[11..];
            p = p.TrimStart('.', '/');
            var hit = files.FirstOrDefault(f => f == p) ?? files.FirstOrDefault(f => p.Length > 3 && f.EndsWith("/" + p, StringComparison.Ordinal));
            if (hit is not null && !found.Contains(hit)) found.Add(hit);
        }
        return found;
    }

    [GeneratedRegex(@"(?:file:///)?[A-Za-z0-9_./\\-]*[A-Za-z0-9_-]\.(?:js|mjs|cjs|jsx|ts|tsx|mts|py|cs|fs|vb|json)\b")]
    private static partial Regex PathLike();

    // ---------------- TAP ----------------

    [GeneratedRegex(@"^(?<ind>\s*)(?<ok>not ok|ok)\s+\d+\s*(?:-\s*)?(?<name>[^#]*?)\s*(?:#\s*(?<dir>SKIP|TODO)\b.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TapLine();

    private static (string, List<TestCase>, List<TestFailure>)? Tap(string output)
    {
        var lines = output.Replace("\r\n", "\n").Split('\n');
        if (!lines.Any(l => TapLine().IsMatch(l))) return null;
        var tests = new List<TestCase>();
        var failures = new List<TestFailure>();
        for (var i = 0; i < lines.Length; i++)
        {
            var m = TapLine().Match(lines[i]);
            if (!m.Success) continue;
            // The YAML block after the line: node's type, error and location.
            var yaml = new List<string>();
            var j = i + 1;
            if (j < lines.Length && lines[j].Trim() == "---")
            {
                for (j++; j < lines.Length && lines[j].Trim() != "..."; j++) yaml.Add(lines[j]);
            }
            var block = string.Join("\n", yaml);
            if (Regex.IsMatch(block, @"^\s*type:\s*'suite'", RegexOptions.Multiline)) continue;   // a describe() block, not a test
            var name = m.Groups["name"].Value.Trim();
            var skipped = m.Groups["dir"].Success;
            var ok = m.Groups["ok"].Value.Equals("ok", StringComparison.OrdinalIgnoreCase);
            tests.Add(new TestCase(name, skipped ? "skipped" : ok ? "passed" : "failed"));
            if (!ok && !skipped)
            {
                var error = YamlValue(yaml, "error") ?? YamlValue(yaml, "message") ?? "failed";
                var expected = YamlValue(yaml, "expected");
                var actual = YamlValue(yaml, "actual");
                if (expected is not null || actual is not null) error += $"\nexpected: {expected}\nactual: {actual}";
                failures.Add(new TestFailure(name, error, YamlValue(yaml, "location")?.Trim('\'')));
            }
        }
        return ("tap", tests, failures);
    }

    /// <summary>A key's value in a TAP YAML block, folding a "|-" block into one text.</summary>
    private static string? YamlValue(List<string> yaml, string key)
    {
        for (var i = 0; i < yaml.Count; i++)
        {
            var t = yaml[i].TrimStart();
            if (!t.StartsWith(key + ":", StringComparison.Ordinal)) continue;
            var v = t[(key.Length + 1)..].Trim();
            if (v is "|-" or "|" or ">-" or ">")
            {
                var indent = yaml[i].Length - t.Length;
                var parts = new List<string>();
                for (var k = i + 1; k < yaml.Count && (yaml[k].Length - yaml[k].TrimStart().Length > indent || yaml[k].Trim().Length == 0); k++) parts.Add(yaml[k].Trim());
                return string.Join("\n", parts).Trim();
            }
            return v.Trim('\'', '"');
        }
        return null;
    }

    // ---------------- Python unittest -v ----------------

    [GeneratedRegex(@"^(?<name>\w+) \((?<where>[\w.]+)\)(?:\n.*?)? \.\.\. (?<res>ok|FAIL|ERROR|skipped.*|expected failure|unexpected success)$", RegexOptions.Multiline)]
    private static partial Regex UnittestLine();

    private static (string, List<TestCase>, List<TestFailure>)? Unittest(string output)
    {
        var text = output.Replace("\r\n", "\n");
        var ms = UnittestLine().Matches(text);
        if (ms.Count == 0) return null;
        var tests = ms.Select(m => new TestCase($"{m.Groups["where"].Value}", m.Groups["res"].Value switch
        {
            "ok" or "expected failure" => "passed",
            var s when s.StartsWith("skipped", StringComparison.Ordinal) => "skipped",
            _ => "failed",
        })).ToList();
        var failures = new List<TestFailure>();
        foreach (Match b in Regex.Matches(text, @"^={20,}\n(?:FAIL|ERROR): (?<name>\w+) \((?<where>[\w.]+)\)\n-{20,}\n(?<body>.*?)(?=\n={20,}|\n-{20,}\nRan )", RegexOptions.Multiline | RegexOptions.Singleline))
        {
            var body = b.Groups["body"].Value.Trim();
            var last = body.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? body;
            var loc = Regex.Matches(body, @"File ""(?<f>[^""]+)"", line (?<l>\d+)").LastOrDefault();
            failures.Add(new TestFailure(b.Groups["where"].Value, last, loc is null ? null : $"{loc.Groups["f"].Value}:{loc.Groups["l"].Value}"));
        }
        return ("unittest", tests, failures);
    }

    // ---------------- pytest -rA ----------------

    [GeneratedRegex(@"^(?<res>PASSED|FAILED|ERROR|SKIPPED|XFAIL|XPASS) (?<name>\S+)(?: - (?<msg>.*))?$", RegexOptions.Multiline)]
    private static partial Regex PytestLine();

    private static (string, List<TestCase>, List<TestFailure>)? Pytest(string output)
    {
        var ms = PytestLine().Matches(output.Replace("\r\n", "\n"));
        if (ms.Count == 0) return null;
        var tests = new List<TestCase>();
        var failures = new List<TestFailure>();
        foreach (Match m in ms)
        {
            var res = m.Groups["res"].Value;
            var name = m.Groups["name"].Value;
            tests.Add(new TestCase(name, res switch { "PASSED" or "XFAIL" => "passed", "SKIPPED" => "skipped", _ => "failed" }));
            if (res is "FAILED" or "ERROR" or "XPASS") failures.Add(new TestFailure(name, m.Groups["msg"].Success ? m.Groups["msg"].Value : res.ToLowerInvariant(), name.Split("::")[0]));
        }
        return ("pytest", tests, failures);
    }

    // ---------------- dotnet test (console logger, normal verbosity) ----------------

    [GeneratedRegex(@"^\s+(?<res>Passed|Failed|Skipped) (?<name>\S.*?)(?: \[[^\]]*\])?$", RegexOptions.Multiline)]
    private static partial Regex DotnetLine();

    private static (string, List<TestCase>, List<TestFailure>)? Dotnet(string output)
    {
        var text = output.Replace("\r\n", "\n");
        var ms = DotnetLine().Matches(text);
        if (ms.Count == 0) return null;
        var tests = ms.Select(m => new TestCase(m.Groups["name"].Value, m.Groups["res"].Value.ToLowerInvariant())).ToList();
        var failures = new List<TestFailure>();
        foreach (Match m in ms.Where(m => m.Groups["res"].Value == "Failed"))
        {
            var after = text[(m.Index + m.Length)..];
            var msg = Regex.Match(after, @"Error Message:\n(?<m>.*?)(?:\n\s*Stack Trace:|\n\s+(?:Passed|Failed|Skipped) |\z)", RegexOptions.Singleline);
            var loc = Regex.Match(after, @"in (?<f>/workspace/\S+?):line (?<l>\d+)");
            failures.Add(new TestFailure(m.Groups["name"].Value, msg.Success ? msg.Groups["m"].Value.Trim() : "failed", loc.Success ? $"{loc.Groups["f"].Value}:{loc.Groups["l"].Value}" : null));
        }
        return ("dotnet", tests, failures);
    }
}
