// Hand-written, not generated: checks raw JSON against the contract schema files.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace Krevu.Contracts;

/// <summary>
/// The JSON Schema files in contracts/schema, embedded in this library. The C# types
/// cannot express everything the schema says (minLength, minimum, patterns), so every
/// message is checked against the schema before it is read into a type.
/// </summary>
public static class ContractSchemas
{
    private const string Prefix = "Krevu.Contracts.Schema.";
    private static readonly BuildOptions Build = new() { SchemaRegistry = new SchemaRegistry() };
    private static readonly EvaluationOptions Evaluate = new() { OutputFormat = OutputFormat.List, RequireFormatValidation = true };
    private static readonly ConcurrentDictionary<string, JsonSchema> ByName = new();

    /// <summary>Schema location of each definition name ("Plan" -> ".../plan.schema.json#/$defs/Plan"), and of each file title.</summary>
    private static readonly Dictionary<string, string> Locations = Load();

    private static Dictionary<string, string> Load()
    {
        var asm = typeof(ContractSchemas).Assembly;
        var texts = asm.GetManifestResourceNames().Where(n => n.StartsWith(Prefix) && n.EndsWith(".schema.json"))
            .Select(n => { using var s = new StreamReader(asm.GetManifestResourceStream(n)!); return s.ReadToEnd(); }).ToList();
        if (texts.Count == 0) throw new InvalidOperationException("No contract schemas are embedded in Krevu.Contracts.");

        var locations = new Dictionary<string, string>();
        foreach (var text in texts)
        {
            var node = JsonNode.Parse(text)!;
            var id = (string)node["$id"]!;
            if (node["title"] is { } title) locations.TryAdd((string)title!, id);
            if (node["$defs"] is JsonObject defs)
                foreach (var (name, _) in defs) locations[name] = $"{id}#/$defs/{name}";
        }

        // A schema may refer to one that is not registered yet; build until every one is in.
        var pending = texts;
        while (pending.Count > 0)
        {
            var failed = new List<string>();
            Exception? last = null;
            foreach (var text in pending)
            {
                try { JsonSchema.FromText(text, Build); }
                catch (Exception e) when (e is RefResolutionException or JsonSchemaException) { failed.Add(text); last = e; }
            }
            if (failed.Count == pending.Count) throw new InvalidOperationException("The contract schemas do not build: " + last?.Message, last);
            pending = failed;
        }
        return locations;
    }

    /// <summary>
    /// Building a schema writes to the shared registry, which is not thread-safe, so one
    /// build at a time. A built schema is only read after that, by any number of threads.
    /// </summary>
    private static readonly object BuildLock = new();

    private static JsonSchema For(Type type)
    {
        if (ByName.TryGetValue(type.Name, out var built)) return built;
        lock (BuildLock)
        {
            if (ByName.TryGetValue(type.Name, out built)) return built;
            if (!Locations.TryGetValue(type.Name, out var location)) throw new InvalidOperationException($"No schema definition named {type.Name}.");
            built = JsonSchema.FromText(JsonSerializer.Serialize(new Dictionary<string, string> { ["$ref"] = location }), Build,
                new Uri($"https://krevu.local/contracts/check/{type.Name}"));
            ByName[type.Name] = built;
            return built;
        }
    }

    /// <summary>The problems with this JSON as a <paramref name="type"/>, each with its path; empty when it follows the schema.</summary>
    public static IReadOnlyList<string> Problems(Type type, JsonElement json)
    {
        var result = For(type).Evaluate(json, Evaluate);
        if (result.IsValid) return [];
        var problems = new List<string>();
        foreach (var d in (IEnumerable<EvaluationResults>?)result.Details ?? [result])
            if (d.Errors is { } errors)
                foreach (var (_, message) in errors)
                    problems.Add($"{(d.InstanceLocation.ToString() is "" ? "$" : "$" + d.InstanceLocation)}: {message}");
        return problems.Count > 0 ? problems.Distinct().ToList() : ["does not follow the schema"];
    }

    public static IReadOnlyList<string> Problems<T>(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Problems(typeof(T), doc.RootElement);
    }
}
