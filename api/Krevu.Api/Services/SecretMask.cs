using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Krevu.Api.Services;

/// <summary>
/// Hides secrets in content: code, diffs, test output, events (docs/security-review-devops.md, "Leaked
/// secrets"). The API applies it to every tool result before the worker sees it, to every event before it
/// is stored, and to every log line; so a secret written in a project file never reaches a prompt, an
/// event, a log or the screens, even before Security's scan finds it. High-confidence patterns only (the
/// shapes gitleaks reports as critical), so ordinary code is left alone.
/// </summary>
public static partial class SecretMask
{
    [GeneratedRegex(@"-----BEGIN (?:[A-Z]+ )*PRIVATE KEY-----[\s\S]*?(?:-----END (?:[A-Z]+ )*PRIVATE KEY-----|$)")]
    private static partial Regex PrivateKey();

    [GeneratedRegex(@"\b(?:AKIA|ASIA|AGPA|AIDA|AROA|ANPA|ANVA)[0-9A-Z]{16}\b")]
    private static partial Regex Aws();

    [GeneratedRegex(@"\b[rs]k_(?:live|test)_[0-9A-Za-z]{16,}\b")]
    private static partial Regex Stripe();

    [GeneratedRegex(@"\b(?:gh[pousr]_[0-9A-Za-z]{30,}|github_pat_[0-9A-Za-z_]{40,})\b")]
    private static partial Regex GitHub();

    [GeneratedRegex(@"\bxox[abposr]-[0-9A-Za-z-]{10,}\b")]
    private static partial Regex Slack();

    [GeneratedRegex(@"\bAIza[0-9A-Za-z_\-]{35}\b")]
    private static partial Regex Google();

    [GeneratedRegex(@"\b(?:sk-(?:proj-|ant-)?|gsk_)[A-Za-z0-9_\-]{20,}\b")]
    private static partial Regex ApiKey();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\b")]
    private static partial Regex Jwt();

    [GeneratedRegex(@"\b(?:hf_[A-Za-z0-9]{20,}|pypi-[A-Za-z0-9_\-]{20,})\b")]
    private static partial Regex TokenKey();

    [GeneratedRegex(@"(?i)\b(?:postgres(?:ql)?|mysql|mongodb(?:\+srv)?|redis|rediss|amqp)://[^/\s:@]+:[^/\s@]+@")]
    private static partial Regex DatabaseUrlSecret();

    [GeneratedRegex(@"(?i)\bAuthorization:\s*Bearer\s+[A-Za-z0-9._\-]{20,}")]
    private static partial Regex BearerHeader();

    private static readonly (Func<Regex> Pattern, string Kind)[] Patterns =
    [
        (PrivateKey, "private key"), (Aws, "AWS key"), (Stripe, "Stripe key"), (GitHub, "GitHub token"), (Slack, "Slack token"),
        (Google, "Google API key"), (ApiKey, "API key"), (Jwt, "JWT"),
        (TokenKey, "API token"), (DatabaseUrlSecret, "database credentials"), (BearerHeader, "bearer token"),
    ];

    /// <summary>What replaces a secret: its kind, never its value.</summary>
    public static string Hidden(string kind) => $"[secret hidden: {kind}]";

    public static string Text(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        foreach (var (pattern, kind) in Patterns)
            s = pattern().Replace(s, Hidden(kind));
        return s;
    }

    public static bool HasSecret(string? s) => !string.IsNullOrEmpty(s) && Patterns.Any(p => p.Pattern().IsMatch(s));

    /// <summary>Every string in the JSON, masked, in place.</summary>
    public static JsonNode? Json(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(kv => kv.Key).ToList())
                {
                    if (o[key] is JsonValue v && v.TryGetValue<string>(out var s)) { var m = Text(s); if (!ReferenceEquals(m, s) && m != s) o[key] = m; }
                    else Json(o[key]);
                }
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    if (a[i] is JsonValue v && v.TryGetValue<string>(out var s)) { var m = Text(s); if (m != s) a[i] = m; }
                    else Json(a[i]);
                }
                break;
        }
        return node;
    }
}
