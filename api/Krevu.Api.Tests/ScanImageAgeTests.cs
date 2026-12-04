using Krevu.Api.Sandbox;

namespace Krevu.Api.Tests;

/// <summary>Phase 6 Step A: scripts\rebuild-scan-image.ps1 rebuilds the very image the API scans with.</summary>
public class ScanImageAgeTests
{
    [Fact]
    public async Task TheRebuildScriptComputesTheApisScanImageTag()
    {
        var (code, output) = await ScriptRunner.RunAsync("rebuild-scan-image.ps1", ["-TagOnly"]);
        Assert.Equal(0, code);
        Assert.Equal(SandboxService.ScanImageTag(Path.Combine(KrevuFactory.RepoRoot, "sandbox")), output.Trim());
    }
}
