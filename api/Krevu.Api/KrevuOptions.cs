namespace Krevu.Api;

/// <summary>
/// Everything the API reads from configuration. Section "Krevu" in appsettings or
/// on the command line; the environment variables named here override the defaults.
/// </summary>
public sealed class KrevuOptions
{
    /// <summary>Where the database and logs live. Config Krevu:DataDir, else KREVU_DATA_DIR, else %LOCALAPPDATA%\Krevu.</summary>
    public required string DataDir { get; init; }

    /// <summary>The port on 127.0.0.1. Config Krevu:Port, else KREVU_API_PORT, else 5317. 0 picks a free one (tests).</summary>
    public required int Port { get; init; }

    /// <summary>Origins the browser may call from. Config Krevu:AllowedOrigins (comma separated), else KREVU_ALLOWED_ORIGINS.</summary>
    public required IReadOnlyList<string> AllowedOrigins { get; init; }

    /// <summary>"windows" (Credential Manager, the default) or "memory" (tests).</summary>
    public required string SecretStore { get; init; }

    /// <summary>The Krevu repository (holds contracts/, worker/ and vault-tools/).</summary>
    public required string RepoRoot { get; init; }

    /// <summary>vault-tools/devcrew.config.yaml: forbidden roots for workspaces.</summary>
    public required string VaultConfig { get; init; }

    public required WorkerOptions Worker { get; init; }

    /// <summary>The worker's engine: "graph" (the default) or "fake" (the Phase 2 script). Krevu:Worker:Env:KREVU_WORKER_ENGINE, else KREVU_WORKER_ENGINE.</summary>
    public string WorkerEngine => (Worker.Env.TryGetValue("KREVU_WORKER_ENGINE", out var e) ? e
        : Environment.GetEnvironmentVariable("KREVU_WORKER_ENGINE") ?? "graph").Trim().ToLowerInvariant() is { Length: > 0 } v ? v : "graph";

    /// <summary>"scripted" (the default: no key, no calls) or "deepseek". Config Krevu:Model:Mode, else KREVU_MODEL.</summary>
    public required string ModelMode { get; init; }

    /// <summary>The vault the tool gate reads (docs/vault-access.md). Krevu:Vault:DataDir, else KREVU_VAULT_DIR, else vault.data_dir.</summary>
    public required Services.VaultSettings Vault { get; init; }

    /// <summary>config/model.json (Krevu:Model:Config): provider, base URL, model, prices. docs/model.md.</summary>
    public required string ModelConfigPath { get; init; }

    private ModelConfigCache? _model;
    /// <summary>The real model's settings, read from <see cref="ModelConfigPath"/> on first use.</summary>
    public Services.ModelConfig Model => (_model ??= new ModelConfigCache(Services.ModelConfig.Load(ModelConfigPath))).Value;
    private sealed record ModelConfigCache(Services.ModelConfig Value);

    /// <summary>
    /// KREVU_EVAL=1 (or Krevu:Eval=true): the API accepts evaluation runs (StartRunRequest.eval), but only
    /// when its data folder is an evaluation folder too (<see cref="EvalDataDir"/>). docs/eval-plan.md.
    /// </summary>
    public bool Eval { get; init; }

    /// <summary>The data folder lies under a folder named "eval" (&lt;data&gt;\eval\...): never the person's own.</summary>
    public bool EvalDataDir => IsEvalFolder(DataDir);

    /// <summary>Evaluation runs are allowed: KREVU_EVAL=1 and an evaluation data folder.</summary>
    public bool EvalAllowed => Eval && EvalDataDir;

    public static bool IsEvalFolder(string dir) =>
        Path.GetFullPath(dir).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Any(p => string.Equals(p, "eval", StringComparison.OrdinalIgnoreCase));

    /// <summary>The host's git, for DevOps' commit (GitTools). Config Krevu:Git:Exe, else "git" on the PATH.</summary>
    public string GitExe { get; init; } = "git";

    public string DatabasePath => Path.Combine(DataDir, "krevu.db");
    public string LogDir => Path.Combine(DataDir, "logs");

    public const int DefaultPort = 5317;

    public static KrevuOptions Resolve(IConfiguration config)
    {
        var k = config.GetSection("Krevu");
        string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

        var dataDir = k["DataDir"] ?? Env("KREVU_DATA_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Krevu");
        var port = int.TryParse(k["Port"] ?? Env("KREVU_API_PORT"), out var p) ? p : DefaultPort;
        var origins = (k["AllowedOrigins"] ?? Env("KREVU_ALLOWED_ORIGINS"))?
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            ?? [$"http://127.0.0.1:{port}", $"http://localhost:{port}", "http://localhost:5173", "http://127.0.0.1:5173"];
        var repo = k["RepoRoot"] ?? FindRepoRoot();
        var w = k.GetSection("Worker");
        var m = k.GetSection("Model");
        var mode = (m["Mode"] ?? Env("KREVU_MODEL") ?? "scripted").Trim().ToLowerInvariant();
        if (mode is not ("scripted" or "deepseek")) throw new InvalidOperationException($"Unknown model mode \"{mode}\": use scripted or deepseek.");

        return new KrevuOptions
        {
            DataDir = Path.GetFullPath(dataDir),
            Port = port,
            AllowedOrigins = origins,
            SecretStore = k["SecretStore"] ?? (OperatingSystem.IsWindows() ? "windows" : "memory"),
            RepoRoot = repo,
            ModelMode = mode,
            GitExe = k["Git:Exe"] ?? "git",
            Eval = bool.TryParse(k["Eval"], out var ev) ? ev : Env("KREVU_EVAL") == "1",
            Vault = Services.VaultSettings.Load(k["VaultConfig"] ?? Path.Combine(repo, "vault-tools", "devcrew.config.yaml"),
                k["Vault:DataDir"] ?? Env("KREVU_VAULT_DIR")),
            ModelConfigPath = m["Config"] ?? Path.Combine(repo, "config", "model.json"),
            VaultConfig = k["VaultConfig"] ?? Path.Combine(repo, "vault-tools", "devcrew.config.yaml"),
            Worker = new WorkerOptions
            {
                Enabled = !bool.TryParse(w["Enabled"], out var en) || en,
                Python = w["Python"] ?? Path.Combine(repo, "worker", ".venv", "Scripts", "python.exe"),
                Args = w.GetSection("Args").Get<string[]>() is { Length: > 0 } a ? a : ["-m", "krevu_worker"],
                WorkingDir = w["WorkingDir"] ?? Path.Combine(repo, "worker"),
                Env = w.GetSection("Env").Get<Dictionary<string, string>>() ?? [],
                MaxBackoff = TimeSpan.FromSeconds(double.TryParse(w["MaxBackoffSeconds"], out var mb) ? mb : 30),
            },
        };
    }

    /// <summary>The first folder above the app that has contracts/schema.</summary>
    public static string FindRepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "contracts", "schema"))) return d.FullName;
        return Directory.GetCurrentDirectory();
    }
}

public sealed class WorkerOptions
{
    public bool Enabled { get; init; } = true;
    public required string Python { get; init; }
    public required IReadOnlyList<string> Args { get; init; }
    public required string WorkingDir { get; init; }
    /// <summary>Extra environment for the worker (the fake worker's scripted failures, for example). Never a secret.</summary>
    public IReadOnlyDictionary<string, string> Env { get; init; } = new Dictionary<string, string>();
    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(30);
}
