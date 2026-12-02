// Hand-written, not generated: how every Krevu message is read and written in C#.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Krevu.Contracts;

/// <summary>
/// The serializer settings every reader and writer of Krevu messages uses, and
/// the checks JSON attributes cannot express: the contract version and the plan
/// rules (<see cref="PlanRules"/>).
/// </summary>
public static class KrevuJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        // A field the contract does not know is an error, not something to ignore.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        // `type` may come anywhere in the object, not only first.
        AllowOutOfOrderMetadataProperties = true,
        // Non-nullable members may not be null on the wire.
        RespectNullableAnnotations = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>Read one message and check it, or throw <see cref="JsonException"/>.</summary>
    public static T Read<T>(string json) where T : class
    {
        T? value;
        try
        {
            // The schema first: it says what the C# types cannot (minLength, minimum, patterns).
            var schemaProblems = ContractSchemas.Problems<T>(json);
            if (schemaProblems.Count > 0) throw new JsonException(string.Join("; ", schemaProblems));
            value = JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (NotSupportedException e)
        {
            // An unknown `type` on a union ends up here.
            throw new JsonException(e.Message, e);
        }
        if (value is null) throw new JsonException("The message is null.");
        Check(value);
        return value;
    }

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>The contract version is the one this code was generated for, and every plan keeps the plan rules.</summary>
    public static void Check(object message)
    {
        var problems = new List<string>();
        Walk(message, problems, new HashSet<object>(ReferenceEqualityComparer.Instance));
        if (problems.Count > 0) throw new JsonException(string.Join("; ", problems));
    }

    private static void Walk(object? node, List<string> problems, HashSet<object> seen)
    {
        if (node is null || node is string || node.GetType().IsPrimitive || node.GetType().IsEnum || !seen.Add(node)) return;
        if (node is System.Text.Json.Nodes.JsonNode) return;
        if (node is Plan plan) problems.AddRange(PlanRules.Problems(plan));
        if (node is System.Collections.IEnumerable list)
        {
            foreach (var item in list) Walk(item, problems, seen);
            return;
        }
        foreach (var p in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0) continue;
            var v = p.GetValue(node);
            if (p.Name == "ContractVersion" && v is int version && version != Contract.Version)
                problems.Add($"contractVersion is {version}; this code reads version {Contract.Version}");
            Walk(v, problems, seen);
        }
    }
}
