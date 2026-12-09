using System.Text.Json;
using System.Text.RegularExpressions;
using Krevu.Contracts;

namespace Krevu.Api.Services;

/// <summary>
/// Plain-text task templates stored in &lt;DataDir&gt;/templates.json alongside the 6 built-ins.
/// Built-ins can be hidden or edited, never deleted. Templates never contain or run code.
/// </summary>
public sealed class TemplateService(KrevuOptions options)
{
    private static readonly Regex PlaceholderPattern = new(@"\{([a-zA-Z_][a-zA-Z0-9_]{0,31})\}", RegexOptions.Compiled);
    private static readonly Regex SlashPattern = new(@"^[a-z0-9][a-z0-9-]{0,39}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string StorePath => Path.Combine(options.DataDir, "templates.json");

    public static readonly IReadOnlyList<TaskTemplate> BuiltIns =
    [
        Make("rest-endpoint", "rest-endpoint", "Add a REST endpoint", "Create a new HTTP endpoint with validation and tests.",
            "Add a REST endpoint for {resource} in {file} with input validation, error handling, and tests.", builtIn: true),
        Make("page-form", "page-form", "Add a form to a page", "Add an accessible form with validation and tests.",
            "Add a form to {page} in {file} with accessible labels, client validation, and tests.", builtIn: true),
        Make("fix-test", "fix-test", "Fix a failing test", "Diagnose a failing test without weakening assertions.",
            "Diagnose and fix the failing test in {file} without relaxing assertions, then run the test suite to verify.", builtIn: true),
        Make("write-tests", "write-tests", "Write tests for a file", "Add unit and edge-case tests for an existing module.",
            "Write unit and edge-case tests for {file} covering normal behavior and boundary conditions.", builtIn: true),
        Make("refactor-fn", "refactor-fn", "Refactor a function", "Simplify a function while preserving behavior.",
            "Refactor {function} in {file} to improve clarity and reduce nesting without changing behavior.", builtIn: true),
        Make("add-readme", "add-readme", "Add a README", "Document setup, commands, and tests for the project.",
            "Write a clear README.md for {project} documenting setup, configuration, commands, and tests.", builtIn: true),
    ];

    private sealed class StoredState
    {
        public List<TaskTemplate> Custom { get; set; } = [];
        public List<TaskTemplate> BuiltInOverrides { get; set; } = [];
        public List<string> HiddenBuiltIns { get; set; } = [];
    }

    private static TaskTemplate Make(string id, string slash, string title, string? description, string body, bool builtIn, bool hidden = false) =>
        new()
        {
            Id = id,
            Slash = slash,
            Title = title,
            Description = description,
            Body = body,
            Placeholders = ExtractPlaceholders(body),
            BuiltIn = builtIn,
            Hidden = hidden,
        };

    public static List<string> ExtractPlaceholders(string body) =>
        PlaceholderPattern.Matches(body).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();

    private async Task<StoredState> ReadStateAsync(CancellationToken ct)
    {
        if (!File.Exists(StorePath)) return new StoredState();
        var json = await File.ReadAllTextAsync(StorePath, ct);
        return string.IsNullOrWhiteSpace(json) ? new StoredState() : (JsonSerializer.Deserialize<StoredState>(json, JsonOpts) ?? new StoredState());
    }

    private async Task WriteStateAsync(StoredState state, CancellationToken ct)
    {
        Directory.CreateDirectory(options.DataDir);
        var tmp = Path.Combine(options.DataDir, $".templates-{Guid.NewGuid():N}.tmp");
        await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(state, JsonOpts), ct);
        File.Move(tmp, StorePath, overwrite: true);
    }

    private static List<TaskTemplate> Merge(StoredState state)
    {
        var hidden = state.HiddenBuiltIns.ToHashSet(StringComparer.Ordinal);
        var overrides = state.BuiltInOverrides.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var list = new List<TaskTemplate>(BuiltIns.Count + state.Custom.Count);
        foreach (var b in BuiltIns)
        {
            var ov = overrides.GetValueOrDefault(b.Id);
            var body = ov?.Body ?? b.Body;
            list.Add(new TaskTemplate
            {
                Id = b.Id,
                Slash = ov?.Slash ?? b.Slash,
                Title = ov?.Title ?? b.Title,
                Description = ov?.Description ?? b.Description,
                Body = body,
                Placeholders = ExtractPlaceholders(body),
                BuiltIn = true,
                Hidden = hidden.Contains(b.Id),
            });
        }
        list.AddRange(state.Custom.Select(c => new TaskTemplate
        {
            Id = c.Id,
            Slash = c.Slash,
            Title = c.Title,
            Description = c.Description,
            Body = c.Body,
            Placeholders = ExtractPlaceholders(c.Body),
            BuiltIn = false,
            Hidden = c.Hidden,
        }));
        return list;
    }

