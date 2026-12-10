namespace Krevu.Api;

/// <summary>
/// Everything the API reads from configuration. Section "Krevu" in appsettings or
/// on the command line; the environment variables named here override the defaults.
/// </summary>
public sealed class KrevuOptions
{
    /// <summary>Where the database and logs live. Config Krevu:DataDir, else KREVU_DATA_DIR, else %LOCALAPPDATA%\Krevu.</summary>
    public required string DataDir { get; init; }

    /// <summary>The address to bind Kestrel to. Config Krevu:Host, else KREVU_API_HOST, else 127.0.0.1 (0.0.0.0 in containers).</summary>
    public string Host { get; init; } = "127.0.0.1";

    /// <summary>The port on Host. Config Krevu:Port, else KREVU_API_PORT, else 5317. 0 picks a free one (tests).</summary>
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

    /// <summary>"scripted" (the default: no key, no calls), "deepseek", or "groq". Config Krevu:Model:Mode, else KREVU_MODEL.</summary>
    public required string ModelMode { get; init; }

    /// <summary>True when Krevu uses a real external model provider ("deepseek" or "groq").</summary>
    public bool IsRealModel => ModelMode is "deepseek" or "groq";

    /// <summary>The vault the tool gate reads (docs/vault-access.md). Krevu:Vault:DataDir, else KREVU_VAULT_DIR, else vault.data_dir.</summary>
    public required Services.VaultSettings Vault { get; init; }

    /// <summary>config/model.json (Krevu:Model:Config): provider, base URL, model, prices. docs/model.md.</summary>
    public required string ModelConfigPath { get; init; }

    /// <summary>True when Krevu:Model:Config or KREVU_MODEL_CONFIG was explicitly overridden.</summary>
    public bool ModelConfigExplicit { get; init; }

    private ModelConfigCache? _model;
    /// <summary>The real model's settings, read from <see cref="ModelConfigPath"/> on first use.</summary>
    public Services.ModelConfig Model => (_model ??= new ModelConfigCache(Services.ModelConfig.Load(ModelConfigPath))).Value;
    private sealed record ModelConfigCache(Services.ModelConfig Value);

    /// <summary>
    /// Auto-routes AICredits keys (sk-live-...) to config/model.aicredits.json when using DeepSeek
    /// without an explicit KREVU_MODEL_CONFIG override.
    /// </summary>
    public string EffectiveModelConfigPath(string? apiKey)
    {
        if (!ModelConfigExplicit && ModelMode == "deepseek"
            && !string.IsNullOrWhiteSpace(apiKey)
            && apiKey.Trim().StartsWith("sk-live-", StringComparison.OrdinalIgnoreCase))
        {
            var aiCredits = Path.Combine(RepoRoot, "config", "model.aicredits.json");
            if (File.Exists(aiCredits)) return aiCredits;
        }
        return ModelConfigPath;
    }

    public Services.ModelConfig EffectiveModel(string? apiKey)
    {
        var path = EffectiveModelConfigPath(apiKey);
        return string.Equals(path, ModelConfigPath, StringComparison.OrdinalIgnoreCase)
            ? Model : Services.ModelConfig.Load(path);
    }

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

    /// <summary>Maximum concurrent executing runs (0 = unlimited). Config Krevu:MaxConcurrentRuns, else KREVU_MAX_CONCURRENT_RUNS.</summary>
    public int MaxConcurrentRuns { get; init; }

    /// <summary>Per-IP requests per minute allowed on sensitive mutation routes (0 = disabled). Config Krevu:RateLimitPerMinute, else KREVU_RATE_LIMIT_PER_MINUTE (default 120).</summary>
    public int RateLimitPerMinute { get; init; } = 120;

    /// <summary>Require user/passcode authentication on all /api routes even before the first user registers (KREVU_REQUIRE_AUTH=1).</summary>
    public bool RequireAuth { get; init; }

    /// <summary>Optional bootstrap admin email seeded on startup alongside AdminPassword (KREVU_ADMIN_EMAIL / KREVU_ADMIN_PASSWORD).</summary>
    public string? AdminEmail { get; init; }
    public string? AdminPassword { get; init; }

