using System.Text.Json;
using System.Text.Json.Nodes;
using Krevu.Api.Sandbox;

namespace Krevu.Api.Services;

/// <summary>
/// Checks package licence expressions against config/licences.json (Part E.3).
/// Flags copyleft or unknown licences for human review; never auto-approves or blocks.
/// </summary>
public sealed class LicencePolicy
{
    public enum Verdict { Allowed, Copyleft, Unknown }
    public sealed record FlaggedLicence(string Package, string Version, string License, string File, Verdict Kind);

    private readonly HashSet<string> _allowed;
    private readonly HashSet<string> _copyleft;

    public LicencePolicy(KrevuOptions options)
    {
        var path = Path.Combine(options.RepoRoot, "config", "licences.json");
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "MIT", "ISC", "Apache-2.0", "BSD-2-Clause", "BSD-3-Clause", "0BSD", "Unlicense", "Zlib", "PSF-2.0" };
        var copyleft = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "GPL-2.0", "GPL-3.0", "AGPL-3.0", "LGPL-2.1", "LGPL-3.0", "MPL-2.0", "EPL-2.0", "SSPL-1.0" };
        if (File.Exists(path))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("allowed", out var a))
                    allowed = [.. a.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => s.Length > 0)];
                if (doc.RootElement.TryGetProperty("copyleft", out var c))
                    copyleft = [.. c.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => s.Length > 0)];
            }
            catch { }
        }
        _allowed = allowed;
        _copyleft = copyleft;
    }

    public Verdict Classify(string? license)
    {
        if (string.IsNullOrWhiteSpace(license) || license.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase) || license.Equals("SEE LICENSE IN", StringComparison.OrdinalIgnoreCase))
            return Verdict.Unknown;
        var norm = license.Trim();
        if (_copyleft.Contains(norm) || _copyleft.Any(c => norm.Contains(c, StringComparison.OrdinalIgnoreCase)) || norm.Contains("GPL", StringComparison.OrdinalIgnoreCase))
            return Verdict.Copyleft;
        if (_allowed.Contains(norm))
            return Verdict.Allowed;
        // Handle compound SPDX OR expressions like "(MIT OR Apache-2.0)".
        var tokens = norm.Trim('(', ')').Split([" OR ", " or ", "/"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length > 1 && tokens.Any(t => _allowed.Contains(t)))
            return Verdict.Allowed;
        return Verdict.Unknown;
    }

    public List<FlaggedLicence> CheckScanLicences(JsonArray? licences)
    {
        var flagged = new List<FlaggedLicence>();
        if (licences is null) return flagged;
        foreach (var item in licences.OfType<JsonObject>())
        {
            var pkg = (string?)item["package"] ?? "?";
            var ver = (string?)item["version"] ?? "?";
            var lic = (string?)item["license"] ?? "UNKNOWN";
            var file = (string?)item["file"] ?? "dependencies";
            var verdict = Classify(lic);
            if (verdict is Verdict.Copyleft or Verdict.Unknown)
                flagged.Add(new(pkg, ver, lic, file, verdict));
        }
        return flagged;
    }
}