    public async Task<TaskTemplateList> ListAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { return new TaskTemplateList { Templates = Merge(await ReadStateAsync(ct)) }; }
        finally { _gate.Release(); }
    }

    private static string? ValidateFields(string? slash, string? title, string? body)
    {
        if (string.IsNullOrWhiteSpace(slash) || !SlashPattern.IsMatch(slash))
            return "Slash command must be lowercase letters, digits, or hyphens (e.g. my-template).";
        if (string.IsNullOrWhiteSpace(title) || title.Length > 120)
            return "Title is required (at most 120 characters).";
        if (string.IsNullOrWhiteSpace(body) || body.Contains('\0') || body.Length > 16384)
            return "Template body must be non-empty plain text (at most 16 KB, no NUL bytes).";
        return null;
    }

    public async Task<(TaskTemplate? Template, string? Problem)> CreateAsync(SaveTaskTemplateRequest req, CancellationToken ct = default)
    {
        var slash = (req.Slash ?? "").Trim().ToLowerInvariant();
        var title = (req.Title ?? "").Trim();
        var body = req.Body ?? "";
        if (ValidateFields(slash, title, body) is { } problem) return (null, problem);

        await _gate.WaitAsync(ct);
        try
        {
            var state = await ReadStateAsync(ct);
            var existing = Merge(state);
            if (existing.Any(t => string.Equals(t.Slash, slash, StringComparison.OrdinalIgnoreCase)))
                return (null, $"A template with /{slash} already exists.");

            var created = Make($"tpl_{Guid.NewGuid():N}"[..16], slash, title, string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim(), body, builtIn: false, hidden: req.Hidden == true);
            state.Custom.Add(created);
            await WriteStateAsync(state, ct);
            return (created, null);
        }
        finally { _gate.Release(); }
    }

    public async Task<(TaskTemplate? Template, string? Problem, bool NotFound)> UpdateAsync(string id, SaveTaskTemplateRequest req, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var state = await ReadStateAsync(ct);
            var builtIn = BuiltIns.FirstOrDefault(b => b.Id == id);
            if (builtIn is not null)
            {
                var ov = state.BuiltInOverrides.FirstOrDefault(o => o.Id == id);
                var slash = req.Slash is not null ? req.Slash.Trim().ToLowerInvariant() : (ov?.Slash ?? builtIn.Slash);
                var title = req.Title is not null ? req.Title.Trim() : (ov?.Title ?? builtIn.Title);
                var body = req.Body ?? (ov?.Body ?? builtIn.Body);
                var desc = req.Description is not null ? (string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim()) : (ov?.Description ?? builtIn.Description);
                if (ValidateFields(slash, title, body) is { } problem) return (null, problem, false);

                var others = Merge(state).Where(t => t.Id != id);
                if (others.Any(t => string.Equals(t.Slash, slash, StringComparison.OrdinalIgnoreCase)))
                    return (null, $"A template with /{slash} already exists.", false);

                if (req.Hidden is true && !state.HiddenBuiltIns.Contains(id)) state.HiddenBuiltIns.Add(id);
                if (req.Hidden is false) state.HiddenBuiltIns.RemoveAll(x => x == id);

                var updated = Make(id, slash, title, desc, body, builtIn: true, hidden: state.HiddenBuiltIns.Contains(id));
                state.BuiltInOverrides.RemoveAll(o => o.Id == id);
                state.BuiltInOverrides.Add(updated);
                await WriteStateAsync(state, ct);
                return (updated, null, false);
            }

            var idx = state.Custom.FindIndex(c => c.Id == id);
            if (idx < 0) return (null, null, true);
            var cur = state.Custom[idx];
            var cSlash = req.Slash is not null ? req.Slash.Trim().ToLowerInvariant() : cur.Slash;
            var cTitle = req.Title is not null ? req.Title.Trim() : cur.Title;
            var cBody = req.Body ?? cur.Body;
            var cDesc = req.Description is not null ? (string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim()) : cur.Description;
            if (ValidateFields(cSlash, cTitle, cBody) is { } cProblem) return (null, cProblem, false);

            if (Merge(state).Where(t => t.Id != id).Any(t => string.Equals(t.Slash, cSlash, StringComparison.OrdinalIgnoreCase)))
                return (null, $"A template with /{cSlash} already exists.", false);

            var next = Make(cur.Id, cSlash, cTitle, cDesc, cBody, builtIn: false, hidden: req.Hidden ?? cur.Hidden);
            state.Custom[idx] = next;
            await WriteStateAsync(state, ct);
            return (next, null, false);
        }
        finally { _gate.Release(); }
    }

    public async Task<(bool Removed, string? Problem)> DeleteAsync(string id, CancellationToken ct = default)
    {
        if (BuiltIns.Any(b => b.Id == id))
            return (false, "Built-in templates cannot be deleted; hide them instead.");
        await _gate.WaitAsync(ct);
        try
        {
            var state = await ReadStateAsync(ct);
            var removed = state.Custom.RemoveAll(c => c.Id == id) > 0;
            if (!removed) return (false, null);
            await WriteStateAsync(state, ct);
            return (true, null);
        }
        finally { _gate.Release(); }
    }
}
