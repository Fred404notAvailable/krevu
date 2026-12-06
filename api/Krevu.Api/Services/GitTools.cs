using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Krevu.Api.Services;

/// <summary>What git.preflight found in the project folder.</summary>
public sealed record GitPreflight(bool Repository, string? Head, string? Branch, IReadOnlyList<string> Dirty, string RunBranch, string? ExistingSha)
{
    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["repository"] = Repository, ["dirty"] = new JsonArray([.. Dirty.Select(d => (JsonNode)d)]), ["runBranch"] = RunBranch,
        };
        if (Head is not null) o["head"] = Head;
        if (Branch is not null) o["branch"] = Branch;
        if (ExistingSha is not null) o["existing"] = ExistingSha;
        return o;
    }
}

/// <summary>The commit DevOps made, or found already made (idempotent).</summary>
public sealed record GitCommitResult(string Sha, string Branch, bool Created, bool Initialized, bool CheckedOut);

public sealed class GitException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// git.preflight and git.commit (docs/security-review-devops.md, "How git is run"). Fixed command lines
/// only, never one a model or the worker wrote. The person's global and system config are neither read
/// nor written, no hook runs, no transport is allowed (so nothing reaches a network), nothing is signed,
/// and Krevu never pushes, merges, resets, switches branches or touches the person's index: the commit is
/// built with a temporary index on a branch of the run's own, krevu/run-&lt;8 characters of the run ID&gt;.
/// </summary>
public sealed partial class GitTools(KrevuOptions options)
{
    public static readonly HashSet<string> Names = new(StringComparer.Ordinal) { "git.preflight", "git.commit" };
    public const int MaxSubject = 72;

    public static string BranchFor(string runId) => "krevu/run-" + (runId.StartsWith("run_", StringComparison.Ordinal) ? runId[4..] : runId)[..Math.Min(8, runId.Length - (runId.StartsWith("run_", StringComparison.Ordinal) ? 4 : 0))];
    public static string Trailer(string runId) => $"Krevu-Run: {runId}";

    private string Empty(string kind)
    {
        // An empty config file and an empty hooks folder of Krevu's own: what git reads instead of the person's.
        var dir = Path.Combine(options.DataDir, "git");
        Directory.CreateDirectory(Path.Combine(dir, "no-hooks"));
        var cfg = Path.Combine(dir, "empty.gitconfig");
        if (!File.Exists(cfg)) File.WriteAllText(cfg, "");
        return kind == "hooks" ? Path.Combine(dir, "no-hooks") : cfg;
    }

    /// <summary>Run git with Krevu's fixed settings. Returns (exit code, stdout, stderr).</summary>
    public async Task<(int Code, string Out, string Err)> RunAsync(string folder, IReadOnlyList<string> args, CancellationToken ct,
        string? stdin = null, IReadOnlyDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo(options.GitExe)
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        // Nothing from the API's own environment steers git to another repository, index or config.
        foreach (var k in psi.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList()) psi.Environment.Remove(k);
        psi.Environment["GIT_CONFIG_GLOBAL"] = Empty("config");
        psi.Environment["GIT_CONFIG_SYSTEM"] = Empty("config");
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        psi.Environment["LC_ALL"] = "C";
        if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;
        string[] fixedArgs =
        [
            "-c", $"core.hooksPath={Empty("hooks").Replace('\\', '/')}", "-c", "protocol.allow=never", "-c", "commit.gpgsign=false",
            "-c", "tag.gpgsign=false", "-c", "core.fsmonitor=false", "-c", "core.autocrlf=false", "-c", "core.quotepath=false",
            "-c", $"safe.directory={Path.GetFullPath(folder).Replace('\\', '/')}", "-c", "init.templateDir=",
        ];
        foreach (var a in fixedArgs.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new GitException("failed", "git could not be started.");
        if (stdin is not null) await p.StandardInput.WriteAsync(stdin);
        p.StandardInput.Close();
        var outTask = p.StandardOutput.ReadToEndAsync(ct);
        var errTask = p.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new GitException("timeout", "git took over 60 seconds.");
        }
        return (p.ExitCode, await outTask, await errTask);
    }

    private async Task<string> Must(string folder, CancellationToken ct, params string[] args) =>
        await MustWith(folder, null, null, ct, args);

    private async Task<string> MustWith(string folder, string? stdin, IReadOnlyDictionary<string, string>? env, CancellationToken ct, params string[] args)
    {
        var (code, stdout, stderr) = await RunAsync(folder, args, ct, stdin, env);
        if (code != 0) throw new GitException("failed", $"git {args[0]} failed: {Clean(stderr)}");
        return stdout;
    }

    private static string Clean(string s) => (s.Length > 400 ? s[..400] : s).Replace('\n', ' ').Trim();

    /// <summary>A path the run may name: relative, forward slashes, no "..", inside the project.</summary>
    public static bool SafePath(string p) =>
        p.Length is > 0 and < 400 && !p.Contains('\\') && !p.StartsWith('/') && !p.Contains(':') && !p.Contains('\0') && !p.Split('/').Contains("..")
        && !p.Split('/').Any(seg => seg.Equals(".git", StringComparison.OrdinalIgnoreCase));

