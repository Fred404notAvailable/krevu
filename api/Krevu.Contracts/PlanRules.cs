// Hand-written, not generated: plan rules that JSON Schema cannot express
// (contracts/schema/plan.schema.json). The same rules exist in TypeScript
// (web/src/api/planRules.ts) and Python (krevu_worker.plan_rules); the
// fixtures in contracts/fixtures hold all three to the same answers.
//
// 0. A plan has at least one task.
// 1. Task IDs are unique.
// 2. depends_on names only existing tasks, never the task itself, with no cycles.
// 3. No two tasks that can run in parallel list the same file in files_allowed.
//    Two tasks can run in parallel when neither depends on the other, directly
//    or through other tasks.
using System.Collections.Generic;
using System.Linq;

namespace Krevu.Contracts;

public static class PlanRules
{
    /// <summary>Problems with a plan; empty when it is valid.</summary>
    public static IReadOnlyList<string> Problems(Plan plan)
    {
        var problems = new List<string>();
        var tasks = plan.Tasks;
        if (tasks.Count == 0) return new[] { "a plan needs at least one task" };
        var seen = new HashSet<string>();
        foreach (var t in tasks)
            if (!seen.Add(t.Id)) problems.Add($"task id {t.Id} is used twice");
        var byId = tasks.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var t in tasks)
            foreach (var d in t.DependsOn)
            {
                if (d == t.Id) problems.Add($"task {t.Id} depends on itself");
                else if (!byId.ContainsKey(d)) problems.Add($"task {t.Id} depends on unknown task {d}");
            }
        if (problems.Count > 0) return problems;

        var ancestors = new Dictionary<string, HashSet<string>>();
        HashSet<string> Visit(string id, List<string> path)
        {
            if (ancestors.TryGetValue(id, out var known)) return known;
            if (path.Contains(id))
            {
                var cycle = path.Skip(path.IndexOf(id)).Append(id);
                problems.Add("tasks depend on each other in a cycle: " + string.Join(" -> ", cycle));
                return new HashSet<string>();
            }
            var found = new HashSet<string>();
            foreach (var d in byId[id].DependsOn)
            {
                found.Add(d);
                found.UnionWith(Visit(d, path.Append(id).ToList()));
            }
            ancestors[id] = found;
            return found;
        }
        foreach (var t in tasks) Visit(t.Id, new List<string>());
        if (problems.Count > 0) return problems.Distinct().ToList();

        for (var i = 0; i < tasks.Count; i++)
            for (var j = i + 1; j < tasks.Count; j++)
            {
                var a = tasks[i];
                var b = tasks[j];
                if (ancestors[a.Id].Contains(b.Id) || ancestors[b.Id].Contains(a.Id)) continue;
                foreach (var f in a.FilesAllowed)
                    if (b.FilesAllowed.Contains(f))
                        problems.Add($"tasks {a.Id} and {b.Id} can run in parallel and both may write {f}");
            }
        return problems;
    }

    /// <summary>Throws when the plan breaks a rule, listing every problem.</summary>
    public static void Validate(Plan plan)
    {
        var problems = Problems(plan);
        if (problems.Count > 0) throw new System.ArgumentException(string.Join("; ", problems));
    }
}
