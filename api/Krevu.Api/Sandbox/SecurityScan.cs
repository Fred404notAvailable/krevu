using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Krevu.Api.Sandbox;

/// <summary>One scanner finding, normalised (docs/security-review-devops.md). Never holds a secret's value.</summary>
public sealed record ScanFinding(string Id, string Severity, string Scanner, string Rule, string File, int? Line, string Message, string? FixHint);

/// <summary>What a scan found, and which scanners could not run (never counted as clean).</summary>
public sealed record ScanResult(IReadOnlyList<ScanFinding> Findings, IReadOnlyDictionary<string, string> NotRun, string? OsvDbDate, IReadOnlyList<string> Scanned)
{
    public JsonObject ToJson() => new()
    {
        ["findings"] = new JsonArray([.. Findings.Select(f => (JsonNode)SecurityScan.ToJson(f))]),
        ["notRun"] = new JsonObject(NotRun.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
        ["osvDbDate"] = OsvDbDate,
        ["scanned"] = new JsonArray([.. Scanned.Select(s => (JsonNode)s)]),
    };
}

/// <summary>
/// Turns krevu-scan's raw output (Semgrep, gitleaks, OSV-Scanner) into one list of findings, with the
/// severity table of docs/security-review-devops.md. The scanner decides the severity, never a model.
/// </summary>
public static class SecurityScan
{
    public static readonly string[] Severities = ["critical", "high", "medium", "low"];

    /// <summary>Semgrep: krevu-severity critical, else ERROR high, WARNING medium, INFO low.</summary>
    public static string SemgrepSeverity(string? severity, string? krevuSeverity) =>
        krevuSeverity == "critical" ? "critical" : severity switch { "ERROR" => "high", "WARNING" => "medium", _ => "low" };

    /// <summary>OSV: CVSS 9.0+ critical, 7.0+ high, 4.0+ (or no score) medium, below low.</summary>
    public static string OsvSeverity(string? maxSeverity) =>
        !double.TryParse(maxSeverity, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? "medium"
        : s >= 9.0 ? "critical" : s >= 7.0 ? "high" : s >= 4.0 ? "medium" : "low";

    public static int Rank(string severity) => Array.IndexOf(Severities, severity) is var i and >= 0 ? i : Severities.Length;

    /// <summary>A stable ID: the same rule at the same place is the same finding in every scan (so a later scan can say it was fixed).</summary>
    public static string IdFor(string scanner, string rule, string file, int? line) =>
        "sf_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{scanner}|{rule}|{file}|{line}")))[..12];

    public static ScanResult Normalise(JsonObject raw, IReadOnlyList<string> scanned, Services.LicencePolicy? licences = null)
    {
        var findings = new List<ScanFinding>();
        string Rel(string? path) => (path ?? "").Replace('\\', '/') is var p && p.StartsWith("/scan/", StringComparison.Ordinal) ? p[6..] : (path ?? "").TrimStart('.', '/');

        if (raw["semgrep"]?["results"] is JsonArray semgrep)
            foreach (var r in semgrep.OfType<JsonObject>())
            {
                var rule = (string?)r["check_id"] ?? "semgrep";
                var dot = rule.LastIndexOf("krevu.", StringComparison.Ordinal);
                if (dot > 0) rule = rule[dot..];              // "opt.krevu.rules.krevu.js.eval" -> "krevu.js.eval"
                var meta = r["extra"]?["metadata"] as JsonObject;
                var file = Rel((string?)r["path"]);
                var line = (int?)r["start"]?["line"];
                findings.Add(new ScanFinding(IdFor("semgrep", rule, file, line),
                    SemgrepSeverity((string?)r["extra"]?["severity"], (string?)meta?["krevu-severity"]), "semgrep", rule, file, line,
                    Clean((string?)r["extra"]?["message"] ?? rule), (string?)meta?["fix"]));
            }

        // gitleaks: always critical. Only where the secret is and which rule found it: never its value.
        if (raw["gitleaks"] is JsonArray leaks)
            foreach (var l in leaks.OfType<JsonObject>())
            {
                var rule = (string?)l["RuleID"] ?? "secret";
                var file = Rel((string?)l["File"]);
                var line = (int?)l["StartLine"];
                findings.Add(new ScanFinding(IdFor("gitleaks", rule, file, line), "critical", "gitleaks", rule, file, line,
                    $"A secret ({rule}) is written in the code.",
                    "Remove it from the file, read it from configuration or an environment variable, and revoke the leaked secret."));
            }

        if (raw["osv"]?["results"] is JsonArray osv)
            foreach (var source in osv.OfType<JsonObject>())
            {
                var file = Rel((string?)source["source"]?["path"]);
                foreach (var pkg in (source["packages"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    var name = (string?)pkg["package"]?["name"] ?? "?";
                    var version = (string?)pkg["package"]?["version"] ?? "?";
                    var summaries = (pkg["vulnerabilities"] as JsonArray ?? []).OfType<JsonObject>()
                        .ToDictionary(v => (string?)v["id"] ?? "", v => (string?)v["summary"] ?? "", StringComparer.Ordinal);
                    foreach (var g in (pkg["groups"] as JsonArray ?? []).OfType<JsonObject>())
                    {
                        var ids = (g["ids"] as JsonArray ?? []).Select(x => (string?)x ?? "").Where(x => x.Length > 0).ToList();
                        var rule = ids.FirstOrDefault() ?? "advisory";
                        var summary = ids.Select(i => summaries.GetValueOrDefault(i)).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "a known vulnerability";
                        findings.Add(new ScanFinding(IdFor("osv-scanner", $"{rule}:{name}", file, null), OsvSeverity((string?)g["max_severity"]),
                            "osv-scanner", rule, file, null, Clean($"{name} {version}: {summary}"), $"Upgrade {name} to a version without {rule}."));
                    }
                }
            }

        if (raw["licences"] is JsonArray licList && licences is not null)
            foreach (var f in licences.CheckScanLicences(licList))
            {
                var kind = f.Kind == Services.LicencePolicy.Verdict.Copyleft ? "copyleft" : "unknown";
                findings.Add(new ScanFinding(
                    IdFor("licence", $"{f.Package}@{f.Version}", f.File, null),
                    "medium",
                    "licence",
                    $"licence/{kind}",
                    f.File,
                    null,
                    Clean($"{f.Package} {f.Version}: licence '{f.License}' ({kind}) requires human review."),
                    "Confirm licence compatibility or switch to an allowed permissive dependency."));
            }

        var notRun = (raw["notRun"] as JsonObject ?? []).ToDictionary(kv => kv.Key, kv => (string?)kv.Value ?? "it did not run", StringComparer.Ordinal);
        var ordered = findings.GroupBy(f => f.Id).Select(g => g.First())
            .OrderBy(f => Rank(f.Severity)).ThenBy(f => f.File, StringComparer.Ordinal).ThenBy(f => f.Line ?? 0).ToList();
        return new ScanResult(ordered, notRun, (string?)raw["osvDbDate"], scanned);
    }

    public static JsonObject ToJson(ScanFinding f)
    {
        var o = new JsonObject
        {
            ["id"] = f.Id, ["severity"] = f.Severity, ["scanner"] = f.Scanner, ["rule"] = f.Rule, ["file"] = f.File, ["message"] = f.Message,
        };
        if (f.Line is { } l) o["line"] = l;
        if (f.FixHint is { } h) o["fixHint"] = h;
        return o;
    }

    private static string Clean(string s)
    {
        s = s.Replace('\n', ' ').Trim();
        return s.Length <= 400 ? s : s[..400] + "...";
    }
}
