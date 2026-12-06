using System.Text.Json.Nodes;
using Krevu.Api.Sandbox;
using Krevu.Api.Services;

namespace Krevu.Api.Mcp;

/// <summary>
/// Krevu's own page checks: the only code browser_evaluate runs. A caller names one ("page-facts"); it never sends
/// code. The check reads the page and returns facts as a JSON string; it changes nothing.
/// </summary>
public static class McpChecks
{
    public static readonly IReadOnlyDictionary<string, string> Scripts = new Dictionary<string, string>
    {
        ["page-facts"] = """
            () => {
              const nav = performance.getEntriesByType('navigation')[0];
              const de = document.documentElement;
              const body = document.body;
              const text = ((body && body.innerText) || '').trim();
              const visible = body ? [...body.querySelectorAll('*')].some((e) => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0; }) : false;
              const imgs = [...document.images];
              return JSON.stringify({
                title: document.title,
                status: (nav && nav.responseStatus) || 0,
                blank: text.length === 0 && !visible,
                horizontalScroll: de.scrollWidth > de.clientWidth + 1,
                scrollWidth: de.scrollWidth,
                missingAlt: imgs.filter((i) => !i.hasAttribute('alt')).map((i) => (i.getAttribute('src') || '').slice(0, 120)).slice(0, 20),
                images: imgs.length,
                width: window.innerWidth,
              });
            }
            """,
    };
}

/// <summary>
/// The tool gate's rules for mcp.call (docs/tool-policy.md, "MCP"): the server must pass the registry gate, the tool
/// must be on Krevu's list for it, the calling agent's policy decides, and every argument is checked: only the names
/// Krevu passes, URLs only to the project's own dev server in the sandbox, no path or file argument at all.
/// </summary>
public static class McpGatePolicy
{
    /// <summary>At most this many images per call are kept; the rest are dropped (and counted).</summary>
    public const int MaxImages = 6;
    /// <summary>One image's size limit; a bigger one is dropped.</summary>
    public const int MaxImageBytes = 3 * 1024 * 1024;
    /// <summary>The text a call returns is cut here (the rest is counted, never sent on).</summary>
    public const int MaxText = 16 * 1024;

    /// <summary>Argument names that name a file or a folder: no allowed MCP tool takes one, and they are refused by name.</summary>
    private static readonly string[] PathLike = ["path", "paths", "filename", "file", "files", "dir", "directory", "cwd", "target", "source", "destination", "outputDir"];

    public sealed record Checked(McpServerSpec Spec, McpToolSpec Tool, Dictionary<string, object?> Arguments);

    /// <summary>
    /// Decides one mcp.call. Returns the decision, the reason, and on allow the arguments to send (a named check
    /// replaced by its fixed script).
    /// </summary>
    public static (ToolDecision Decision, string Reason, Checked? Call) Decide(McpHost host, JsonObject args, string agent, int port)
    {
        var server = args["server"] is JsonValue sv && sv.TryGetValue<string>(out var s1) ? s1 : null;
        var tool = args["tool"] is JsonValue tv && tv.TryGetValue<string>(out var t1) ? t1 : null;
        if (server is null || tool is null) return (ToolDecision.Denied, "mcp.call needs a server and a tool.", null);
        var gate = host.Check(server);
        if (!gate.Ok) return (ToolDecision.Denied, gate.Reason, null);
        var spec = gate.Spec!;
        var t = spec.Tool(tool);
        if (t is null) return (ToolDecision.Denied, $"{tool} is not on Krevu's list of {server} tools.", null);
        switch (t.PolicyFor(agent))
        {
            case McpPolicy.Deny: return (ToolDecision.Denied, $"The {agent} agent may not call {server} {tool}.", null);
            case McpPolicy.NeedsApproval: return (ToolDecision.NeedsApproval, $"{server} {tool} needs your approval.", null);
        }
        var given = args["arguments"] as JsonObject ?? [];
        Dictionary<string, object?> send = [];
        foreach (var (name, value) in given)
        {
            if (PathLike.Contains(name, StringComparer.OrdinalIgnoreCase) || name.EndsWith("Path", StringComparison.Ordinal))
                return (ToolDecision.Denied, $"{tool}: the argument \"{name}\" names a file; MCP tools never read or write files.", null);
            if (!t.Arguments.Contains(name)) return (ToolDecision.Denied, $"{tool}: the argument \"{name}\" is not allowed.", null);
            var (ok, why, v) = Arg(tool, name, value, port);
            if (!ok) return (ToolDecision.Denied, $"{tool}: {why}", null);
            send[name] = v;
        }
        if (tool == "browser_navigate" && !send.ContainsKey("url")) return (ToolDecision.Denied, "browser_navigate needs a url.", null);
        if (tool == "browser_evaluate" && !send.ContainsKey("function")) return (ToolDecision.Denied, "browser_evaluate needs one of Krevu's checks.", null);
        return (ToolDecision.Allowed, $"{server} {tool}, for the {agent} agent, in the run's browser sandbox.", new Checked(spec, t, send));
    }

