using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Krevu.Api.Services;

namespace Krevu.Api.Sandbox;

/// <summary>
/// A path inside the sandbox's workspace, as the agents name it: relative to /workspace, with
/// forward slashes. Checked by <see cref="PathGuard.ShapeProblem"/> first ('..', device names,
/// streams, NUL), then refused if absolute. Inside the container, krevu-fs refuses any path that
/// resolves through a link to somewhere outside /workspace.
/// </summary>
public static class SandboxPath
{
    public static (string? Path, string? Problem) Normalize(string? path)
    {
        if (path is null) return (null, "no path given");
        if (path.Trim() is "." or "" or "./") return (".", null);
        if (PathGuard.ShapeProblem(path) is { } shape) return (null, shape);
        var p = path.Replace('\\', '/');
        if (p.StartsWith('/') || (p.Length > 1 && p[1] == ':')) return (null, "absolute paths are not allowed: name files relative to the project");
        if (p.Any(c => c < ' ')) return (null, "control characters are not allowed in a path");
        var parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(s => s != ".").ToList();
        if (parts.Count == 0) return (".", null);
        return (string.Join('/', parts), null);
    }
}

/// <summary>The project's stack and the commands the sandbox runs for it (docs/sandbox.md, "Images").</summary>
public sealed partial record SandboxSpec(string Stack, string? Check, string? Test, string? Install, string InstallManager, string? InstallProblem,
    bool HasDependencies = true)
{
    /// <summary>
    /// The project's dev server for the visual check (Phase 7): .krevu/sandbox.json "serve" (a command) and "port".
    /// Null when the project names none; the visual check then uses <see cref="StaticServe"/> for a front end.
    /// </summary>
    public string? Serve { get; init; }
    public int? Port { get; init; }

    /// <summary>The port the visual check uses when the project names none.</summary>
    public const int DefaultPort = 4173;

    /// <summary>
    /// A static file server for a front end that names no dev server: plain Node (every image but .NET has it), serving
    /// public/, dist/, build/, or project root on 127.0.0.1 with SPA index.html deep-link fallback.
    /// </summary>
    public static string StaticServe(int port, string root) =>
        "node -e \"const h=require('http'),f=require('fs'),p=require('path');const r=p.resolve(process.argv[1]);" +
        "const t={'.html':'text/html; charset=utf-8','.htm':'text/html; charset=utf-8','.js':'text/javascript; charset=utf-8','.mjs':'text/javascript; charset=utf-8','.css':'text/css; charset=utf-8','.svg':'image/svg+xml'," +
        "'.png':'image/png','.jpg':'image/jpeg','.jpeg':'image/jpeg','.gif':'image/gif','.webp':'image/webp','.ico':'image/x-icon','.woff':'font/woff','.woff2':'font/woff2','.ttf':'font/ttf','.wasm':'application/wasm','.json':'application/json'};" +
        "const hasSpa=f.existsSync(p.join(r,'index.html'));" +
        "h.createServer((q,s)=>{let u=decodeURIComponent((q.url||'/').split('?')[0]);let f2=p.join(r,u);if(!f2.startsWith(r)){s.statusCode=403;return s.end();}" +
        "if(u.endsWith('/'))f2=p.join(f2,'index.html');f.readFile(f2,(e,b)=>{if(e){if(hasSpa&&!p.extname(u)&&String(q.headers.accept||'').includes('text/html')){return f.readFile(p.join(r,'index.html'),(e2,b2)=>{if(e2){s.statusCode=404;return s.end('Not found');}s.setHeader('content-type','text/html; charset=utf-8');s.end(b2);});}s.statusCode=404;return s.end('Not found');}" +
        "s.setHeader('content-type',t[p.extname(f2).toLowerCase()]||'application/octet-stream');s.end(b);});}).listen(Number(process.argv[2]),'127.0.0.1');\" " +
        $"{root} {port}";

    private static readonly string[] StaticRoots = ["public/index.html", "dist/index.html", "build/index.html", "index.html"];
    private static readonly string[] NodeServerCandidates =
        ["src/server.ts", "src/server.js", "src/server.mjs", "src/status-server.ts", "src/status-server.js", "server.ts", "server.js", "server.mjs", "src/index.ts", "src/index.js", "index.js"];

    /// <summary>
    /// Chooses the preview command inside the sandbox in priority order:
    /// 1) Explicit .krevu/sandbox.json serve command
    /// 2) package.json dev / preview / start script
    /// 3) Runnable HTTP server entrypoints (Node / Python / .NET)
    /// 4) Static web root (public/, dist/, build/, or root index.html with SPA fallback)
    /// </summary>
    public static (string Command, int Port) ResolvePreviewCommand(
        SandboxSpec spec,
        IReadOnlySet<string> sandboxFiles,
        string? packageJsonText = null,
        Func<string, bool>? isHttpEntry = null)
    {
        var port = spec.Port ?? DefaultPort;
        if (spec.Serve is { Length: > 0 } custom)
            return (custom, port);

        if (!string.IsNullOrWhiteSpace(packageJsonText))
        {
            try
            {
                if (JsonNode.Parse(packageJsonText)?["scripts"] is JsonObject scripts)
                {
                    foreach (var key in new[] { "dev", "preview", "start" })
                    {
                        if (scripts[key] is JsonValue sv && sv.TryGetValue<string>(out var scriptVal) && !string.IsNullOrWhiteSpace(scriptVal))
                            return ($"PORT={port} HOST=127.0.0.1 npm run --silent {key}", port);
                    }
                }
            }
            catch (System.Text.Json.JsonException) { }
        }

        foreach (var entry in NodeServerCandidates)
        {
            if (sandboxFiles.Contains(entry) && (isHttpEntry is null || isHttpEntry(entry)))
                return ($"PORT={port} HOST=127.0.0.1 node {entry}", port);
        }

        if (isHttpEntry is not null)
        {
            foreach (var entry in sandboxFiles.Order(StringComparer.Ordinal))
            {
                if (!NodeServerCandidates.Contains(entry, StringComparer.OrdinalIgnoreCase)
                    && IsRunnableJsTsFile(entry)
                    && isHttpEntry(entry))
                    return ($"PORT={port} HOST=127.0.0.1 node {entry}", port);
            }
        }

        if (sandboxFiles.Contains("manage.py"))
            return ($"python3 manage.py runserver 127.0.0.1:{port} --noreload", port);
        if (sandboxFiles.Contains("app.py"))
            return ($"PORT={port} HOST=127.0.0.1 python3 app.py", port);
        if (sandboxFiles.Contains("main.py") && (isHttpEntry is null || isHttpEntry("main.py")))
            return ($"PORT={port} HOST=127.0.0.1 python3 main.py", port);
        if (spec.Stack == "dotnet" && sandboxFiles.Any(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)))
            return ($"ASPNETCORE_URLS=http://127.0.0.1:{port} dotnet run --no-launch-profile", port);

        foreach (var candidate in StaticRoots)
        {
            if (sandboxFiles.Contains(candidate))
            {
                var idx = candidate.IndexOf('/');
                var root = idx > 0 ? candidate[..idx] : ".";
                return (StaticServe(port, root), port);
            }
        }

        return (StaticServe(port, "."), port);
    }

    private static bool IsRunnableJsTsFile(string relPath)
    {
        if (relPath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase)) return false;
        if (!(relPath.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
            || relPath.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase)
            || relPath.EndsWith(".ts", StringComparison.OrdinalIgnoreCase)
            || relPath.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (relPath.StartsWith("test/", StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith("tests/", StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith("__tests__/", StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith("dist/", StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith("build/", StringComparison.OrdinalIgnoreCase)
            || relPath.Contains(".test.", StringComparison.OrdinalIgnoreCase)
            || relPath.Contains(".spec.", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    public static readonly string[] Stacks = ["node", "dotnet", "python"];

    /// <summary>Reads .krevu/sandbox.json if present, else detects the stack from the project's files.</summary>
    public static SandboxSpec Detect(string folder)
    {
        string? ReadIfExists(string path) => File.Exists(path) ? File.ReadAllText(path) : null;
        bool Has(string pattern) => Directory.EnumerateFiles(folder, pattern, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
            .Any(f => !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));
        var csprojTexts = Directory.EnumerateFiles(folder, "*.csproj", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true })
            .Select(File.ReadAllText).ToList();
        var pyprojectText = ReadIfExists(Path.Combine(folder, "pyproject.toml"));
        var fileSet = new HashSet<string>(
            Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true })
                .Select(p => Path.GetRelativePath(folder, p).Replace('\\', '/')),
            StringComparer.OrdinalIgnoreCase);
        return DetectFromTexts(
            ReadIfExists(Path.Combine(folder, ".krevu", "sandbox.json")),
            ReadIfExists(Path.Combine(folder, "package.json")),
            File.Exists(Path.Combine(folder, "package-lock.json")),
            ReadIfExists(Path.Combine(folder, "requirements.txt")),
            pyprojectText,
            Has("*.py"),
            Has("*.csproj") || Has("*.sln") || Has("*.slnx"),
            csprojTexts,
            fileSet);
    }

    /// <summary>Pure spec detector shared between host startup and live in-container refreshes.</summary>
    public static SandboxSpec DetectFromTexts(
        string? sandboxJson,
        string? packageJson,
        bool hasPackageLock,
        string? requirementsTxt,
        string? pyprojectText,
        bool hasPyFiles,
        bool hasDotnetProjectFiles,
        IReadOnlyList<string> csprojTexts,
        IReadOnlySet<string>? files = null)
    {
        JsonObject? cfg = null;
        if (!string.IsNullOrEmpty(sandboxJson))
        {
            try { cfg = JsonNode.Parse(sandboxJson) as JsonObject; }
            catch (System.Text.Json.JsonException) { cfg = null; }
        }
        string? C(string name) => cfg?[name] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim() : null;

        var stack = C("stack")?.ToLowerInvariant()
            ?? (!string.IsNullOrEmpty(packageJson) ? "node"
                : hasDotnetProjectFiles || csprojTexts.Count > 0 ? "dotnet"
                : requirementsTxt is not null || pyprojectText is not null || hasPyFiles ? "python"
                : "node");
        if (!Stacks.Contains(stack)) stack = "node";
        var spec = stack switch
        {
            "dotnet" => DotnetFromTexts(csprojTexts),
            "python" => PythonFromText(requirementsTxt, pyprojectText, files),
            _ => NodeFromText(packageJson, hasPackageLock, files),
        };
        int? port = cfg?["port"] is JsonValue pv && pv.TryGetValue<int>(out var pi) && pi is > 1023 and < 65536 ? pi : spec.Port;
        return spec with { Check = C("check") ?? spec.Check, Test = C("test") ?? spec.Test, Serve = C("serve") ?? spec.Serve, Port = port };
    }

    /// <summary>Serialize the detected spec as clean .krevu/sandbox.json defaults.</summary>
    public string ToConfigJson()
    {
        var obj = new JsonObject { ["stack"] = Stack };
        if (Check is not null) obj["check"] = Check;
        if (Test is not null) obj["test"] = Test;
        if (Serve is not null) obj["serve"] = Serve;
        if (Port is { } p) obj["port"] = p;
        return obj.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    private static SandboxSpec NodeFromText(string? packageJsonText, bool hasPackageLock, IReadOnlySet<string>? files)
    {
        JsonObject? scripts = null, deps = null, devDeps = null;
        if (!string.IsNullOrEmpty(packageJsonText))
        {
            try
            {
                var j = JsonNode.Parse(packageJsonText) as JsonObject;
                scripts = j?["scripts"] as JsonObject;
                deps = j?["dependencies"] as JsonObject;
                devDeps = j?["devDependencies"] as JsonObject;
            }
            catch (System.Text.Json.JsonException) { }
        }
        string? Script(params string[] names) => names.FirstOrDefault(n => scripts?[n] is not null) is { } n ? $"npm run --silent {n}" : null;
        var test = scripts?["test"] is not null ? "npm test --silent" : null;
        string? install, problem = null;
        if (hasPackageLock) install = "npm ci --no-audit --no-fund";
        else
        {
            install = "npm install --no-audit --no-fund --no-package-lock";
            var loose = new[] { deps, devDeps }.Where(d => d is not null).SelectMany(d => d!)
                .Where(kv => kv.Value is not JsonValue v || !v.TryGetValue<string>(out var s) || !ExactVersion().IsMatch(s)).Select(kv => kv.Key).ToList();
            if (loose.Count > 0) problem = $"npm install needs a package-lock.json or exact versions; not pinned: {string.Join(", ", loose)}.";
        }
        var any = (deps?.Count ?? 0) + (devDeps?.Count ?? 0) > 0;
        var (serve, port) = DetectNodeServe(files, scripts, deps, devDeps);
        return new SandboxSpec("node", Script("typecheck", "build", "lint"), test, install, "npm", any ? problem : null, any)
        {
            Serve = serve,
            Port = port,
        };
    }

    private static (string? Serve, int? Port) DetectNodeServe(IReadOnlySet<string>? files, JsonObject? scripts, JsonObject? deps, JsonObject? devDeps)
    {
        bool HasPkg(string name) => deps?[name] is not null || devDeps?[name] is not null;
        bool HasFile(string rel) => files?.Contains(rel) ?? false;
        var hasVite = HasPkg("vite") || HasFile("vite.config.ts") || HasFile("vite.config.js") || HasFile("vite.config.mjs");
        if (hasVite)
        {
            if (scripts?["preview"] is not null)
                return ($"npm run --silent preview -- --host 127.0.0.1 --port {DefaultPort}", DefaultPort);
            if (scripts?["dev"] is not null)
                return ($"npm run --silent dev -- --host 127.0.0.1 --port {DefaultPort}", DefaultPort);
        }
        if (HasPkg("next") && scripts?["dev"] is not null)
            return ($"npm run --silent dev -- -H 127.0.0.1 -p {DefaultPort}", DefaultPort);
        if (HasFile("index.html")) return (StaticServe(DefaultPort, "."), DefaultPort);
        if (HasFile("public/index.html")) return (StaticServe(DefaultPort, "public"), DefaultPort);
        return (null, null);
    }

    private static SandboxSpec PythonFromText(string? requirementsText, string? pyprojectText, IReadOnlySet<string>? files)
    {
        string? install = null, problem = null;
        var pytest = false;
        var hasFastApi = false;
        var hasFlask = false;
        var anyReq = false;
        if (requirementsText is not null)
        {
            var lines = requirementsText.Split('\n').Select(l => l.Split('#')[0].Trim()).Where(l => l.Length > 0).ToList();
            anyReq = lines.Count > 0;
            pytest = lines.Any(l => l.StartsWith("pytest", StringComparison.OrdinalIgnoreCase));
            hasFastApi = lines.Any(l => l.StartsWith("fastapi", StringComparison.OrdinalIgnoreCase) || l.StartsWith("uvicorn", StringComparison.OrdinalIgnoreCase));
            hasFlask = lines.Any(l => l.StartsWith("flask", StringComparison.OrdinalIgnoreCase));
            var loose = lines.Where(l => !l.StartsWith('-') && !Regex.IsMatch(l, @"^[A-Za-z0-9_.\-\[\],]+==[A-Za-z0-9_.\-+!]+(\s*;.*)?(\s+--hash=\S+)*$")).ToList();
            install = "pip install --user --no-warn-script-location -r requirements.txt";
            if (loose.Count > 0) problem = $"pip install needs pinned versions (name==version); not pinned: {string.Join(", ", loose)}.";
        }
        else if (pyprojectText is not null)
        {
            anyReq = true;
            pytest = pyprojectText.Contains("pytest", StringComparison.OrdinalIgnoreCase);
            hasFastApi = pyprojectText.Contains("fastapi", StringComparison.OrdinalIgnoreCase) || pyprojectText.Contains("uvicorn", StringComparison.OrdinalIgnoreCase);
            hasFlask = pyprojectText.Contains("flask", StringComparison.OrdinalIgnoreCase);
            install = "pip install --user --no-warn-script-location -e .";
        }
        else problem = "There is no requirements.txt or pyproject.toml to install from.";
        var test = pytest ? "python -m pytest -q -rA -p no:cacheprovider" : "python -m unittest discover -v";
        bool HasFile(string rel) => files?.Contains(rel) ?? false;
        string? serve = null;
        int? port = null;
        if (hasFastApi)
        {
            var entry = HasFile("main.py") ? "main:app" : HasFile("app.py") ? "app:app" : null;
            if (entry is not null)
            {
                serve = $"python -m uvicorn {entry} --host 127.0.0.1 --port {DefaultPort}";
                port = DefaultPort;
            }
        }
        else if (hasFlask && HasFile("app.py"))
        {
            serve = $"python -m flask --app app run --host=127.0.0.1 --port={DefaultPort}";
            port = DefaultPort;
        }
        return new SandboxSpec("python", "python -m compileall -q -x '(^|/)(\\.venv|venv|node_modules)/' .", test, install, "pip", anyReq ? problem : null, anyReq)
        {
            Serve = serve,
            Port = port,
        };
    }

    private static SandboxSpec DotnetFromTexts(IReadOnlyList<string> csprojTexts)
    {
        string? problem = null;
        var loose = new List<string>();
        foreach (var text in csprojTexts)
            foreach (Match m in Regex.Matches(text, "<PackageReference\\s+Include=\"([^\"]+)\"(?:\\s+Version=\"([^\"]*)\")?"))
                if (!m.Groups[2].Success || m.Groups[2].Value.IndexOfAny(['*', '[', '(', ',']) >= 0 || m.Groups[2].Value.Length == 0) loose.Add(m.Groups[1].Value);
        if (loose.Count > 0) problem = $"dotnet restore needs exact package versions; not pinned: {string.Join(", ", loose.Distinct())}.";
        var anyPackages = csprojTexts.Any(t => t.Contains("<PackageReference", StringComparison.Ordinal));
        return new SandboxSpec("dotnet", "dotnet build -nologo -v q -clp:ErrorsOnly", "dotnet test -nologo -v q --logger \"console;verbosity=normal\"",
            "dotnet restore -nologo", "dotnet", problem, anyPackages);
    }

    [GeneratedRegexAttribute(@"^\d+\.\d+\.\d+([-+][0-9A-Za-z.\-]+)?$")]
    private static partial Regex ExactVersion();
}
