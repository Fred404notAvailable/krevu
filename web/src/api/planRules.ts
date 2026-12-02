/**
 * Plan rules that JSON Schema cannot express (contracts/schema/plan.schema.json).
 * The same rules exist in Python (krevu_worker.plan_rules) and C#
 * (Krevu.Contracts.PlanRules); the fixtures in contracts/fixtures hold all three
 * to the same answers.
 *
 * 0. A plan has at least one task.
 * 1. Task IDs are unique.
 * 2. depends_on names only existing tasks, never the task itself, with no cycles.
 * 3. No two tasks that can run in parallel list the same file in files_allowed.
 *    Two tasks can run in parallel when neither depends on the other, directly
 *    or through other tasks.
 */
import type { Plan } from './generated/contracts.ts';

export function planProblems(plan: Plan): string[] {
  const problems: string[] = [];
  if (plan.tasks.length === 0) return ['a plan needs at least one task'];
  const ids = plan.tasks.map((t) => t.id);
  const seen = new Set<string>();
  for (const id of ids) {
    if (seen.has(id)) problems.push(`task id ${id} is used twice`);
    seen.add(id);
  }
  const byId = new Map(plan.tasks.map((t) => [t.id, t]));
  for (const t of plan.tasks) {
    for (const d of t.depends_on) {
      if (d === t.id) problems.push(`task ${t.id} depends on itself`);
      else if (!byId.has(d)) problems.push(`task ${t.id} depends on unknown task ${d}`);
    }
  }
  if (problems.length) return problems;

  // Everything each task waits for, directly or not; a task found in its own set is a cycle.
  const ancestors = new Map<string, Set<string>>();
  const visit = (id: string, path: string[]): Set<string> => {
    const known = ancestors.get(id);
    if (known) return known;
    if (path.includes(id)) {
      problems.push(`tasks depend on each other in a cycle: ${[...path.slice(path.indexOf(id)), id].join(' -> ')}`);
      return new Set();
    }
    const all = new Set<string>();
    for (const d of byId.get(id)?.depends_on ?? []) {
      all.add(d);
      for (const a of visit(d, [...path, id])) all.add(a);
    }
    ancestors.set(id, all);
    return all;
  };
  for (const id of ids) visit(id, []);
  if (problems.length) return [...new Set(problems)];

  const tasks = plan.tasks;
  for (let i = 0; i < tasks.length; i++) {
    for (let j = i + 1; j < tasks.length; j++) {
      const a = tasks[i], b = tasks[j];
      const ordered = ancestors.get(a.id)!.has(b.id) || ancestors.get(b.id)!.has(a.id);
      if (ordered) continue;
      for (const f of a.files_allowed) {
        if (b.files_allowed.includes(f)) problems.push(`tasks ${a.id} and ${b.id} can run in parallel and both may write ${f}`);
      }
    }
  }
  return problems;
}
