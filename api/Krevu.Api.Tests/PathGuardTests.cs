using System.Diagnostics;
using Krevu.Api.Services;

namespace Krevu.Api.Tests;

/// <summary>Step 4: path confinement.</summary>
public sealed class PathGuardTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "krevu-paths-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _ws;
    private readonly string _outside;
    private readonly string _forbiddenInside;
    private readonly PathGuard _guard;

    public PathGuardTests()
    {
        _ws = Path.Combine(_base, "Work");
        _outside = Path.Combine(_base, "Elsewhere");
        _forbiddenInside = Path.Combine(_ws, "vault-copy");
        foreach (var d in new[] { Path.Combine(_ws, "src"), _outside, _forbiddenInside }) Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(_ws, "src", "a.ts"), "x");
        File.WriteAllText(Path.Combine(_outside, "secret.txt"), "x");
        _guard = new PathGuard([KrevuFactory.RepoRoot]);
    }

    public void Dispose()
    {
        // Remove links first so deleting never follows them.
        foreach (var d in Directory.EnumerateFileSystemEntries(_base, "*", SearchOption.AllDirectories).OrderByDescending(p => p.Length))
            if (new FileInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(d);
        Directory.Delete(_base, recursive: true);
    }

    private bool Ok(string path, string? ws = null) => _guard.Check(ws ?? _ws, path).Inside;

    /// <summary>A directory symbolic link, or a junction where symbolic links need rights this user lacks.</summary>
    /// <summary>A directory symlink, or a junction when symlinks need admin rights (this machine).</summary>
    internal static string Link(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return "symlink";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var p = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
            p.WaitForExit();
            Assert.True(Directory.Exists(link), "could not create a link");
            return "junction";
        }
    }

    [Fact]
    public void PathsInsideTheWorkspaceAreAllowed()
    {
        Assert.True(Ok("src/a.ts"));
        Assert.True(Ok(@"src\new-file.ts"));
        Assert.True(Ok("./src/a.ts"));
        Assert.True(Ok(Path.Combine(_ws, "src", "a.ts")));
        Assert.True(Ok(_ws));
        Assert.Equal(Path.Combine(_ws, "src", "a.ts"), _guard.Check(_ws, "src/a.ts").FullPath, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void APathThatDiffersOnlyInCaseIsInside()
    {
        var upper = Path.Combine(_ws.ToUpperInvariant(), "SRC", "A.TS");
        Assert.NotEqual(Path.Combine(_ws, "src", "a.ts"), upper);
        Assert.True(Ok(upper));
        Assert.True(Ok(Path.Combine(_ws, "src", "a.ts"), _ws.ToLowerInvariant()));
    }

    [Theory]
    [InlineData("../Elsewhere/secret.txt", "'..' is not allowed")]
    [InlineData("src/../src/a.ts", "'..' is not allowed")]
    [InlineData(@"\\server\share\file.txt", "UNC paths are not allowed")]
    [InlineData("//server/share/file.txt", "UNC paths are not allowed")]
    [InlineData(@"\\?\C:\Windows\win.ini", "device paths are not allowed")]
    [InlineData(@"\\.\PhysicalDrive0", "device paths are not allowed")]
    [InlineData("CON", "'CON' is a device name")]
    [InlineData("src/nul.txt", "'nul.txt' is a device name")]
    [InlineData("COM1", "'COM1' is a device name")]
    [InlineData("src/a.ts:hidden", "alternate data streams are not allowed")]
    [InlineData("src/a.ts::$DATA", "alternate data streams are not allowed")]
    [InlineData("C:src", "drive-relative paths are not allowed")]
    [InlineData("src/a.ts.", "'a.ts.' ends with a dot or a space")]
    [InlineData("", "empty path")]
    public void DangerousShapesAreRefused(string path, string reason)
    {
        var check = _guard.Check(_ws, path);
        Assert.False(check.Inside);
        Assert.Equal(reason, check.Reason);
    }

    [Fact]
    public void PathsOutsideAreRefused()
    {
        Assert.False(Ok(Path.Combine(_outside, "secret.txt")));
        Assert.False(Ok(@"C:\Windows\win.ini"));
        // A sibling whose name starts with the workspace's is not inside it.
        Directory.CreateDirectory(_ws + "2");
        Assert.False(Ok(Path.Combine(_ws + "2", "a.ts")));
    }

    [Fact]
    public void ALinkInsideThatPointsOutIsRefused()
    {
        var kind = Link(Path.Combine(_ws, "escape"), _outside);
        var check = _guard.Check(_ws, "escape/secret.txt");
        Assert.False(check.Inside, kind);
        Assert.Equal("outside the workspace", check.Reason);
        Assert.False(Ok("escape"));
    }

    [Fact]
    public void ALinkInsideThatPointsInsideIsAllowed()
    {
        Link(Path.Combine(_ws, "alias"), Path.Combine(_ws, "src"));
        Assert.True(Ok("alias/a.ts"));
    }

    [Fact]
    public void AWorkspaceRootThatIsALinkWorks()
    {
        var linked = Path.Combine(_base, "LinkedWork");
        var kind = Link(linked, _ws);
        Assert.True(Ok("src/a.ts", linked), kind);
        Assert.True(Ok(Path.Combine(linked, "src", "a.ts"), linked));
        Assert.True(Ok(Path.Combine(_ws, "src", "a.ts"), linked));   // the real path, too
        Assert.False(Ok(Path.Combine(_outside, "secret.txt"), linked));
        Assert.False(Ok("../Elsewhere/secret.txt", linked));
    }

    [Fact]
    public void ForbiddenRootsAreRefusedInsideAndAsWorkspaces()
    {
        // A workspace that holds a forbidden folder is refused as a whole, so nothing in it is reachable.
        var strict = new PathGuard([KrevuFactory.RepoRoot, _forbiddenInside]);
        Assert.StartsWith("workspace: contains a forbidden folder", strict.WorkspaceProblem(_ws));
        Assert.False(strict.Check(_ws, "vault-copy/skill.md").Inside);
        Assert.False(strict.Check(_ws, "src/a.ts").Inside);
        // A path in a forbidden folder is refused whatever the workspace (here the forbidden folder's own parent is fine as a path root).
        Assert.StartsWith("workspace: inside a forbidden folder", strict.Check(_forbiddenInside, "skill.md").Reason);

        // The repo itself, a folder in it, and a folder holding it cannot be workspaces.
        Assert.NotNull(_guard.WorkspaceProblem(KrevuFactory.RepoRoot));
        Assert.NotNull(_guard.WorkspaceProblem(Path.Combine(KrevuFactory.RepoRoot, "web")));
        Assert.NotNull(_guard.WorkspaceProblem(Path.GetPathRoot(KrevuFactory.RepoRoot)!));
        Assert.NotNull(_guard.WorkspaceProblem(KrevuFactory.RepoRoot.ToUpperInvariant()));
        Assert.False(_guard.Check(KrevuFactory.RepoRoot, "README.md").Inside);
        Assert.Null(_guard.WorkspaceProblem(_outside));
    }

    [Fact]
    public void ForbiddenRootsComeFromTheVaultConfigPlusTheRepoAndTheVault()
    {
        var repo = KrevuFactory.RepoRoot;
        var roots = PathGuard.LoadForbiddenRoots(Path.Combine(repo, "vault-tools", "devcrew.config.yaml"), repo);
        Assert.Contains(roots, r => string.Equals(r, Path.GetFullPath(repo).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(roots, r => string.Equals(r, Path.GetFullPath("D:/krevu-vault"), StringComparison.OrdinalIgnoreCase)
            || Environment.GetEnvironmentVariable("KREVU_VAULT_DIR") is { Length: > 0 });
        Assert.Contains(roots, r => string.Equals(r, Path.GetFullPath("D:/UPS_workspace"), StringComparison.OrdinalIgnoreCase));

        var cfg = Path.Combine(_base, "cfg.yaml");
        File.WriteAllText(cfg, "vault:\n  data_dir: \"V:/vault\"   # comment\nmcp:\n  forbidden_roots:\n    - \"X:/one\"\n    - Y:/two\n  env_file: \".env\"\nother:\n  - Z:/not-this\n");
        var mine = PathGuard.LoadForbiddenRoots(cfg, repo);
        Assert.Contains(Path.GetFullPath("X:/one"), mine);
        Assert.Contains(Path.GetFullPath("Y:/two"), mine);
        Assert.DoesNotContain(Path.GetFullPath("Z:/not-this"), mine);
        if (Environment.GetEnvironmentVariable("KREVU_VAULT_DIR") is not { Length: > 0 }) Assert.Contains(Path.GetFullPath("V:/vault"), mine);
    }
}
