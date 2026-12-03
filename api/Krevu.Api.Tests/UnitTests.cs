using System.Text.Json.Nodes;
using Krevu.Api.Services;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

/// <summary>
/// Step 8 unit tests without a host: the tool policy and request-body validation.
/// (Path confinement: PathGuardTests. Seq: ApiTests, which need the database.)
/// </summary>
public sealed class ToolPolicyUnitTests : IDisposable
{
    private readonly string _workspace = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "krevu-policy-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    private readonly ToolPolicy _policy = new(new PathGuard([]), new ReadOnlyTools(VaultSettings.Load("none.yaml", Path.GetTempPath())),
        new WorkTools(new Krevu.Api.Sandbox.SandboxService(new Krevu.Api.Sandbox.SandboxOptions { Dir = ".", Instance = "unit" },
            new Krevu.Api.Sandbox.DockerCli(), new PathGuard([]), Microsoft.Extensions.Logging.Abstractions.NullLogger<Krevu.Api.Sandbox.SandboxService>.Instance)));

    public void Dispose() { try { Directory.Delete(_workspace, true); } catch (IOException) { } }

    [Theory]
    [InlineData("read_file", """{"path":"src/a.ts"}""", ToolDecision.Allowed)]
    [InlineData("list_files", """{"dir":"."}""", ToolDecision.Allowed)]
    [InlineData("search", """{"query":"todo"}""", ToolDecision.Allowed)]
    [InlineData("search", """{"query":"x","paths":["src","tests"]}""", ToolDecision.Allowed)]
    [InlineData("fs.read", """{"path":"src/a.ts"}""", ToolDecision.Allowed)]
    [InlineData("fs.list", """{"path":"."}""", ToolDecision.Allowed)]
    [InlineData("vault.search_skills", """{"query":"rest api"}""", ToolDecision.Allowed)]
    [InlineData("vault.read_skill", """{"name":"owasp-audit"}""", ToolDecision.Allowed)]
    [InlineData("fs.read", """{"path":"../x"}""", ToolDecision.Denied)]
    // Phase 3 has no write tool: anything else is denied, never put to the person.
    [InlineData("write_file", """{"path":"src/a.ts","content":"x"}""", ToolDecision.Denied)]
    [InlineData("fs.write", """{"path":"src/a.ts","content":"x"}""", ToolDecision.Denied)]
    [InlineData("run_command", """{"command":"npm test","cwd":"."}""", ToolDecision.Denied)]
    [InlineData("read_file", """{"path":"../outside.txt"}""", ToolDecision.Denied)]
    [InlineData("read_file", """{"path":"C:\\Windows\\win.ini"}""", ToolDecision.Denied)]
    [InlineData("read_file", """{"path":"\\\\server\\share\\a"}""", ToolDecision.Denied)]
    [InlineData("read_file", """{"path":"src/a.ts:secret"}""", ToolDecision.Denied)]
    [InlineData("search", """{"query":"x","paths":["src","../../etc"]}""", ToolDecision.Denied)]
    [InlineData("write_file", """{"path":"src/a.ts","destination":"..\\b.ts"}""", ToolDecision.Denied)]
    public void TheToolPolicyDecides(string tool, string args, ToolDecision expected)
    {
        var (decision, reason) = _policy.Decide(tool, JsonNode.Parse(args)!.AsObject(), _workspace);
        Assert.True(expected == decision, $"{tool} {args}: {decision} ({reason})");
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }
}

public class BodyValidationUnitTests
{
    [Theory]
    [InlineData("""{"projectId":"prj_1","prompt":"Build it"}""", true)]
    [InlineData("""{"projectId":"prj_1"}""", false)]                          // missing prompt
    [InlineData("""{"projectId":"prj_1","prompt":"Build it","x":1}""", false)] // unknown field
    [InlineData("""{"projectId":1,"prompt":"Build it"}""", false)]            // wrong type
    [InlineData("""[]""", false)]
    public void CreateChat(string json, bool valid) => Check<CreateChatRequest>(json, valid);

    [Theory]
    [InlineData("""{"decision":"approve"}""", true)]
    [InlineData("""{"decision":"reject","comment":"Use sessions."}""", true)]
    [InlineData("""{"decision":"maybe"}""", false)]
    [InlineData("""{}""", false)]
    public void ResolveGate(string json, bool valid) => Check<ResolveGateRequest>(json, valid);

    [Theory]
    [InlineData("""{"costCap":3}""", true)]
    [InlineData("""{"projectId":null}""", true)]
    [InlineData("""{"costCap":-1}""", false)]
    [InlineData("""{"costCap":"3"}""", false)]
    [InlineData("""{"modelKeys":[]}""", false)]
    public void PatchSettings(string json, bool valid) => Check<SettingsPatch>(json, valid);

    [Theory]
    [InlineData("""{"provider":"Anthropic","key":"sk-test-1"}""", true)]
    [InlineData("""{"provider":"Anthropic","key":""}""", false)]
    [InlineData("""{"provider":"Anthropic"}""", false)]
    public void StoreModelKey(string json, bool valid) => Check<StoreModelKeyRequest>(json, valid);

    private static void Check<T>(string json, bool valid) where T : class
    {
        if (valid) Assert.NotNull(KrevuJson.Read<T>(json));
        else Assert.ThrowsAny<Exception>(() => KrevuJson.Read<T>(json));
    }
}
