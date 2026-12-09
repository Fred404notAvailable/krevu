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
    /// public/ if the project has one, else the project, on 127.0.0.1 only. The visual check's default.
    /// </summary>
    public static string StaticServe(int port, string root) =>
        "node -e \"const h=require('http'),f=require('fs'),p=require('path');const r=p.resolve(process.argv[1]);" +
        "const t={'.html':'text/html','.js':'text/javascript','.mjs':'text/javascript','.css':'text/css','.svg':'image/svg+xml'," +
        "'.png':'image/png','.jpg':'image/jpeg','.json':'application/json'};" +
        "h.createServer((q,s)=>{let u=decodeURIComponent(q.url.split('?')[0]);let f2=p.join(r,u);if(!f2.startsWith(r)){s.statusCode=403;return s.end();}" +
        "if(u.endsWith('/'))f2=p.join(f2,'index.html');f.readFile(f2,(e,b)=>{if(e){s.statusCode=404;return s.end('Not found');}" +
        "s.setHeader('content-type',t[p.extname(f2)]||'application/octet-stream');s.end(b);});}).listen(Number(process.argv[2]),'127.0.0.1');\" " +
        $"{root} {port}";

    public static readonly string[] Stacks = ["node", "dotnet", "python"];

    /// <summary>Reads .krevu/sandbox.json if present, else detects the stack from the project's files.</summary>
    public static SandboxSpec Detect(string folder)
    {
        JsonObject? cfg = null;
        var cfgPath = Path.Combine(folder, ".krevu", "sandbox.json");
        if (File.Exists(cfgPath))
        {
            try { cfg = JsonNode.Parse(File.ReadAllText(cfgPath)) as JsonObject; }
            catch (System.Text.Json.JsonException) { cfg = null; }
        }
        string? C(string name) => cfg?[name] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim() : null;

        var stack = C("stack")?.ToLowerInvariant() ?? DetectStack(folder);
        if (!Stacks.Contains(stack)) stack = "node";
        var spec = stack switch
        {
            "dotnet" => Dotnet(folder),
            "python" => Python(folder),
            _ => Node(folder),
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

    private static string DetectStack(string folder)
    {
        bool Has(string pattern) => Directory.EnumerateFiles(folder, pattern, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
            .Any(f => !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));
        if (File.Exists(Path.Combine(folder, "package.json"))) return "node";
        if (Has("*.csproj") || Has("*.sln") || Has("*.slnx")) return "dotnet";
        if (File.Exists(Path.Combine(folder, "requirements.txt")) || File.Exists(Path.Combine(folder, "pyproject.toml")) || Has("*.py")) return "python";
        return "node";
    }

    private static SandboxSpec Node(string folder)
    {
        JsonObject? scripts = null, deps = null, devDeps = null;
        var pkg = Path.Combine(folder, "package.json");
        if (File.Exists(pkg))
        {
            try
            {
                var j = JsonNode.Parse(File.ReadAllText(pkg)) as JsonObject;
                scripts = j?["scripts"] as JsonObject;
                deps = j?["dependencies"] as JsonObject;
                devDeps = j?["devDependencies"] as JsonObject;
            }
            catch (System.Text.Json.JsonException) { }
        }
        string? Script(params string[] names) => names.FirstOrDefault(n => scripts?[n] is not null) is { } n ? $"npm run --silent {n}" : null;
        var test = scripts?["test"] is not null ? "npm test --silent" : null;
        string? install, problem = null;
        if (File.Exists(Path.Combine(folder, "package-lock.json"))) install = "npm ci --no-audit --no-fund";
        else
        {
            install = "npm install --no-audit --no-fund --no-package-lock";
            var loose = new[] { deps, devDeps }.Where(d => d is not null).SelectMany(d => d!)
                .Where(kv => kv.Value is not JsonValue v || !v.TryGetValue<string>(out var s) || !ExactVersion().IsMatch(s)).Select(kv => kv.Key).ToList();
            if (loose.Count > 0) problem = $"npm install needs a package-lock.json or exact versions; not pinned: {string.Join(", ", loose)}.";
        }
        var any = (deps?.Count ?? 0) + (devDeps?.Count ?? 0) > 0;
        var (serve, port) = DetectNodeServe(folder, scripts, deps, devDeps);
        return new SandboxSpec("node", Script("typecheck", "build", "lint"), test, install, "npm", any ? problem : null, any)
        {
            Serve = serve,
            Port = port,
        };
    }

    private static (string? Serve, int? Port) DetectNodeServe(string folder, JsonObject? scripts, JsonObject? deps, JsonObject? devDeps)
    {
        bool HasPkg(string name) => deps?[name] is not null || devDeps?[name] is not null;
        var hasVite = HasPkg("vite") || File.Exists(Path.Combine(folder, "vite.config.ts"))
            || File.Exists(Path.Combine(folder, "vite.config.js")) || File.Exists(Path.Combine(folder, "vite.config.mjs"));
        if (hasVite)
        {
            if (scripts?["preview"] is not null)
                return ($"npm run --silent preview -- --host 127.0.0.1 --port {DefaultPort}", DefaultPort);
            if (scripts?["dev"] is not null)
                return ($"npm run --silent dev -- --host 127.0.0.1 --port {DefaultPort}", DefaultPort);
        }
        if (HasPkg("next") && scripts?["dev"] is not null)
            return ($"npm run --silent dev -- -H 127.0.0.1 -p {DefaultPort}", DefaultPort);
        return DetectStaticServe(folder);
    }

    private static (string? Serve, int? Port) DetectStaticServe(string folder)
    {
        if (File.Exists(Path.Combine(folder, "index.html")))
            return (StaticServe(DefaultPort, "."), DefaultPort);
        if (File.Exists(Path.Combine(folder, "public", "index.html")))
            return (StaticServe(DefaultPort, "public"), DefaultPort);
        return (null, null);
    }

    private static SandboxSpec Python(string folder)
    {
        var req = Path.Combine(folder, "requirements.txt");
        var pyproj = Path.Combine(folder, "pyproject.toml");
        string? install = null, problem = null;
        var pytest = false;
        var hasFastApi = false;
        var hasFlask = false;
        if (File.Exists(req))
        {
            var lines = File.ReadAllLines(req).Select(l => l.Split('#')[0].Trim()).Where(l => l.Length > 0).ToList();
            pytest = lines.Any(l => l.StartsWith("pytest", StringComparison.OrdinalIgnoreCase));
            hasFastApi = lines.Any(l => l.StartsWith("fastapi", StringComparison.OrdinalIgnoreCase) || l.StartsWith("uvicorn", StringComparison.OrdinalIgnoreCase));
            hasFlask = lines.Any(l => l.StartsWith("flask", StringComparison.OrdinalIgnoreCase));
            var loose = lines.Where(l => !l.StartsWith('-') && !Regex.IsMatch(l, @"^[A-Za-z0-9_.\-\[\],]+==[A-Za-z0-9_.\-+!]+(\s*;.*)?(\s+--hash=\S+)*$")).ToList();
            install = "pip install --user --no-warn-script-location -r requirements.txt";
            if (loose.Count > 0) problem = $"pip install needs pinned versions (name==version); not pinned: {string.Join(", ", loose)}.";
        }
        else if (File.Exists(pyproj))
        {
            var content = File.ReadAllText(pyproj);
            pytest = content.Contains("pytest", StringComparison.OrdinalIgnoreCase);
            hasFastApi = content.Contains("fastapi", StringComparison.OrdinalIgnoreCase) || content.Contains("uvicorn", StringComparison.OrdinalIgnoreCase);
            hasFlask = content.Contains("flask", StringComparison.OrdinalIgnoreCase);
            install = "pip install --user --no-warn-script-location -e .";
        }
        else problem = "There is no requirements.txt or pyproject.toml to install from.";
        var test = pytest ? "python -m pytest -q -rA -p no:cacheprovider" : "python -m unittest discover -v";
        var anyReq = (File.Exists(req) && File.ReadAllLines(req).Any(l => l.Split('#')[0].Trim().Length > 0)) || File.Exists(pyproj);
        string? serve = null;
        int? port = null;
        if (hasFastApi)
        {
            var entry = File.Exists(Path.Combine(folder, "main.py")) ? "main:app"
                : File.Exists(Path.Combine(folder, "app.py")) ? "app:app" : null;
            if (entry is not null)
            {
                serve = $"python -m uvicorn {entry} --host 127.0.0.1 --port {DefaultPort}";
                port = DefaultPort;
            }
        }
        else if (hasFlask && File.Exists(Path.Combine(folder, "app.py")))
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

    private static SandboxSpec Dotnet(string folder)
    {
        var projects = Directory.EnumerateFiles(folder, "*.csproj", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).ToList();
        string? problem = null;
        var loose = new List<string>();
        foreach (var p in projects)
            foreach (Match m in Regex.Matches(File.ReadAllText(p), "<PackageReference\\s+Include=\"([^\"]+)\"(?:\\s+Version=\"([^\"]*)\")?"))
                if (!m.Groups[2].Success || m.Groups[2].Value.IndexOfAny(['*', '[', '(', ',']) >= 0 || m.Groups[2].Value.Length == 0) loose.Add(m.Groups[1].Value);
        if (loose.Count > 0) problem = $"dotnet restore needs exact package versions; not pinned: {string.Join(", ", loose.Distinct())}.";
        var anyPackages = projects.Any(p => File.ReadAllText(p).Contains("<PackageReference", StringComparison.Ordinal));
        return new SandboxSpec("dotnet", "dotnet build -nologo -v q -clp:ErrorsOnly", "dotnet test -nologo -v q --logger \"console;verbosity=normal\"",
            "dotnet restore -nologo", "dotnet", problem, anyPackages);
    }

    [GeneratedRegexAttribute(@"^\d+\.\d+\.\d+([-+][0-9A-Za-z.\-]+)?$")]
    private static partial Regex ExactVersion();
}