    /// <summary>One argument: its value checked and converted to what the server is sent.</summary>
    private static (bool Ok, string Why, object? Value) Arg(string tool, string name, JsonNode? value, int port)
    {
        string? Str() => value is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        int? Int() => value is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
        bool? Bool() => value is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
        switch (name)
        {
            case "url":
                return UrlProblem(Str(), port) is { } bad ? (false, bad, null) : (true, "", Str());
            case "width" or "height":
                return Int() is { } px && px is >= 200 and <= 4000 ? (true, "", px) : (false, $"{name} must be a whole number of pixels from 200 to 4000.", null);
            case "time":
                return Int() is { } sec && sec is >= 0 and <= 10 ? (true, "", sec) : (false, "time must be 0 to 10 seconds.", null);
            case "fullPage" or "static":
                return Bool() is { } b ? (true, "", b) : (false, $"{name} must be true or false.", null);
            case "type":
                return Str() is "png" ? (true, "", "png") : (false, "screenshots are PNG only.", null);
            case "level":
                return Str() is "error" or "warning" or "info" or "debug" ? (true, "", Str()) : (false, "level must be error, warning, info or debug.", null);
            case "function":
                return Str() is { } check && McpChecks.Scripts.TryGetValue(check, out var script)
                    ? (true, "", script)
                    : (false, $"only Krevu's named checks run in the page ({string.Join(", ", McpChecks.Scripts.Keys)}), never code.", null);
            default:
                return (false, $"the argument \"{name}\" is not allowed.", null);
        }
    }

    /// <summary>Only http://localhost or http://127.0.0.1 on the project's own dev server port; nothing else.</summary>
    public static string? UrlProblem(string? url, int port)
    {
        if (string.IsNullOrWhiteSpace(url)) return "the url is empty.";
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u)) return "the url is not an absolute URL.";
        if (u.Scheme != Uri.UriSchemeHttp) return $"only http:// to the project's dev server is allowed, not {u.Scheme}:.";
        if (u.UserInfo.Length > 0) return "a url with a user name or password is not allowed.";
        if (u.Host is not ("localhost" or "127.0.0.1")) return $"only localhost or 127.0.0.1 is allowed, not {u.Host}.";
        if (u.Port != port) return $"only the project's dev server port ({port}) is allowed, not {u.Port}.";
        return null;
    }

    /// <summary>
    /// The result as the worker gets it: the text capped, at most <see cref="MaxImages"/> images of at most
    /// <see cref="MaxImageBytes"/> each, stored as run files and returned by ID. The bytes never go further.
    /// </summary>
    public static async Task<(JsonObject Result, string Summary)> StoreAsync(string runId, McpRawResult raw, RunFiles files, CancellationToken ct)
    {
        var text = raw.Text.Length > MaxText ? raw.Text[..MaxText] : raw.Text;
        JsonArray images = [];
        var dropped = 0;
        foreach (var (mime, data) in raw.Images)
        {
            if (images.Count >= MaxImages || data.Length > MaxImageBytes || mime is not ("image/png" or "image/jpeg")) { dropped++; continue; }
            var id = await files.SaveAsync(runId, data, mime, ct);
            images.Add(new JsonObject { ["fileId"] = id, ["mimeType"] = mime, ["bytes"] = data.Length });
        }
        var result = new JsonObject
        {
            ["text"] = Krevu.Api.Logging.Redactor.Text(text), ["textBytes"] = raw.Text.Length, ["textCut"] = raw.Text.Length > MaxText,
            ["isError"] = raw.IsError, ["images"] = images, ["droppedImages"] = dropped,
        };
        var summary = (raw.IsError ? "error; " : "ok; ") + $"text {raw.Text.Length} chars" + (raw.Text.Length > MaxText ? $" (cut to {MaxText})" : "")
            + (images.Count > 0 ? $"; {images.Count} image{(images.Count == 1 ? "" : "s")} stored ({string.Join(", ", images.Select(i => (string)i!["fileId"]!))})" : "")
            + (dropped > 0 ? $"; {dropped} dropped" : "");
        return (result, summary);
    }
}
