using System.Text.Json;
using System.Text.Json.Nodes;
using Krevu.Contracts;

namespace Krevu.Contracts.Tests;

/// <summary>
/// The contract fixtures (contracts/fixtures) in C#: every valid one reads,
/// writes back, and equals the original; every invalid one is refused.
/// </summary>
public class FixtureTests
{
    /// <summary>Fixture folder -> the type a message of that kind is read as.</summary>
    private static readonly Dictionary<string, Type> Kinds = new()
    {
        ["run-event"] = typeof(RunEvent),
        ["command"] = typeof(WorkerCommand),
        ["tool"] = typeof(ToolMessage),
        ["plan"] = typeof(Plan),
        ["run-summary"] = typeof(RunSummary),
        ["project"] = typeof(Project),
        ["attachment"] = typeof(Attachment),
        ["chat"] = typeof(Chat),
        ["settings"] = typeof(Settings),
    };

    /// <summary>"api.&lt;Body&gt;" is read as Krevu.Contracts.&lt;Body&gt;.</summary>
    private static Type KindType(string kind) => kind.StartsWith("api.")
        ? typeof(Contract).Assembly.GetType("Krevu.Contracts." + kind[4..]) ?? throw new InvalidOperationException("no type for " + kind)
        : Kinds[kind];

    private static string FixturesDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "contracts", "fixtures");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("contracts/fixtures not found above " + AppContext.BaseDirectory);
    }

    public static TheoryData<string> Valid() => Files("valid");
    public static TheoryData<string> Invalid() => Files("invalid");

    private static TheoryData<string> Files(string group)
    {
        var data = new TheoryData<string>();
        var dir = Path.Combine(FixturesDir(), group);
        foreach (var f in Directory.GetFiles(dir, "*.json", SearchOption.AllDirectories).Order())
            data.Add(Path.GetRelativePath(dir, f).Replace('\\', '/'));
        return data;
    }

    private static object Read(string kind, string json)
    {
        var read = typeof(KrevuJson).GetMethod(nameof(KrevuJson.Read))!.MakeGenericMethod(KindType(kind));
        try
        {
            return read.Invoke(null, [json])!;
        }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null)
        {
            throw e.InnerException;
        }
    }

    [Theory]
    [MemberData(nameof(Valid))]
    public void ValidFixtureRoundTrips(string file)
    {
        var kind = file.Split('/')[0];
        var json = File.ReadAllText(Path.Combine(FixturesDir(), "valid", file));
        var message = Read(kind, json);
        var back = JsonSerializer.Serialize(message, KindType(kind), KrevuJson.Options);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(back)),
            $"{file} changed on the way through C#:\n{back}");
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void InvalidFixtureIsRefused(string file)
    {
        var kind = file.Split('/')[0];
        var json = File.ReadAllText(Path.Combine(FixturesDir(), "invalid", file));
        Assert.ThrowsAny<JsonException>(() => Read(kind, json));
    }

    [Fact]
    public void EveryEventTypeIsAKnownDerivedType()
    {
        var derived = typeof(RunEvent).GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonDerivedTypeAttribute), false)
            .Cast<System.Text.Json.Serialization.JsonDerivedTypeAttribute>()
            .Select(a => (string)a.TypeDiscriminator!).ToHashSet();
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(FixturesDir(), "..", "schema", "run-event.schema.json")))!;
        var types = schema["$defs"]!["RunEventType"]!["enum"]!.AsArray().Select(n => (string)n!).ToHashSet();
        Assert.Equal(types.Order(), derived.Order());
    }

    [Fact]
    public void PlanRulesRefuseParallelTasksWritingOneFile()
    {
        var plan = KrevuJson.Read<Plan>(File.ReadAllText(Path.Combine(FixturesDir(), "valid", "plan", "plan.json")));
        Assert.Empty(PlanRules.Problems(plan));
        var clash = plan with { Tasks = [plan.Tasks[0] with { FilesAllowed = ["src/db.ts", "src/auth.ts"] }, plan.Tasks[1]] };
        Assert.Contains("tasks db and auth can run in parallel and both may write src/auth.ts", PlanRules.Problems(clash));
    }
}
