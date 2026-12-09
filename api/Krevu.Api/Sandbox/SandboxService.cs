using System.Collections.Concurrent;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using Krevu.Api.Services;

namespace Krevu.Api.Sandbox;

/// <summary>The sandbox's limits and names (docs/sandbox.md, "The policy").</summary>
public sealed class SandboxOptions
{
    /// <summary>sandbox/ in the repository: the images, the runner and the egress proxy.</summary>
    public required string Dir { get; init; }
    /// <summary>Labels this API's containers, so two APIs (two data folders) never touch each other's.</summary>
    public required string Instance { get; init; }
    /// <summary>The API's data folder, also a label (krevu.datadir): a test that killed its API removes what it left by it.</summary>
    public string DataDir { get; init; } = "";
    public string Memory { get; init; } = "2g";
    public string Cpus { get; init; } = "2";
    public int Pids { get; init; } = 512;
    public string TmpSize { get; init; } = "512m";
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(120);
    public TimeSpan InstallTimeout { get; init; } = TimeSpan.FromSeconds(300);
    public TimeSpan TestTimeout { get; init; } = TimeSpan.FromSeconds(300);
    /// <summary>stdout and stderr are each cut to this many bytes.</summary>
    public int OutputCap { get; init; } = 64 * 1024;
    /// <summary>Files bigger than this are not copied in.</summary>
    public long MaxFileBytes { get; init; } = 4 * 1024 * 1024;
    /// <summary>The registries the egress proxy lets through (Phase 0 proved them reachable).</summary>
    public IReadOnlyList<string> Registries { get; init; } = ["registry.npmjs.org", "api.nuget.org", "pypi.org", "files.pythonhosted.org"];

    public static string InstanceFor(string dataDir) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataDir).ToLowerInvariant())))[..12];
}

/// <summary>Why a sandbox call could not be done. The tool gate turns it into a tool error.</summary>
public sealed class SandboxException(string code, string message) : Exception(message)
{
    /// <summary>A ToolErrorCode on the wire: denied, not_found, invalid_arguments, failed or timeout.</summary>
    public string Code { get; } = code;
}

public sealed record ExecResult(int ExitCode, string Stdout, string Stderr, long DurationMs, bool TimedOut,
    long StdoutBytes, long StderrBytes, bool StdoutTruncated, bool StderrTruncated)
{
    /// <summary>137: the command was killed (the memory limit, or the host on timeout).</summary>
    public bool Killed => TimedOut || ExitCode == 137;
}

public sealed record FileDiff(string Path, string Status, int Added, int Removed, bool Binary, string? Before, string? After);

public sealed record ExportResult(IReadOnlyList<string> Written, IReadOnlyList<string> Deleted, IReadOnlyList<string> Conflicts, IReadOnlyList<string> Refused);

/// <summary>
/// One Docker container per run, holding a copy of the project (docs/sandbox.md). Everything
/// the Developer and QA do happens here; the project folder is read once at Create and written
/// only by Export, after Gate 2. Every path is checked twice: here (<see cref="SandboxPath"/>)
/// and inside the container (krevu-fs, which follows links).
/// </summary>
public class SandboxService(SandboxOptions options, DockerCli docker, IPathGuard guard, ILogger<SandboxService> log, LicencePolicy? licences = null)
{
    private const string Ws = "/workspace";
    private const string User = "1000:1000";
    private readonly ConcurrentDictionary<string, Box> _boxes = new();
    private readonly ConcurrentDictionary<string, Box> _previewBoxes = new();
    private readonly SemaphoreSlim _images = new(1, 1);
    private readonly SemaphoreSlim _egress = new(1, 1);
    private readonly SemaphoreSlim _create = new(1, 1);
    /// <summary>Runs that were stopped: no sandbox is made for them again, whatever a late tool call asks.</summary>
    private readonly ConcurrentDictionary<string, bool> _closed = new();

    private sealed class Box(string runId, string container, SandboxSpec spec, string project)
    {
        public string RunId { get; } = runId;
        public string Container { get; } = container;
        public SandboxSpec Spec { get; set; } = spec;
        public string Project { get; } = project;
        /// <summary>One network switch at a time per container.</summary>
        public SemaphoreSlim Net { get; } = new(1, 1);
    }

    public SandboxOptions Options => options;
    public DockerCli Docker => docker;

    public static string ContainerName(string runId) => "krevu-sbx-" + runId;
    /// <summary>The run's browser sidecar (Phase 7, docs/mcp-host.md): the Playwright MCP server and one browser.</summary>
    public static string BrowserName(string runId) => "krevu-mcp-" + runId;
    /// <summary>The run's IDE container (Part A spike, docs/ide-spike.md): code-server on --network none.</summary>
    public static string IdeName(string runId) => "krevu-ide-" + runId;
    private string EgressName => "krevu-egress-" + options.Instance;

    public Task<bool> AvailableAsync(CancellationToken ct = default) => docker.AvailableAsync(ct);

    /// <summary>The run's sandbox, if it exists in this API's memory.</summary>
    public SandboxSpec? SpecOf(string runId) => _boxes.TryGetValue(runId, out var b) ? b.Spec : null;
    public bool Exists(string runId) => _boxes.ContainsKey(runId);

    // ---------------- Create and Destroy ----------------

    /// <summary>Copies the project into a new container. A container left from before is replaced.</summary>
    public async Task<SandboxSpec> CreateAsync(string runId, string projectFolder, CancellationToken ct = default)
    {
        if (!await docker.AvailableAsync(ct)) throw new SandboxException("failed", "Docker is not running, so the sandbox cannot start.");
        if (guard.Check(projectFolder, ".") is { Inside: false } bad) throw new SandboxException("denied", $"The project folder is not allowed: {bad.Reason}.");
        if (!Directory.Exists(projectFolder)) throw new SandboxException("not_found", "The project folder does not exist any more.");
        var spec = SandboxSpec.Detect(projectFolder);
        var image = await EnsureImageAsync(spec.Stack, ct);
        var name = ContainerName(runId);
        await docker.RunAsync(["rm", "-f", "-v", name], timeout: TimeSpan.FromSeconds(30), ct: ct);

        List<string> args =
        [
            "run", "-d", "--name", name,
            "--label", "krevu.sandbox=1", "--label", $"krevu.instance={options.Instance}", "--label", $"krevu.run={runId}",
            "--label", $"krevu.datadir={options.DataDir}",
            "--init", "--network", "none", "--read-only",
            "--tmpfs", $"/tmp:rw,exec,nosuid,size={options.TmpSize}",
            "-v", Ws, "-v", "/baseline", "-v", "/home/krevu",
            "--memory", options.Memory, "--memory-swap", options.Memory, "--cpus", options.Cpus, "--pids-limit", options.Pids.ToString(),
            "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
            "-u", User, "-w", Ws,
            image, "sleep", "infinity",
        ];
        var run = await docker.RunAsync(args, timeout: TimeSpan.FromSeconds(60), ct: ct);
        if (!run.Ok) throw new SandboxException("failed", "The sandbox container did not start: " + Short(run.Stderr));

        try
        {
            // The project goes in twice: the working copy (owned by krevu) and the baseline the
            // diff compares against (owned by root and read-only, so commands cannot change it).
            await using (var tar = await ProjectTarAsync(projectFolder, 1000, ct))
            {
                if (tar is not null)
                {
                    var r = await docker.RunAsync(["exec", "-i", "-u", User, name, "tar", "-xf", "-", "-C", Ws], tar, TimeSpan.FromMinutes(5), ct: ct);
                    if (!r.Ok) throw new SandboxException("failed", "Copying the project in failed: " + Short(r.Stderr));
                }
            }
            await using (var tar = await ProjectTarAsync(projectFolder, 0, ct))
            {
                if (tar is not null)
                {
                    var r = await docker.RunAsync(["exec", "-i", "-u", "0:0", name, "tar", "-xf", "-", "-C", "/baseline"], tar, TimeSpan.FromMinutes(5), ct: ct);
                    if (!r.Ok) throw new SandboxException("failed", "Copying the baseline in failed: " + Short(r.Stderr));
                }
            }
            var ro = await docker.RunAsync(["exec", "-u", "0:0", name, "chmod", "-R", "a-w", "/baseline"], timeout: TimeSpan.FromSeconds(60), ct: ct);
            if (!ro.Ok) throw new SandboxException("failed", "The baseline could not be made read-only: " + Short(ro.Stderr));
        }
        catch
        {
            await docker.RunAsync(["rm", "-f", "-v", name], timeout: TimeSpan.FromSeconds(30), ct: CancellationToken.None);
            throw;
        }
        _boxes[runId] = new Box(runId, name, spec, projectFolder);
        log.LogInformation("Sandbox {Container} created ({Stack})", name, spec.Stack);
        return spec;
    }