    public string DatabasePath => Path.Combine(DataDir, "krevu.db");
    public string LogDir => Path.Combine(DataDir, "logs");

    public const int DefaultPort = 5317;

    public static KrevuOptions Resolve(IConfiguration config)
    {
        var k = config.GetSection("Krevu");
        string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

        var dataDir = k["DataDir"] ?? Env("KREVU_DATA_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Krevu");
        var host = k["Host"] ?? Env("KREVU_API_HOST") ?? "127.0.0.1";
        var port = int.TryParse(k["Port"] ?? Env("KREVU_API_PORT"), out var p) ? p : DefaultPort;
        var origins = (k["AllowedOrigins"] ?? Env("KREVU_ALLOWED_ORIGINS"))?
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            ?? [$"http://127.0.0.1:{port}", $"http://localhost:{port}", "http://localhost:5173", "http://127.0.0.1:5173"];
        var repo = k["RepoRoot"] ?? FindRepoRoot();
        var w = k.GetSection("Worker");
        var m = k.GetSection("Model");
        var mode = (m["Mode"] ?? Env("KREVU_MODEL") ?? "scripted").Trim().ToLowerInvariant();
        if (mode is not ("scripted" or "deepseek" or "groq"))
            throw new InvalidOperationException($"Unknown model mode \"{mode}\": use scripted, deepseek, or groq.");
        var maxConcurrent = int.TryParse(k["MaxConcurrentRuns"] ?? Env("KREVU_MAX_CONCURRENT_RUNS"), out var mc) && mc > 0 ? mc : 0;
        var rateLimit = int.TryParse(k["RateLimitPerMinute"] ?? Env("KREVU_RATE_LIMIT_PER_MINUTE"), out var rl) && rl >= 0 ? rl : 120;
        var requireAuth = bool.TryParse(k["RequireAuth"], out var ra) ? ra : Env("KREVU_REQUIRE_AUTH") is "1" or "true";
        var adminEmail = k["AdminEmail"] ?? Env("KREVU_ADMIN_EMAIL");
        var adminPassword = k["AdminPassword"] ?? Env("KREVU_ADMIN_PASSWORD");

        return new KrevuOptions
        {
            DataDir = Path.GetFullPath(dataDir),
            Host = host,
            Port = port,
            AllowedOrigins = origins,
            SecretStore = k["SecretStore"] ?? Env("KREVU_SECRET_STORE") ?? (OperatingSystem.IsWindows() ? "windows" : "file"),
            RepoRoot = repo,
            ModelMode = mode,
            GitExe = k["Git:Exe"] ?? "git",
            MaxConcurrentRuns = maxConcurrent,
            RateLimitPerMinute = rateLimit,
            RequireAuth = requireAuth,
            AdminEmail = adminEmail,
            AdminPassword = adminPassword,
            Eval = bool.TryParse(k["Eval"], out var ev) ? ev : Env("KREVU_EVAL") == "1",
            Vault = Services.VaultSettings.Load(k["VaultConfig"] ?? Path.Combine(repo, "vault-tools", "devcrew.config.yaml"),
                k["Vault:DataDir"] ?? Env("KREVU_VAULT_DIR")),
            ModelConfigPath = m["Config"] ?? Env("KREVU_MODEL_CONFIG")
                ?? Path.Combine(repo, "config", mode == "groq" ? "model.groq.json" : "model.json"),
            ModelConfigExplicit = (m["Config"] ?? Env("KREVU_MODEL_CONFIG")) is not null,
            VaultConfig = k["VaultConfig"] ?? Path.Combine(repo, "vault-tools", "devcrew.config.yaml"),
            Worker = new WorkerOptions
            {
                Enabled = !bool.TryParse(w["Enabled"], out var en) || en,
                Python = w["Python"] ?? Env("KREVU_WORKER_PYTHON") ?? DefaultWorkerPython(repo),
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

    /// <summary>Default worker Python executable for the current OS.</summary>
    public static string DefaultWorkerPython(string repoRoot)
    {
        if (OperatingSystem.IsWindows())
            return Path.Combine(repoRoot, "worker", ".venv", "Scripts", "python.exe");
        var venv = Path.Combine(repoRoot, "worker", ".venv", "bin", "python");
        return File.Exists(venv) ? venv : "python3";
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