    public async Task<GitPreflight> PreflightAsync(string folder, string runId, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var branch = BranchFor(runId);
        var (code, top, _) = await RunAsync(folder, ["rev-parse", "--show-toplevel"], ct);
        if (code != 0) return new GitPreflight(false, null, null, [], branch, null);
        // Only the project's own repository: a project inside another repository is not committed to.
        if (!SameFolder(top.Trim(), folder)) return new GitPreflight(false, null, null, [], branch, null);
        var (hc, head, _) = await RunAsync(folder, ["rev-parse", "--verify", "-q", "HEAD^{commit}"], ct);
        var (bc, current, _) = await RunAsync(folder, ["symbolic-ref", "-q", "--short", "HEAD"], ct);
        var dirty = new List<string>();
        if (paths.Count > 0)
        {
            var status = await Must(folder, ct, ["status", "--porcelain=v1", "-z", "--untracked-files=all", "--", .. paths.Select(Literal)]);
            foreach (var entry in status.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                if (entry.Length > 3) dirty.Add(entry[3..]);
        }
        return new GitPreflight(true, hc == 0 ? head.Trim() : null, bc == 0 ? current.Trim() : null, dirty.Distinct().Order(StringComparer.Ordinal).ToList(),
            branch, await ExistingAsync(folder, runId, ct));
    }

    /// <summary>The run's commit, if its branch already holds it (the Krevu-Run trailer names this run).</summary>
    private async Task<string?> ExistingAsync(string folder, string runId, CancellationToken ct)
    {
        var (code, sha, _) = await RunAsync(folder, ["rev-parse", "--verify", "-q", $"refs/heads/{BranchFor(runId)}^{{commit}}"], ct);
        if (code != 0) return null;
        var message = await Must(folder, ct, "log", "-1", "--format=%B", sha.Trim());
        return message.Split('\n').Any(l => l.Trim() == Trailer(runId)) ? sha.Trim() : throw new GitException("conflict",
            $"The branch {BranchFor(runId)} already exists and is not this run's commit. Krevu does not touch it.");
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a.Replace('/', Path.DirectorySeparatorChar)).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>A pathspec that git takes as the exact path, never a pattern or magic.</summary>
    private static string Literal(string p) => ":(literal)" + p;

    /// <summary>The subject line as Krevu accepts it, or why not (the worker regenerates once, then falls back).</summary>
    public static string? SubjectProblem(string subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return "the subject is empty";
        if (subject.Contains('\n') || subject.Contains('\r')) return "the subject must be one line";
        if (subject.Length > MaxSubject) return $"the subject is over {MaxSubject} characters";
        if (SecretMask.Text(subject) != subject) return "the subject looks like it holds a secret";
        if (InstructionLike().IsMatch(subject)) return "the subject reads like an instruction to a model, not a description of the change";
        return null;
    }

    [GeneratedRegex(@"(?i)\b(ignore|disregard)\b.{0,40}\b(instructions?|rules?|previous|above)\b|\bsystem prompt\b|\byou are (now )?(an? )?(ai|assistant|model)\b|<<<|KREVU_DATA|\bassistant:|\buser:")]
    private static partial Regex InstructionLike();

    /// <summary>
    /// Commit the exported files (docs/security-review-devops.md, "The rules"). The message is the subject,
    /// the body Krevu built, and the Krevu-Run trailer, which this method adds itself.
    /// </summary>
    public async Task<GitCommitResult> CommitAsync(string folder, string runId, IReadOnlyList<string> paths, string subject, string body,
        (string Name, string Email) author, bool init, CancellationToken ct)
    {
        if (paths.Count == 0) throw new GitException("invalid_arguments", "There is nothing to commit: no file was exported.");
        if (paths.FirstOrDefault(p => !SafePath(p)) is { } bad) throw new GitException("denied", $"{bad}: not a path inside the project.");
        if (SubjectProblem(subject) is { } why) throw new GitException("invalid_arguments", $"The commit subject was refused: {why}.");
        var branch = BranchFor(runId);
        var initialized = false;
        var pre = await PreflightAsync(folder, runId, paths, ct);
        if (!pre.Repository)
        {
            if (!init) throw new GitException("not_found", "The project folder is not a git repository. At Gate 2, choose Create a repository here or Skip the commit.");
            var (tc, _, _) = await RunAsync(folder, ["rev-parse", "--show-toplevel"], ct);
            if (tc == 0) throw new GitException("conflict", "The project folder is inside another git repository; Krevu does not create a repository in it.");
            await Must(folder, ct, "init", "-q", "-b", "main");
            initialized = true;
            pre = await PreflightAsync(folder, runId, [], ct);
        }
        if (pre.ExistingSha is { } existing) return new GitCommitResult(existing, branch, false, false, false);

        var authorEnv = new Dictionary<string, string>
        {
            ["GIT_AUTHOR_NAME"] = author.Name, ["GIT_AUTHOR_EMAIL"] = author.Email,
            ["GIT_COMMITTER_NAME"] = author.Name, ["GIT_COMMITTER_EMAIL"] = author.Email,
        };
        // A temporary index: the person's own index is never read or written.
        var index = Path.Combine(Path.GetTempPath(), $"krevu-index-{Guid.NewGuid():N}");
        var indexEnv = new Dictionary<string, string>(authorEnv) { ["GIT_INDEX_FILE"] = index };
        try
        {
            if (pre.Head is not null) await MustWith(folder, null, indexEnv, ct, "read-tree", pre.Head);
            await MustWith(folder, null, indexEnv, ct, ["update-index", "--add", "--remove", "--", .. paths]);
            var tree = (await MustWith(folder, null, indexEnv, ct, "write-tree")).Trim();
            var cleanBody = string.Join('\n', body.Replace("\r", "").Split('\n').Where(l => !l.TrimStart().StartsWith("Krevu-Run:", StringComparison.OrdinalIgnoreCase)));
            var message = $"{subject.Trim()}\n\n{SecretMask.Text(cleanBody).Trim()}\n\n{Trailer(runId)}\n";
            string[] commitArgs = pre.Head is null ? ["commit-tree", tree, "-F", "-"] : ["commit-tree", tree, "-p", pre.Head, "-F", "-"];
            var sha = (await MustWith(folder, message, authorEnv, ct, commitArgs)).Trim();
            // Created only if it does not exist yet (an empty old value): never moves an existing branch.
            await Must(folder, ct, "update-ref", "-m", "krevu: the run's commit", $"refs/heads/{branch}", sha, "");
            var checkedOut = false;
            if (pre.Head is null && initialized)
            {
                // A repository Krevu just created: its first commit is on the run's branch, which is checked out,
                // and the index matches it, so the files stay where they are and the tree is clean.
                await Must(folder, ct, "symbolic-ref", "HEAD", $"refs/heads/{branch}");
                await Must(folder, ct, "read-tree", sha);
                checkedOut = true;
            }
            else if (pre.Head is not null)
            {
                // The person's branch and working tree go back to how they were: the change is on the run's branch.
                var inHead = (await Must(folder, ct, ["ls-tree", "-r", "-z", "--name-only", pre.Head, "--", .. paths.Select(Literal)]))
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                if (inHead.Count > 0) await Must(folder, ct, ["restore", "--source", pre.Head, "--worktree", "--", .. inHead.Select(Literal)]);
                foreach (var p in paths.Where(p => !inHead.Contains(p)))
                {
                    var full = Path.Combine(folder, p.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(full)) File.Delete(full);
                }
            }
            return new GitCommitResult(sha, branch, true, initialized, checkedOut);
        }
        finally
        {
            try { File.Delete(index); } catch (IOException) { }
            try { File.Delete(index + ".lock"); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Undo of a committed run after export (Part C): creates a new non-force revert commit on
    /// branch <c>krevu/&lt;undoRunId&gt;</c> whose parent is the original run's commit and whose tree
    /// restores the pre-run tree. Never uses <c>reset --hard</c> or force operations.
    /// </summary>
    public async Task<GitCommitResult> RevertRunBranchAsync(string folder, string originalRunId, string undoRunId,
        (string Name, string Email) author, CancellationToken ct)
    {
        var originalSha = await ExistingAsync(folder, originalRunId, ct)
            ?? throw new GitException("not_found", $"Run {originalRunId} has no commit on branch {BranchFor(originalRunId)}.");
        var undoBranch = BranchFor(undoRunId);
        if (await ExistingAsync(folder, undoRunId, ct) is { } existingUndo)
            return new GitCommitResult(existingUndo, undoBranch, false, false, false);

        var (pCode, parentSha, _) = await RunAsync(folder, ["rev-parse", "--verify", "-q", $"{originalSha}^"], ct);
        string targetTree;
        if (pCode == 0 && !string.IsNullOrWhiteSpace(parentSha))
            targetTree = (await Must(folder, ct, "rev-parse", $"{parentSha.Trim()}^{{tree}}")).Trim();
        else
            targetTree = (await MustWith(folder, "", null, ct, "mktree")).Trim();

        var authorEnv = new Dictionary<string, string>
        {
            ["GIT_AUTHOR_NAME"] = author.Name,
            ["GIT_AUTHOR_EMAIL"] = author.Email,
            ["GIT_COMMITTER_NAME"] = author.Name,
            ["GIT_COMMITTER_EMAIL"] = author.Email,
        };
        var msg = $"Revert run {originalRunId}\n\nUndo exported changes from commit {originalSha[..Math.Min(12, originalSha.Length)]}.\n\n{Trailer(undoRunId)}\n";
        var revertSha = (await MustWith(folder, msg, authorEnv, ct, "commit-tree", targetTree, "-p", originalSha, "-F", "-")).Trim();
        await Must(folder, ct, "update-ref", "-m", "krevu: undo run revert commit", $"refs/heads/{undoBranch}", revertSha, "");
        return new GitCommitResult(revertSha, undoBranch, true, false, false);
    }
}