    /// <summary>
    /// Re-reads project manifest files (.krevu/sandbox.json, package.json, requirements.txt, *.csproj) inside the
    /// container's /workspace so empty or greenfield projects gain Check/Test/Serve commands as soon as created.
    /// </summary>
    public virtual async Task<SandboxSpec> RefreshSpecAsync(string runId, CancellationToken ct = default)
    {
        var box = Get(runId);
        var updated = await DetectContainerSpecAsync(box.Container, ct);
        box.Spec = updated;
        return updated;
    }

    private async Task<SandboxSpec> DetectContainerSpecAsync(string containerName, CancellationToken ct)
    {
        var list = await ExecContainerAsync(containerName,
            "find . -maxdepth 4 -type f -not -path './node_modules/*' -not -path './.git/*' -not -path './bin/*' -not -path './obj/*' 2>/dev/null | sed 's|^\\./||'",
            TimeSpan.FromSeconds(10), ct);
        var files = new HashSet<string>(
            list.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        async Task<string?> TryReadTextAsync(string rel)
        {
            if (!files.Contains(rel)) return null;
            var cat = await ExecContainerAsync(containerName, $"head -c 65536 {Quote(rel)} 2>/dev/null", TimeSpan.FromSeconds(5), ct);
            return cat.ExitCode == 0 ? cat.Stdout : null;
        }
        var sandboxJson = await TryReadTextAsync(".krevu/sandbox.json");
        var packageJson = await TryReadTextAsync("package.json");
        var requirementsTxt = await TryReadTextAsync("requirements.txt");
        var pyprojectText = await TryReadTextAsync("pyproject.toml");
        var hasPyFiles = files.Any(f => f.EndsWith(".py", StringComparison.OrdinalIgnoreCase));
        var hasDotnetFiles = files.Any(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            || f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            || f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase));
        var csprojTexts = new List<string>();
        foreach (var cs in files.Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)))
            if (await TryReadTextAsync(cs) is { } txt) csprojTexts.Add(txt);
        return SandboxSpec.DetectFromTexts(
            sandboxJson, packageJson, files.Contains("package-lock.json"),
            requirementsTxt, pyprojectText, hasPyFiles, hasDotnetFiles, csprojTexts, files);
    }

    /// <summary>The run's sandbox, created from the project when it does not exist yet (the first write, a restart).</summary>
    public async Task<SandboxSpec> EnsureAsync(string runId, string projectFolder, CancellationToken ct = default)
    {
        if (_closed.ContainsKey(runId)) throw new SandboxException("failed", "The run was stopped; its sandbox is gone.");
        if (_boxes.TryGetValue(runId, out var b)) return b.Spec;
        await _create.WaitAsync(ct);    // two calls for one run (parallel tasks) must not both create it
        try
        {
            return _boxes.TryGetValue(runId, out b) ? b.Spec : await CreateAsync(runId, projectFolder, ct);
        }
        finally { _create.Release(); }
    }

    /// <summary>
    /// Stop: the container goes at once, which kills any command running in it (a test run, an
    /// install), and the run can never get a sandbox again.
    /// </summary>
    public Task CloseAsync(string runId, CancellationToken ct = default)
    {
        _closed[runId] = true;
        return DestroyAsync(runId, ct);
    }

    /// <summary>Raised when a run's sandbox is destroyed (the MCP host ends that run's sessions).</summary>
    public event Func<string, Task>? Destroyed;

    /// <summary>Removes the run's container and its volumes. Always safe to call.</summary>
    public async Task DestroyAsync(string runId, CancellationToken ct = default)
    {
        _boxes.TryRemove(runId, out _);
        if (Destroyed is { } destroyed)
            foreach (var h in destroyed.GetInvocationList().Cast<Func<string, Task>>())
            {
                try { await h(runId); }
                catch (Exception e) { log.LogWarning("Ending the MCP sessions of {Run} failed: {Error}", runId, e.Message); }
            }
        if (!await docker.AvailableAsync(ct)) return;
        // The browser and IDE sidecars share the sandbox's namespace/volumes: they go first, with everything running in them.
        await RemoveIdeAsync(runId, ct);
        await RemoveBrowserAsync(runId, ct);
        await RemovePostRunPreviewAsync(runId, ct);
        var r = await docker.RunAsync(["rm", "-f", "-v", ContainerName(runId)], timeout: TimeSpan.FromSeconds(60), ct: ct);
        if (r.Ok) log.LogInformation("Sandbox {Container} removed", ContainerName(runId));
    }

    // ---------------- the browser sidecar (Phase 7) ----------------

    /// <summary>The browser image's files: its Dockerfile, the locked MCP server, and the runner scripts.</summary>
    private static readonly string[] BrowserImageFiles =
    [
        Path.Combine("images", "browser", "Dockerfile"), Path.Combine("images", "browser", "package.json"),
        Path.Combine("images", "browser", "package-lock.json"), Path.Combine("runner", "krevu-run"), Path.Combine("runner", "krevu-fs"),
    ];

    public static string BrowserImageTag(string sandboxDir) => ImageTag(sandboxDir, "krevu-sandbox-browser", BrowserImageFiles);

    /// <summary>
    /// The run's browser sidecar, started when the run first needs it: the browser image, in the sandbox's network
    /// namespace (the sandbox has no network, so only its own localhost is reachable), with the sandbox's policy:
    /// non-root, read-only root, no capabilities, the same limits, and the same labels (so orphan cleanup finds it).
    /// Returns the container's name.
    /// </summary>
    public async Task<string> EnsureBrowserAsync(string runId, CancellationToken ct = default)
    {
        if (_closed.ContainsKey(runId)) throw new SandboxException("failed", "The run was stopped; its sandbox is gone.");
        if (!_boxes.ContainsKey(runId)) throw new SandboxException("not_found", "The run has no sandbox yet, so there is no page to look at.");
        var name = BrowserName(runId);
        var state = await docker.RunAsync(["inspect", "-f", "{{.State.Running}}", name], timeout: TimeSpan.FromSeconds(30), ct: ct);
        if (state.Ok && state.Text.Trim() == "true") return name;
        var image = await EnsureBuiltAsync("krevu-sandbox-browser", BrowserImageFiles, ct);
        await docker.RunAsync(["rm", "-f", "-v", name], timeout: TimeSpan.FromSeconds(30), ct: ct);
        var run = await docker.RunAsync(
        [
            "run", "-d", "--name", name,
            "--label", "krevu.sandbox=1", "--label", $"krevu.instance={options.Instance}", "--label", $"krevu.run={runId}",
            "--label", $"krevu.datadir={options.DataDir}", "--label", "krevu.mcp=playwright",
            "--init", "--network", $"container:{ContainerName(runId)}", "--read-only",
            "--tmpfs", $"/tmp:rw,exec,nosuid,size={options.TmpSize}", "--tmpfs", "/home/krevu:rw,nosuid,size=64m,uid=1000,gid=1000", "--shm-size", "256m",
            "--memory", options.Memory, "--memory-swap", options.Memory, "--cpus", options.Cpus, "--pids-limit", options.Pids.ToString(),
            "--cap-drop", "ALL", "--security-opt", "no-new-privileges", "-u", User,
            image, "sleep", "infinity",
        ], timeout: TimeSpan.FromSeconds(60), ct: ct);
        if (!run.Ok) throw new SandboxException("failed", "The browser sandbox did not start: " + Short(run.Stderr));
        log.LogInformation("Browser sandbox {Container} started for {Run}", name, runId);
        return name;
    }

    /// <summary>Removes the run's browser sidecar and everything running in it. Always safe to call.</summary>
    public async Task RemoveBrowserAsync(string runId, CancellationToken ct = default)
    {
        var r = await docker.RunAsync(["rm", "-f", "-v", BrowserName(runId)], timeout: TimeSpan.FromSeconds(60), ct: ct);
        if (r.Ok && r.Text.Trim().Length > 0) log.LogInformation("Browser sandbox {Container} removed", BrowserName(runId));
    }

    // ---------------- the IDE sidecar (Part A spike) ----------------

    private static readonly string[] IdeImageFiles =
    [
        Path.Combine("images", "ide", "Dockerfile"),
        Path.Combine("images", "ide", "krevu-ide-bridge"),
        Path.Combine("images", "ide", "krevu-ide-api-agent"),
        Path.Combine("images", "ide", "krevu-ide-settings.json"),
        Path.Combine("extensions", "krevu-assist", "package.json"),
        Path.Combine("extensions", "krevu-assist", "extension.js"),
        Path.Combine("runner", "krevu-run"),
        Path.Combine("runner", "krevu-fs"),
    ];

    public static string IdeImageTag(string sandboxDir) => ImageTag(sandboxDir, "krevu-sandbox-ide", IdeImageFiles);

    public sealed record IdeLaunchInfo(string ContainerName, long StartupMs, long ImageSizeBytes, string MemoryUsage);

    /// <summary>
    /// Starts the run's sandboxed IDE container (--network none, non-root, read-only root, no host mounts)
    /// sharing the run's sandbox /workspace copy, reachable ONLY via docker exec bridge on 127.0.0.1:8080.
    /// </summary>
    public async Task<IdeLaunchInfo> EnsureIdeAsync(string runId, string projectFolder, CancellationToken ct = default)
    {
        if (_closed.ContainsKey(runId)) throw new SandboxException("failed", "The run was stopped; its sandbox is gone.");
        await EnsureAsync(runId, projectFolder, ct);
        var name = IdeName(runId);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var state = await docker.RunAsync(["inspect", "-f", "{{.State.Running}}", name], timeout: TimeSpan.FromSeconds(30), ct: ct);
        var image = await EnsureBuiltAsync("krevu-sandbox-ide", IdeImageFiles, ct);
        var sizeRes = await docker.RunAsync(["image", "inspect", image, "--format", "{{.Size}}"], timeout: TimeSpan.FromSeconds(15), ct: ct);
        long.TryParse(sizeRes.Text.Trim(), out var imageBytes);

        if (!(state.Ok && state.Text.Trim() == "true"))
        {
            await docker.RunAsync(["rm", "-f", "-v", name], timeout: TimeSpan.FromSeconds(30), ct: ct);
            var startCmd = "mkdir -p /home/krevu/.local/share/code-server/User && cp /opt/krevu-ide-default-settings.json /home/krevu/.local/share/code-server/User/settings.json && exec code-server --bind-addr 127.0.0.1:8080 --auth none --disable-telemetry --disable-update-check --disable-workspace-trust --extensions-dir /opt/krevu-extensions --user-data-dir /home/krevu/.local/share/code-server /workspace";
            var run = await docker.RunAsync(
            [
                "run", "-d", "--name", name,
                "--label", "krevu.sandbox=1", "--label", $"krevu.instance={options.Instance}", "--label", $"krevu.run={runId}",
                "--label", $"krevu.datadir={options.DataDir}", "--label", "krevu.ide=1",
                "--init", "--network", "none", "--read-only",
                "--volumes-from", ContainerName(runId),
                "--tmpfs", "/tmp:rw,exec,nosuid,size=256m,uid=1000,gid=1000",
                "--tmpfs", "/home/krevu:rw,exec,nosuid,size=256m,uid=1000,gid=1000",
                "--memory", options.Memory, "--memory-swap", options.Memory, "--cpus", options.Cpus, "--pids-limit", options.Pids.ToString(),
                "--cap-drop", "ALL", "--security-opt", "no-new-privileges", "-u", User, "-w", Ws,
                "-e", "HOME=/home/krevu", "-e", "CI=1",
                image, "sh", "-c", startCmd,
            ], timeout: TimeSpan.FromSeconds(60), ct: ct);
            if (!run.Ok) throw new SandboxException("failed", "The IDE sandbox did not start: " + Short(run.Stderr));

            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            var ready = false;
            while (DateTimeOffset.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                var probe = await docker.RunAsync(["exec", "-u", User, name, "node", "-e", "const s=require('net').connect(8080,'127.0.0.1',()=>{s.end();process.exit(0)});s.on('error',()=>process.exit(1));"], timeout: TimeSpan.FromSeconds(5), ct: ct);
                if (probe.Ok) { ready = true; break; }
                await Task.Delay(250, ct);
            }
            if (!ready)
            {
                await RemoveIdeAsync(runId, CancellationToken.None);
                throw new SandboxException("failed", "The IDE server inside the sandbox did not start listening within 30 s.");
            }
        }
        sw.Stop();
        var statsRes = await docker.RunAsync(["stats", "--no-stream", "--format", "{{.MemUsage}}", name], timeout: TimeSpan.FromSeconds(15), ct: ct);
        return new IdeLaunchInfo(name, sw.ElapsedMilliseconds, imageBytes, statsRes.Ok ? statsRes.Text.Trim() : "unknown");
    }

    public async Task RemoveIdeAsync(string runId, CancellationToken ct = default)
    {
        var r = await docker.RunAsync(["rm", "-f", "-v", IdeName(runId)], timeout: TimeSpan.FromSeconds(60), ct: ct);
        if (r.Ok && r.Text.Trim().Length > 0) log.LogInformation("IDE sandbox {Container} removed", IdeName(runId));
    }

    /// <summary>Opens a stdio bidirectional bridge directly into the --network none IDE container's loopback 127.0.0.1:8080.</summary>
    public static System.Diagnostics.Process StartIdeBridge(string containerName)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("docker")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "exec", "-i", "-u", User, containerName, "/usr/local/bin/krevu-ide-bridge", "8080" })
            psi.ArgumentList.Add(a);
        return System.Diagnostics.Process.Start(psi) ?? throw new SandboxException("failed", "Could not start IDE bridge process.");
    }

    /// <summary>Opens the NDJSON agent bridge listening on 127.0.0.1:8081 inside the IDE container for extension->API requests.</summary>
    public static System.Diagnostics.Process StartIdeApiAgent(string containerName)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("docker")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "exec", "-i", "-u", User, containerName, "/usr/local/bin/krevu-ide-api-agent" })
            psi.ArgumentList.Add(a);
        return System.Diagnostics.Process.Start(psi) ?? throw new SandboxException("failed", "Could not start IDE API agent.");
    }

    /// <summary>Writes a UTF-8 file inside /tmp of the running IDE container (no-op if IDE container is not running).</summary>
    public async Task WriteIdeFileAsync(string runId, string containerPath, string content, CancellationToken ct = default)
    {
        var name = IdeName(runId);
        var state = await docker.RunAsync(["inspect", "-f", "{{.State.Running}}", name], timeout: TimeSpan.FromSeconds(5), ct: ct);
        if (!(state.Ok && state.Text.Trim() == "true")) return;
        var safePath = "'" + containerPath.Replace("'", "'\\''") + "'";
        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(content));
        await docker.RunAsync(["exec", "-i", "-u", User, name, "sh", "-c", $"umask 077 && cat > {safePath}"],
            stdin: ms, timeout: TimeSpan.FromSeconds(10), ct: ct);
    }

    /// <summary>Publishes the run's agent-edited relative paths into the IDE container for the extension badge/decoration watcher.</summary>
    public Task WriteIdeAgentEditedAsync(string runId, IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { paths, updatedAt = DateTimeOffset.UtcNow.ToString("O") });
        return WriteIdeFileAsync(runId, "/tmp/.krevu-agent-edited.json", json, ct);
    }

    /// <summary>On API start: every container and network of this instance is an orphan of a crash. Returns how many containers went.</summary>
    public async Task<int> CleanupOrphansAsync(CancellationToken ct = default)
    {
        _boxes.Clear();
        if (!await docker.AvailableAsync(ct)) return 0;
        var ps = await docker.RunAsync(["ps", "-aq", "--filter", $"label=krevu.instance={options.Instance}"], timeout: TimeSpan.FromSeconds(30), ct: ct);
        var ids = ps.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ids.Length > 0) await docker.RunAsync(["rm", "-f", "-v", .. ids], timeout: TimeSpan.FromSeconds(120), ct: ct);
        await docker.RunAsync(["network", "rm", EgressName], timeout: TimeSpan.FromSeconds(30), ct: ct);
        if (ids.Length > 0) log.LogInformation("Removed {Count} orphan sandbox containers", ids.Length);
        return ids.Length;
    }

    /// <summary>The containers this instance has now (tests: nothing is left behind).</summary>
    public async Task<IReadOnlyList<string>> ContainersAsync(CancellationToken ct = default)
    {
        var ps = await docker.RunAsync(["ps", "-a", "--format", "{{.Names}}", "--filter", $"label=krevu.instance={options.Instance}"], timeout: TimeSpan.FromSeconds(30), ct: ct);
        return ps.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>
    /// Prune exited or orphaned sandbox containers for this instance whose run is no longer active.
    /// Returns the number of removed containers.
    /// </summary>
    public async Task<int> PruneStaleAsync(IReadOnlySet<string> activeRunIds, CancellationToken ct = default)
    {
        if (!await docker.AvailableAsync(ct)) return 0;
        var ps = await docker.RunAsync(
            ["ps", "-a", "--format", "{{.ID}}\t{{.Label \"krevu.run\"}}\t{{.State}}", "--filter", $"label=krevu.instance={options.Instance}"],
            timeout: TimeSpan.FromSeconds(30),
            ct: ct);
        var removeIds = new List<string>();
        foreach (var line in ps.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('\t');
            if (parts.Length < 3) continue;
            var id = parts[0].Trim();
            var runId = parts[1].Trim();
            var state = parts[2].Trim();
            if (id.Length == 0) continue;
            var exited = !string.Equals(state, "running", StringComparison.OrdinalIgnoreCase);
            var orphan = runId.Length > 0 && !_boxes.ContainsKey(runId) && !activeRunIds.Contains(runId);
            if (exited || orphan) removeIds.Add(id);
        }
        if (removeIds.Count == 0) return 0;
        await docker.RunAsync(["rm", "-f", "-v", .. removeIds], timeout: TimeSpan.FromSeconds(120), ct: ct);
        log.LogInformation("Pruned {Count} stale sandbox containers", removeIds.Count);
        return removeIds.Count;
    }

    // ---------------- Exec ----------------

    /// <summary>
    /// Runs one command as krevu in /workspace, offline unless <paramref name="network"/> (deps.install
    /// only). The host enforces the timeout: it kills the command's process group, since Docker has no
    /// wall-clock limit of its own.
    /// </summary>
    public async Task<ExecResult> ExecAsync(string runId, string command, TimeSpan? timeout = null, bool network = false, CancellationToken ct = default)
    {
        var box = Get(runId);
        if (!network) return await RunInAsync(box, command, timeout ?? options.CommandTimeout, [], ct);
        await box.Net.WaitAsync(ct);
        try
        {
            await EnsureEgressAsync(ct);
            var off = await docker.RunAsync(["network", "disconnect", "none", box.Container], timeout: TimeSpan.FromSeconds(30), ct: ct);
            var on = await docker.RunAsync(["network", "connect", EgressName, box.Container], timeout: TimeSpan.FromSeconds(30), ct: ct);
            if (!on.Ok) throw new SandboxException("failed", "The install step could not reach the registry proxy: " + Short(on.Stderr + off.Stderr));
            var proxy = $"http://{EgressName}:3128";
            return await RunInAsync(box, command, timeout ?? options.InstallTimeout,
                ["HTTPS_PROXY=" + proxy, "https_proxy=" + proxy, "HTTP_PROXY=" + proxy, "http_proxy=" + proxy, "NO_PROXY=", "no_proxy="], ct);
        }
        finally
        {
            // Back offline, whatever happened.
            await docker.RunAsync(["network", "disconnect", "-f", EgressName, box.Container], timeout: TimeSpan.FromSeconds(30), ct: CancellationToken.None);
            await docker.RunAsync(["network", "connect", "none", box.Container], timeout: TimeSpan.FromSeconds(30), ct: CancellationToken.None);
            box.Net.Release();
        }
    }

    /// <summary>The container's network names (tests: back on none after an install).</summary>
    public async Task<IReadOnlyList<string>> NetworksAsync(string runId, CancellationToken ct = default)
    {
        var r = await docker.RunAsync(["inspect", "-f", "{{range $k, $v := .NetworkSettings.Networks}}{{$k}} {{end}}", ContainerName(runId)], timeout: TimeSpan.FromSeconds(30), ct: ct);
        return r.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>The container's environment as Docker reports it (tests: no secret in it).</summary>
    public async Task<string> InspectAsync(string runId, CancellationToken ct = default) =>
        (await docker.RunAsync(["inspect", ContainerName(runId)], timeout: TimeSpan.FromSeconds(30), ct: ct)).Text;

    private Task<ExecResult> RunInAsync(Box box, string command, TimeSpan timeout, IReadOnlyList<string> env, CancellationToken ct)
        => RunInContainerAsync(box.Container, command, timeout, env, ct);

    private Task<ExecResult> ExecContainerAsync(string containerName, string command, TimeSpan timeout, CancellationToken ct)
        => RunInContainerAsync(containerName, command, timeout, [], ct);

    private async Task<ExecResult> RunInContainerAsync(string containerName, string command, TimeSpan timeout, IReadOnlyList<string> env, CancellationToken ct)
    {
        List<string> args = ["exec", "-u", User, "-w", Ws];
        foreach (var e in env) { args.Add("-e"); args.Add(e); }
        args.AddRange([containerName, "krevu-run", options.OutputCap.ToString(), Ws, command]);
        string? pgid = null;
        var r = await docker.RunAsync(args, timeout: timeout, onFirstLine: line => { if (line.StartsWith("KREVU-PID ", StringComparison.Ordinal)) pgid = line[10..].Trim(); }, ct: ct);
        if (r.TimedOut)
        {
            // Kill the command and everything it started; it runs as krevu, so krevu can.
            if (pgid is not null && int.TryParse(pgid, out _))
                await docker.RunAsync(["exec", "-u", User, containerName, "kill", "-KILL", "-" + pgid], timeout: TimeSpan.FromSeconds(20), ct: CancellationToken.None);
            log.LogWarning("Sandbox {Container}: a command passed its {Seconds} s limit and was killed", containerName, (int)timeout.TotalSeconds);
            return new ExecResult(137, "", $"Killed after {timeout.TotalSeconds:0} s: the command passed its time limit.", (long)timeout.TotalMilliseconds, true, 0, 0, false, false);
        }
        return Parse(r);
    }

    internal static ExecResult Parse(DockerResult r)
    {
        var raw = r.Stdout;
        var text = Encoding.UTF8.GetString(raw);
        var at = text.IndexOf("KREVU-RESULT ", StringComparison.Ordinal);
        if (at < 0)
            return new ExecResult(r.ExitCode == 0 ? 1 : r.ExitCode, "", "The sandbox runner did not report: " + Short(r.Stderr), 0, false, 0, 0, false, false);
        // Byte offsets: the header line, then exactly out-shown bytes of stdout and err-shown of stderr.
        var headerStart = Encoding.UTF8.GetByteCount(text.AsSpan(0, at));
        var nl = Array.IndexOf(raw, (byte)'\n', headerStart);
        var f = Encoding.UTF8.GetString(raw, headerStart, nl - headerStart).Split(' ');
        int code = int.Parse(f[1]); long ms = long.Parse(f[2]), outTotal = long.Parse(f[3]), errTotal = long.Parse(f[4]);
        int outShown = int.Parse(f[5]), errShown = int.Parse(f[6]);
        var start = nl + 1;
        outShown = Math.Min(outShown, Math.Max(0, raw.Length - start));
        var stdout = Encoding.UTF8.GetString(raw, start, outShown);
        errShown = Math.Min(errShown, Math.Max(0, raw.Length - start - outShown));
        var stderr = Encoding.UTF8.GetString(raw, start + outShown, errShown);
        return new ExecResult(code, stdout, stderr, ms, false, outTotal, errTotal, outTotal > outShown, errTotal > errShown);
    }

    // ---------------- Files (the container's copy only) ----------------

    public async Task<byte[]> ReadFileAsync(string runId, string path, CancellationToken ct = default)
    {
        var (box, rel) = (Get(runId), Rel(path));
        var r = await docker.RunAsync(["exec", "-u", User, box.Container, "krevu-fs", "read", rel], timeout: TimeSpan.FromSeconds(30), ct: ct);
        FsError(r, path);
        return r.Stdout;
    }

    public async Task WriteFileAsync(string runId, string path, byte[] content, CancellationToken ct = default)
    {
        var (box, rel) = (Get(runId), Rel(path));
        if (rel == ".") throw new SandboxException("invalid_arguments", "Name a file to write.");
        using var input = new MemoryStream(content);
        var r = await docker.RunAsync(["exec", "-i", "-u", User, box.Container, "krevu-fs", "write", rel], input, TimeSpan.FromSeconds(30), ct: ct);
        FsError(r, path);
    }

    public async Task DeleteFileAsync(string runId, string path, CancellationToken ct = default)
    {
        var (box, rel) = (Get(runId), Rel(path));
        var r = await docker.RunAsync(["exec", "-u", User, box.Container, "krevu-fs", "delete", rel], timeout: TimeSpan.FromSeconds(30), ct: ct);
        FsError(r, path);
    }

    public async Task<IReadOnlyList<(string Name, bool Dir)>> ListAsync(string runId, string path, CancellationToken ct = default)
    {
        var (box, rel) = (Get(runId), Rel(path));
        var r = await docker.RunAsync(["exec", "-u", User, box.Container, "krevu-fs", "list", rel], timeout: TimeSpan.FromSeconds(30), ct: ct);
        FsError(r, path);
        return r.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l.Length > 2).Select(l => (l[2..], l[0] == 'd')).OrderBy(e => e.Item1, StringComparer.Ordinal).ToList();
    }

    private static void FsError(DockerResult r, string path)
    {
        if (r.Ok) return;
        throw r.ExitCode switch
        {
            3 => new SandboxException("denied", $"{path}: outside the workspace (it resolves through a link to somewhere else)."),
            4 => new SandboxException("not_found", $"{path} does not exist in the sandbox."),
            5 => new SandboxException("invalid_arguments", $"{path} is a folder, not a file."),
            _ => new SandboxException(r.TimedOut ? "timeout" : "failed", $"{path}: the sandbox could not do that ({Short(r.Stderr)})."),
        };
    }

    // ---------------- Diff and Export ----------------

    /// <summary>What the run changed: the working copy against the baseline copied in at Create.</summary>
    public async Task<IReadOnlyList<FileDiff>> DiffAsync(string runId, CancellationToken ct = default)
    {
        var box = Get(runId);
        var now = await ManifestAsync(box, Ws, ct);
        var then = await ManifestAsync(box, "/baseline", ct);
        var diffs = new List<FileDiff>();
        foreach (var path in now.Keys.Union(then.Keys).Order(StringComparer.Ordinal))
        {
            now.TryGetValue(path, out var a);
            then.TryGetValue(path, out var b);
            if (a == b) continue;
            var before = b is null ? null : await CatAsync(box, "/baseline/" + path, ct);
            var after = a is null ? null : await CatAsync(box, Ws + "/" + path, ct);
            var binary = (before is not null && LineDiff.IsBinary(before)) || (after is not null && LineDiff.IsBinary(after));
            string? bt = before is null || binary ? null : Encoding.UTF8.GetString(before), at = after is null || binary ? null : Encoding.UTF8.GetString(after);
            var (added, removed) = binary ? (0, 0) : LineDiff.Count(bt, at);
            diffs.Add(new FileDiff(path, b is null ? "added" : a is null ? "deleted" : "changed", added, removed, binary, bt, at));
        }
        return diffs;
    }

    /// <summary>The working copy's files (dependency and build folders left out), relative to /workspace.</summary>
    public async Task<IReadOnlyCollection<string>> FilesAsync(string runId, CancellationToken ct = default) =>
        (await ManifestAsync(Get(runId), Ws, ct)).Keys.ToList();

    /// <summary>Captures a size-capped snapshot of relative project files in /workspace.</summary>
    public async Task<Dictionary<string, byte[]>> SnapshotWorkspaceAsync(string runId, int maxFileBytes, int maxTotalBytes, CancellationToken ct = default)
    {
        var box = Get(runId);
        var manifest = await ManifestAsync(box, Ws, ct);
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var total = 0;
        foreach (var path in manifest.Keys.Order(StringComparer.Ordinal))
        {
            var data = await CatAsync(box, Ws + "/" + path, ct);
            if (data.Length > maxFileBytes) continue;
            if (total + data.Length > maxTotalBytes) break;
            result[path] = data;
            total += data.Length;
        }
        return result;
    }

    /// <summary>Restores /workspace in the run's sandbox to the exact file set in a saved snapshot.</summary>
    public async Task RestoreWorkspaceSnapshotAsync(string runId, string projectFolder, IReadOnlyDictionary<string, byte[]> targetFiles, CancellationToken ct = default)
    {
        await EnsureAsync(runId, projectFolder, ct);
        var box = Get(runId);
        var current = await ManifestAsync(box, Ws, ct);
        foreach (var path in current.Keys.Where(p => !targetFiles.ContainsKey(p)).OrderBy(p => p, StringComparer.Ordinal))
            await DeleteFileAsync(runId, path, ct);
        foreach (var (path, data) in targetFiles.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            await WriteFileAsync(runId, path, data, ct);
    }

    /// <summary>Starts or attaches to a web preview server inside the run's sandbox on 127.0.0.1:&lt;port&gt; (no host port exposed).</summary>
    public async Task<(string ContainerName, int Port)> EnsurePreviewServerAsync(string runId, string projectFolder, bool isFinished = false, CancellationToken ct = default)
    {
        Box box;
        if (_boxes.TryGetValue(runId, out var activeBox))
        {
            box = activeBox;
        }
        else if (isFinished || _closed.ContainsKey(runId))
        {
            box = await EnsurePostRunPreviewContainerAsync(runId, projectFolder, ct);
        }
        else
        {
            await EnsureAsync(runId, projectFolder, ct);
            box = Get(runId);
        }

        var existingPort = await FindListeningPortAsync(box.Container, box.Spec.Port ?? SandboxSpec.DefaultPort, ct);
        if (existingPort is { } alreadyListening)
            return (box.Container, alreadyListening);

        box.Spec = await DetectContainerSpecAsync(box.Container, ct);
        var (files, pkgText) = await InspectPreviewWorkspaceAsync(box.Container, ct);
        var (cmd, port) = SandboxSpec.ResolvePreviewCommand(box.Spec, files, pkgText, entry => ContainerFileLooksLikeServer(box.Container, entry, ct));
        var safeCmd = Quote(cmd);
        var start = await ExecContainerAsync(box.Container,
            $"setsid sh -c {safeCmd} >/tmp/krevu-preview.log 2>&1 </dev/null & echo $! >/tmp/krevu-preview.pid",
            TimeSpan.FromSeconds(20), ct);
        if (start.ExitCode != 0)
            throw new SandboxException("failed", "The preview server could not start: " + Short(start.Stderr));

        var deadline = DateTimeOffset.UtcNow.AddSeconds(12);
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (await FindListeningPortAsync(box.Container, port, ct) is { } livePort)
                return (box.Container, livePort);
            var alive = await ExecContainerAsync(box.Container,
                "[ -f /tmp/krevu-preview.pid ] && kill -0 $(cat /tmp/krevu-preview.pid) 2>/dev/null",
                TimeSpan.FromSeconds(5), ct);
            if (alive.ExitCode != 0)
            {
                var logTail = (await ExecContainerAsync(box.Container, "tail -n 12 /tmp/krevu-preview.log 2>/dev/null", TimeSpan.FromSeconds(5), ct)).Stdout.Trim();
                throw new SandboxException("failed", "The preview server exited before listening: " + Short(string.IsNullOrEmpty(logTail) ? "(no output)" : logTail));
            }
            await Task.Delay(250, ct);
        }
        var tail = (await ExecContainerAsync(box.Container, "tail -n 12 /tmp/krevu-preview.log 2>/dev/null", TimeSpan.FromSeconds(5), ct)).Stdout.Trim();
        throw new SandboxException("failed", $"The preview server inside the sandbox did not listen on 127.0.0.1:{port}." + (string.IsNullOrEmpty(tail) ? "" : " Log: " + Short(tail)));
    }

    public async Task RemovePostRunPreviewAsync(string runId, CancellationToken ct = default)
    {
        _previewBoxes.TryRemove(runId, out _);
        if (!await docker.AvailableAsync(ct)) return;
        var prevName = $"krevu-prev-{runId}";
        await docker.RunAsync(["rm", "-f", "-v", prevName], timeout: TimeSpan.FromSeconds(30), ct: ct);
    }

    public async Task StopPreviewServerAsync(string runId, CancellationToken ct = default)
    {
        if (_previewBoxes.ContainsKey(runId))
        {
            await RemovePostRunPreviewAsync(runId, ct);
            return;
        }
        if (_boxes.TryGetValue(runId, out var active))
        {
            await ExecContainerAsync(active.Container,
                "[ -f /tmp/krevu-preview.pid ] && kill -TERM -- -$(cat /tmp/krevu-preview.pid) 2>/dev/null; kill -TERM $(cat /tmp/krevu-preview.pid 2>/dev/null) 2>/dev/null; rm -f /tmp/krevu-preview.pid; true",
                TimeSpan.FromSeconds(15), ct);
        }
    }

    private async Task<Box> EnsurePostRunPreviewContainerAsync(string runId, string projectFolder, CancellationToken ct)
    {
        if (_previewBoxes.TryGetValue(runId, out var existing))
        {
            var running = await docker.RunAsync(["inspect", "-f", "{{.State.Running}}", existing.Container], timeout: TimeSpan.FromSeconds(15), ct: ct);
            if (running.Ok && running.Text.Trim() == "true") return existing;
            _previewBoxes.TryRemove(runId, out _);
        }
        if (!await docker.AvailableAsync(ct)) throw new SandboxException("failed", "Docker is not running, so the preview cannot start.");
        if (!Directory.Exists(projectFolder)) throw new SandboxException("not_found", "The project folder does not exist any more.");

        var spec = SandboxSpec.Detect(projectFolder);
        var image = await EnsureImageAsync(spec.Stack, ct);
        var name = $"krevu-prev-{runId}";
        await docker.RunAsync(["rm", "-f", "-v", name], timeout: TimeSpan.FromSeconds(30), ct: ct);
        List<string> args =
        [
            "run", "-d", "--name", name,
            "--label", "krevu.sandbox=1", "--label", $"krevu.instance={options.Instance}", "--label", $"krevu.run={runId}",
            "--label", $"krevu.datadir={options.DataDir}", "--label", "krevu.preview=1",
            "--init", "--network", "none", "--read-only",
            "--tmpfs", $"/tmp:rw,exec,nosuid,size={options.TmpSize}",
            "-v", Ws, "-v", "/home/krevu",
            "--memory", options.Memory, "--memory-swap", options.Memory, "--cpus", options.Cpus, "--pids-limit", options.Pids.ToString(),
            "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
            "-u", User, "-w", Ws,
            image, "sleep", "infinity",
        ];
        var run = await docker.RunAsync(args, timeout: TimeSpan.FromSeconds(60), ct: ct);
        if (!run.Ok) throw new SandboxException("failed", "The preview sandbox container did not start: " + Short(run.Stderr));
        try
        {
            await using var tar = await TryRunBranchTarAsync(projectFolder, runId, ct) ?? await ProjectTarAsync(projectFolder, 1000, ct);
            if (tar is not null)
            {
                var copy = await docker.RunAsync(["exec", "-i", "-u", User, name, "tar", "-xf", "-", "-C", Ws], stdin: tar, timeout: TimeSpan.FromMinutes(3), ct: ct);
                if (!copy.Ok) throw new SandboxException("failed", "Copying the project for preview failed: " + Short(copy.Stderr));
            }
        }
        catch
        {
            await docker.RunAsync(["rm", "-f", "-v", name], timeout: TimeSpan.FromSeconds(30), ct: CancellationToken.None);
            throw;
        }
        var box = new Box(runId, name, spec, projectFolder);
        _previewBoxes[runId] = box;
        return box;
    }

    private static async Task<Stream?> TryRunBranchTarAsync(string projectFolder, string runId, CancellationToken ct)
    {
        if (!Directory.Exists(Path.Combine(projectFolder, ".git"))) return null;
        var branch = GitTools.BranchFor(runId);
        var gitRef = $"refs/heads/{branch}";
        try
        {
            var verify = new System.Diagnostics.ProcessStartInfo("git")
            {
                WorkingDirectory = projectFolder,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            verify.ArgumentList.Add("rev-parse");
            verify.ArgumentList.Add("--verify");
            verify.ArgumentList.Add("-q");
            verify.ArgumentList.Add(gitRef);
            using (var p = System.Diagnostics.Process.Start(verify))
            {
                if (p is null) return null;
                await p.WaitForExitAsync(ct);
                if (p.ExitCode != 0) return null;
            }

            var archive = new System.Diagnostics.ProcessStartInfo("git")
            {
                WorkingDirectory = projectFolder,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            archive.ArgumentList.Add("archive");
            archive.ArgumentList.Add("--format=tar");
            archive.ArgumentList.Add(gitRef);
            using var proc = System.Diagnostics.Process.Start(archive);
            if (proc is null) return null;
            var ms = new MemoryStream();
            var copyTask = proc.StandardOutput.BaseStream.CopyToAsync(ms, ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            await Task.WhenAll(copyTask, errTask, proc.WaitForExitAsync(ct));
            if (proc.ExitCode != 0 || ms.Length == 0)
            {
                await ms.DisposeAsync();
                return null;
            }
            ms.Position = 0;
            return ms;
        }
        catch
        {
            return null;
        }
    }

    private async Task<(HashSet<string> Files, string? PackageJson)> InspectPreviewWorkspaceAsync(string containerName, CancellationToken ct)
    {
        var find = await ExecContainerAsync(containerName,
            "find . -maxdepth 3 -type f -not -path './node_modules/*' -not -path './.git/*' 2>/dev/null | sed 's|^\\./||' | head -n 300",
            TimeSpan.FromSeconds(10), ct);
        var files = new HashSet<string>(
            find.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        string? pkg = null;
        if (files.Contains("package.json"))
        {
            var cat = await ExecContainerAsync(containerName, "head -c 65536 package.json 2>/dev/null", TimeSpan.FromSeconds(5), ct);
            if (cat.ExitCode == 0) pkg = cat.Stdout;
        }
        return (files, pkg);
    }

    private bool ContainerFileLooksLikeServer(string containerName, string relPath, CancellationToken ct)
    {
        var r = ExecContainerAsync(containerName,
            $"grep -qE '(\\.listen\\(|app\\.listen|http\\.serve|Deno\\.serve|Bun\\.serve|FastAPI|Flask|uvicorn)' {Quote(relPath)} 2>/dev/null",
            TimeSpan.FromSeconds(5), ct).GetAwaiter().GetResult();
        return r.ExitCode == 0;
    }

    private async Task<int?> FindListeningPortAsync(string containerName, int preferredPort, CancellationToken ct)
    {
        var py = $"pref={preferredPort}; ports=[]\n" +
                 "for p in ('/proc/net/tcp','/proc/net/tcp6'):\n" +
                 " try:\n" +
                 "  for row in open(p).read().splitlines()[1:]:\n" +
                 "   cols=row.split()\n" +
                 "   if len(cols)>3 and cols[3]=='0A':\n" +
                 "    port=int(cols[1].split(':')[1],16)\n" +
                 "    if 1024<=port<=65535 and port not in ports: ports.append(port)\n" +
                 " except Exception: pass\n" +
                 "print(pref if pref in ports else (ports[0] if ports else ''))";
        var nodeCheck = $"const f=require('fs');const p={preferredPort};const ps=new Set();for(const k of ['/proc/net/tcp','/proc/net/tcp6']){{try{{for(const l of f.readFileSync(k,'utf8').split('\\n').slice(1)){{const c=l.trim().split(/\\s+/);if(c[3]==='0A'){{const pt=parseInt(c[1].split(':')[1],16);if(pt>=1024&&pt<=65535)ps.add(pt);}}}}}}catch{{}}}}console.log(ps.has(p)?p:(ps.values().next().value||''));";
        var r = await ExecContainerAsync(containerName, $"python3 -c {Quote(py)} 2>/dev/null || node -e {Quote(nodeCheck)} 2>/dev/null",
            TimeSpan.FromSeconds(5), ct);
        return int.TryParse(r.Stdout.Trim(), out var found) && found is >= 1024 and <= 65535 ? found : null;
    }

    private static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    /// <summary>Stdio TCP bridge into the main run sandbox container loopback port (no host port exposed).</summary>
    public static System.Diagnostics.Process StartPreviewBridge(string containerName, int port)
    {
        var script =
            $"if command -v node >/dev/null 2>&1; then " +
            $"exec node -e \"const net=require('net');const s=net.connect({port},'127.0.0.1',()=>{{process.stdin.pipe(s);s.pipe(process.stdout);}});s.on('end',()=>process.stdin.pause());s.on('error',()=>process.exit(1));\"; " +
            $"else exec python3 -c \"import socket,sys,threading;s=socket.create_connection(('127.0.0.1',{port}));" +
            $"threading.Thread(target=lambda:([s.sendall(d) for d in iter(lambda:sys.stdin.buffer.read1(8192),b'')],s.shutdown(socket.SHUT_WR)),daemon=True).start();" +
            $"[sys.stdout.buffer.write(d) or sys.stdout.buffer.flush() for d in iter(lambda:s.recv(8192),b'')]\"; fi";
        var psi = new System.Diagnostics.ProcessStartInfo("docker")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "exec", "-i", "-u", User, containerName, "sh", "-c", script })
            psi.ArgumentList.Add(a);
        return System.Diagnostics.Process.Start(psi) ?? throw new SandboxException("failed", "Could not start preview bridge process.");
    }

    /// <summary>The hash of each file under root (the diff, and Export's conflict check).</summary>
    private async Task<Dictionary<string, string>> ManifestAsync(Box box, string root, CancellationToken ct)
    {
        var r = await docker.RunAsync(["exec", "-u", User, box.Container, "krevu-fs", "manifest", root], timeout: TimeSpan.FromMinutes(2), ct: ct);
        if (!r.Ok) throw new SandboxException("failed", "Listing the sandbox's files failed: " + Short(r.Stderr));
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in r.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var sp = line.IndexOf("  ./", StringComparison.Ordinal);
            if (sp > 0) map[line[(sp + 4)..]] = line[..sp];
        }
        return map;
    }

    private async Task<byte[]> CatAsync(Box box, string full, CancellationToken ct)
    {
        var r = await docker.RunAsync(["exec", "-u", User, box.Container, "cat", "--", full], timeout: TimeSpan.FromSeconds(30), ct: ct);
        return r.Ok ? r.Stdout : [];
    }

    /// <summary>
    /// Copies the approved changes back into the project folder, through PathGuard. Only paths the
    /// diff has can be exported. A project file the person changed since the run started is a
    /// conflict and is left alone.
    /// </summary>
    public async Task<ExportResult> ExportAsync(string runId, IReadOnlyCollection<string> approvedPaths, CancellationToken ct = default)
    {
        var box = Get(runId);
        var diffs = (await DiffAsync(runId, ct)).ToDictionary(d => d.Path, StringComparer.Ordinal);
        var baseline = await ManifestAsync(box, "/baseline", ct);
        List<string> written = [], deleted = [], conflicts = [], refused = [];
        foreach (var asked in approvedPaths)
        {
            var (rel, problem) = SandboxPath.Normalize(asked);
            if (rel is null || problem is not null || !diffs.TryGetValue(rel, out var d)) { refused.Add(asked); continue; }
            var check = guard.Check(box.Project, rel);
            if (!check.Inside || check.FullPath is null) { refused.Add(rel); continue; }
            var target = check.FullPath;
            var current = File.Exists(target) ? Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(target, ct))) : null;
            baseline.TryGetValue(rel, out var was);
            if (current != was) { conflicts.Add(rel); continue; }
            if (d.Status == "deleted")
            {
                File.Delete(target);
                deleted.Add(rel);
            }
            else
            {
                var bytes = await CatAsync(box, Ws + "/" + rel, ct);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllBytesAsync(target, bytes, ct);
                written.Add(rel);
            }
        }
        log.LogInformation("Sandbox {Container}: exported {Written} written, {Deleted} deleted, {Conflicts} conflicts", box.Container, written.Count, deleted.Count, conflicts.Count);
        return new ExportResult(written, deleted, conflicts, refused);
    }

    // ---------------- images, egress, copy-in ----------------

    /// <summary>The scan image's files (docs/security-review-devops.md): the scanners, Krevu's rules, the OSV seed.</summary>
    private static readonly string[] ScanImageFiles =
    [
        Path.Combine("images", "scan", "Dockerfile"), Path.Combine("runner", "krevu-run"), Path.Combine("runner", "krevu-fs"),
        Path.Combine("scan", "krevu-scan"), Path.Combine("scan", "rules", "krevu.yaml"),
        Path.Combine("scan", "osv-seed", "package-lock.json"), Path.Combine("scan", "osv-seed", "requirements.txt"),
        Path.Combine("scan", "osv-seed", "packages.lock.json"), Path.Combine("scan", "osv-seed", "README.md"),
    ];

    /// <summary>
    /// Scans files of the run's sandbox with Semgrep, gitleaks and OSV-Scanner in a scan container of its own:
    /// no network, read-only root, the sandbox user and limits, removed after the scan. The files are copied
    /// across by tar; the scanners never see the run's container, the API or the host.
    /// </summary>
    public async Task<ScanResult> ScanAsync(string runId, IReadOnlyList<string> files, CancellationToken ct = default)
    {
        var box = Get(runId);
        var paths = files.Select(f => SandboxPath.Normalize(f).Path).Where(p => p is not null && p != ".").Cast<string>().Distinct().ToList();
        if (paths.Count == 0) return new ScanResult([], new Dictionary<string, string>(), null, []);
        var image = await EnsureBuiltAsync("krevu-sandbox-scan", ScanImageFiles, ct);
        var tar = await docker.RunAsync(["exec", "-u", User, "-w", Ws, box.Container, "tar", "-cf", "-", "--", .. paths], timeout: TimeSpan.FromMinutes(2), ct: ct);
        if (!tar.Ok) throw new SandboxException("failed", "The files to scan could not be read from the sandbox: " + Short(tar.Stderr));
        var name = $"krevu-scan-{runId}-{Guid.NewGuid().ToString("N")[..6]}";
        var run = await docker.RunAsync(
        [
            "run", "-d", "--name", name,
            "--label", "krevu.sandbox=1", "--label", $"krevu.instance={options.Instance}", "--label", $"krevu.run={runId}",
            "--label", $"krevu.datadir={options.DataDir}", "--label", "krevu.scan=1",
            "--init", "--network", "none", "--read-only", "--tmpfs", $"/tmp:rw,exec,nosuid,size={options.TmpSize}",
            "-v", "/scan", "-v", "/home/krevu",
            "--memory", options.Memory, "--memory-swap", options.Memory, "--cpus", options.Cpus, "--pids-limit", options.Pids.ToString(),
            "--cap-drop", "ALL", "--security-opt", "no-new-privileges", "-u", User,
            image, "sleep", "infinity",
        ], timeout: TimeSpan.FromSeconds(60), ct: ct);
        if (!run.Ok) throw new SandboxException("failed", "The scan container did not start: " + Short(run.Stderr));
        try
        {
            using (var input = new MemoryStream(tar.Stdout))
            {
                var put = await docker.RunAsync(["exec", "-i", "-u", User, name, "tar", "-xf", "-", "-C", "/scan"], input, TimeSpan.FromMinutes(2), ct: ct);
                if (!put.Ok) throw new SandboxException("failed", "The files could not be copied for the scan: " + Short(put.Stderr));
            }
            var limit = (int)Math.Max(30, options.CommandTimeout.TotalSeconds);
            var scan = await docker.RunAsync(["exec", "-u", User, name, "krevu-scan", limit.ToString()], timeout: TimeSpan.FromSeconds(limit * 3 + 60), ct: ct);
            if (scan.TimedOut) throw new SandboxException("timeout", "The scanners passed their time limit.");
            System.Text.Json.Nodes.JsonObject raw;
            try { raw = System.Text.Json.Nodes.JsonNode.Parse(scan.Text)!.AsObject(); }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or NullReferenceException)
            {
                throw new SandboxException("failed", "The scanners gave no result: " + Short(scan.Stderr));
            }
            return SecurityScan.Normalise(raw, paths, licences);
        }
        finally
        {
            await docker.RunAsync(["rm", "-f", "-v", name], timeout: TimeSpan.FromSeconds(60), ct: CancellationToken.None);
        }
    }

    /// <summary>The extractor image's files: its Dockerfile and offline extraction script (Phase 8).</summary>
    private static readonly string[] ExtractImageFiles =
    [
        Path.Combine("images", "extract", "Dockerfile"), Path.Combine("images", "extract", "krevu-extract"),
    ];

    public static string ExtractImageTag(string sandboxDir) => ImageTag(sandboxDir, "krevu-sandbox-extract", ExtractImageFiles);

    /// <summary>
    /// Extracts plain text from an attachment (or validates an image) inside a fresh offline container with strict
    /// resource limits and a host-enforced timeout. Always removes the container before returning.
    /// </summary>
    public virtual async Task<(bool Ok, string Kind, string Text, string? Error)> ExtractAttachmentAsync(
        string runId, byte[] bytes, string extension, TimeSpan timeout, CancellationToken ct = default)
    {
        if (!await docker.AvailableAsync(ct))
            return (false, "text", "", "Docker is not running, so attachment extraction cannot run in the sandbox.");
        var ext = extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();
        var image = await EnsureBuiltAsync("krevu-sandbox-extract", ExtractImageFiles, ct);
        var name = $"krevu-extract-{runId}-{Guid.NewGuid().ToString("N")[..6]}";
        var run = await docker.RunAsync(
        [
            "run", "-d", "--name", name,
            "--label", "krevu.sandbox=1", "--label", $"krevu.instance={options.Instance}", "--label", $"krevu.run={runId}",
            "--label", $"krevu.datadir={options.DataDir}", "--label", "krevu.extract=1",
            "--init", "--network", "none", "--read-only",
            "--tmpfs", "/tmp:rw,noexec,nosuid,size=64m",
            "--tmpfs", "/home/krevu:rw,nosuid,size=16m,uid=1000,gid=1000",
            "--memory", "512m", "--memory-swap", "512m", "--cpus", "1", "--pids-limit", "64",
            "--cap-drop", "ALL", "--security-opt", "no-new-privileges", "-u", User,
            image, "sleep", "infinity",
        ], timeout: TimeSpan.FromSeconds(60), ct: ct);
        if (!run.Ok) return (false, "text", "", "The extraction sandbox did not start: " + Short(run.Stderr));
        try
        {
            var entryName = "input" + ext;
            var ms = new MemoryStream();
            await using (var w = new TarWriter(ms, TarEntryFormat.Pax, leaveOpen: true))
            await using (var ds = new MemoryStream(bytes, writable: false))
            {
                await w.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, entryName) { Uid = 1000, Gid = 1000, Mode = (UnixFileMode)0b100_100_100, DataStream = ds }, ct);
            }
            ms.Position = 0;
            var put = await docker.RunAsync(["exec", "-i", "-u", User, name, "tar", "-xf", "-", "-C", "/tmp"], ms, TimeSpan.FromSeconds(60), ct: ct);
            if (!put.Ok) return (false, "text", "", "Could not copy attachment into extraction sandbox.");

            var exec = await docker.RunAsync(["exec", "-u", User, name, "krevu-extract", $"/tmp/{entryName}", ext], timeout: timeout, ct: ct);
            if (exec.TimedOut)
                return (false, "text", "", $"Extraction timed out after {(int)timeout.TotalSeconds} s.");
            System.Text.Json.Nodes.JsonObject? parsed = null;
            try { parsed = System.Text.Json.Nodes.JsonNode.Parse(exec.Text) as System.Text.Json.Nodes.JsonObject; }
            catch (System.Text.Json.JsonException) { }
            if (parsed is null)
                return (false, "text", "", "Extraction returned invalid output.");
            var ok = parsed["ok"]?.GetValue<bool>() == true;
            var kind = parsed["kind"]?.GetValue<string>() ?? "text";
            var text = parsed["text"]?.GetValue<string>() ?? "";
            var err = parsed["error"]?.GetValue<string>();
            return ok ? (true, kind, text, null) : (false, kind, "", err ?? "Could not extract this file.");
        }
        finally
        {
            await docker.RunAsync(["rm", "-f", "-v", name], timeout: TimeSpan.FromSeconds(30), ct: CancellationToken.None);
        }
    }

    /// <summary>Builds the stack's image once (tagged by a hash of its Dockerfile and scripts).</summary>
    public async Task<string> EnsureImageAsync(string stack, CancellationToken ct = default) =>
        await EnsureBuiltAsync($"krevu-sandbox-{stack}", [Path.Combine("images", stack, "Dockerfile"), Path.Combine("runner", "krevu-run"), Path.Combine("runner", "krevu-fs")], ct);

    /// <summary>The scan image's tag for the sandbox folder: scripts\rebuild-scan-image.ps1 computes the same one.</summary>
    public static string ScanImageTag(string sandboxDir) => ImageTag(sandboxDir, "krevu-sandbox-scan", ScanImageFiles);

    /// <summary>An image's tag: the repository and a hash of its files (each with LF line endings).</summary>
    public static string ImageTag(string sandboxDir, string repo, string[] files) =>
        $"{repo}:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", files.Select(f => f + "\n" + Lf(File.ReadAllText(Path.Combine(sandboxDir, f))))))))[..12];

    private async Task<string> EnsureBuiltAsync(string repo, string[] files, CancellationToken ct)
    {
        var tag = ImageTag(options.Dir, repo, files);
        await _images.WaitAsync(ct);
        try
        {
            if ((await docker.RunAsync(["image", "inspect", "--format", "{{.Id}}", tag], timeout: TimeSpan.FromSeconds(30), ct: ct)).Ok) return tag;
            // The build context holds only these files, each with LF line endings (scripts run in Linux).
            var ctx = Directory.CreateTempSubdirectory("krevu-build-");
            try
            {
                foreach (var f in files)
                {
                    var dest = Path.Combine(ctx.FullName, f);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    await File.WriteAllTextAsync(dest, Lf(await File.ReadAllTextAsync(Path.Combine(options.Dir, f), ct)), new UTF8Encoding(false), ct);
                }
                log.LogInformation("Building sandbox image {Tag}", tag);
                var b = await docker.RunAsync(["build", "-q", "-t", tag, "-f", Path.Combine(ctx.FullName, files[0]), ctx.FullName], timeout: TimeSpan.FromMinutes(20), ct: ct);
                if (!b.Ok) throw new SandboxException("failed", $"The {repo} image did not build: " + Short(b.Stderr));
            }
            finally { ctx.Delete(true); }
            return tag;
        }
        finally { _images.Release(); }
    }

    private static string Lf(string s) => s.Replace("\r\n", "\n");

    /// <summary>The internal network (no route out) and the allow-list proxy on it.</summary>
    private async Task EnsureEgressAsync(CancellationToken ct)
    {
        await _egress.WaitAsync(ct);
        try
        {
            var image = await EnsureBuiltAsync("krevu-egress", [Path.Combine("egress", "Dockerfile"), Path.Combine("egress", "proxy.py")], ct);
            if (!(await docker.RunAsync(["network", "inspect", EgressName], timeout: TimeSpan.FromSeconds(30), ct: ct)).Ok)
            {
                var n = await docker.RunAsync(["network", "create", "--internal", "--label", "krevu.sandbox=1", "--label", $"krevu.instance={options.Instance}",
                    "--label", $"krevu.datadir={options.DataDir}", EgressName], timeout: TimeSpan.FromSeconds(30), ct: ct);
                if (!n.Ok) throw new SandboxException("failed", "The sandbox network could not be created: " + Short(n.Stderr));
            }
            var running = await docker.RunAsync(["inspect", "-f", "{{.State.Running}}", EgressName], timeout: TimeSpan.FromSeconds(30), ct: ct);
            if (running.Text.Trim() == "true") return;
            await docker.RunAsync(["rm", "-f", EgressName], timeout: TimeSpan.FromSeconds(30), ct: ct);
            var p = await docker.RunAsync(
            [
                "run", "-d", "--name", EgressName, "--label", "krevu.sandbox=1", "--label", $"krevu.instance={options.Instance}",
                "--label", $"krevu.datadir={options.DataDir}",
                "--read-only", "--cap-drop", "ALL", "--security-opt", "no-new-privileges", "--memory", "128m", "--pids-limit", "64",
                "-e", "KREVU_EGRESS_ALLOW=" + string.Join(',', options.Registries), image,
            ], timeout: TimeSpan.FromSeconds(60), ct: ct);
            if (!p.Ok) throw new SandboxException("failed", "The registry proxy did not start: " + Short(p.Stderr));
            var c = await docker.RunAsync(["network", "connect", EgressName, EgressName], timeout: TimeSpan.FromSeconds(30), ct: ct);
            if (!c.Ok) throw new SandboxException("failed", "The registry proxy could not join the sandbox network: " + Short(c.Stderr));
            for (var i = 0; i < 50; i++)
            {
                if ((await docker.RunAsync(["logs", EgressName], timeout: TimeSpan.FromSeconds(10), ct: ct)).Text.Contains("READY", StringComparison.Ordinal)) return;
                await Task.Delay(100, ct);
            }
        }
        finally { _egress.Release(); }
    }

    /// <summary>The egress proxy's log: one ALLOW or DENY line per connection (tests).</summary>
    public async Task<string> EgressLogAsync(CancellationToken ct = default) =>
        (await docker.RunAsync(["logs", EgressName], timeout: TimeSpan.FromSeconds(10), ct: ct)).Text;

    /// <summary>
    /// The project as a tar archive: no dependency or build folders, no links (a link could point
    /// anywhere on the host), nothing over the size limit. Entries are owned by <paramref name="uid"/>.
    /// </summary>
    private async Task<Stream?> ProjectTarAsync(string folder, int uid, CancellationToken ct)
    {
        var count = 0;
        var ms = new MemoryStream();
        await using (var w = new TarWriter(ms, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (full, rel, dir) in Walk(folder, ""))
            {
                count++;
                if (dir)
                {
                    await w.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, rel + "/") { Uid = uid, Gid = uid, Mode = (UnixFileMode)0b111_101_101 }, ct);
                    continue;
                }
                await using var data = File.OpenRead(full);
                await w.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, rel) { Uid = uid, Gid = uid, Mode = (UnixFileMode)0b110_100_100, DataStream = data }, ct);
            }
        }
        if (count == 0)
        {
            await ms.DisposeAsync();
            return null;
        }
        ms.Position = 0;
        return ms;
    }

    /// <summary>Folders the copy leaves out: dependencies and build output, rebuilt in the sandbox.</summary>
    public static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
        { ".git", "node_modules", ".venv", "venv", "__pycache__", "bin", "obj", "dist", "build", ".vs", ".idea", "coverage", ".pytest_cache", ".mypy_cache" };

    private IEnumerable<(string Full, string Rel, bool Dir)> Walk(string dir, string prefix)
    {
        foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            if (entry.LinkTarget is not null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var rel = prefix.Length == 0 ? entry.Name : prefix + "/" + entry.Name;
            if (entry is DirectoryInfo d)
            {
                if (Skipped.Contains(d.Name)) continue;
                yield return (d.FullName, rel, true);
                foreach (var x in Walk(d.FullName, rel)) yield return x;
            }
            else if (entry is FileInfo f && f.Length <= options.MaxFileBytes)
                yield return (f.FullName, rel, false);
        }
    }

    private Box Get(string runId) =>
        _boxes.TryGetValue(runId, out var b) ? b : throw new SandboxException("failed", "This run has no sandbox (it was removed, or the API started again).");

    private static string Rel(string path)
    {
        var (rel, problem) = SandboxPath.Normalize(path);
        if (rel is null) throw new SandboxException("denied", $"{path}: {problem}.");
        return rel;
    }

    private static string Short(string s)
    {
        s = s.Trim().Replace('\n', ' ');
        return s.Length <= 300 ? s : s[..300] + "...";
    }
}

/// <summary>SandboxOptions from configuration (Krevu:Sandbox:*), with the defaults of docs/sandbox.md.</summary>
public static class SandboxOptionsFrom
{
    public static SandboxOptions Config(IConfiguration config, KrevuOptions o)
    {
        var s = config.GetSection("Krevu:Sandbox");
        TimeSpan Secs(string name, double fallback) => TimeSpan.FromSeconds(double.TryParse(s[name], out var v) ? v : fallback);
        return new SandboxOptions
        {
            Dir = s["Dir"] ?? Path.Combine(o.RepoRoot, "sandbox"),
            Instance = s["Instance"] ?? SandboxOptions.InstanceFor(o.DataDir),
            DataDir = o.DataDir,
            Memory = s["Memory"] ?? "2g",
            Cpus = s["Cpus"] ?? "2",
            Pids = int.TryParse(s["Pids"], out var p) ? p : 512,
            CommandTimeout = Secs("CommandTimeoutSeconds", 120),
            InstallTimeout = Secs("InstallTimeoutSeconds", 300),
            TestTimeout = Secs("TestTimeoutSeconds", 300),
            OutputCap = int.TryParse(s["OutputCap"], out var c) ? c : 64 * 1024,
        };
    }
}
