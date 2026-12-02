"""Plan rules that JSON Schema cannot express (contracts/schema/plan.schema.json).

Hand-written, not generated. The same rules exist in TypeScript
(web/src/api/planRules.ts) and C# (Krevu.Contracts.PlanRules); the fixtures in
contracts/fixtures hold all three to the same answers.

0. A plan has at least one task.
1. Task IDs are unique.
2. depends_on names only existing tasks, never the task itself, with no cycles.
3. No two tasks that can run in parallel list the same file in files_allowed.
   Two tasks can run in parallel when neither depends on the other, directly
   or through other tasks.
"""

from __future__ import annotations

from typing import Any


def plan_problems(plan: Any) -> list[str]:
    """Problems with a plan (a generated `Plan` model or a plain dict); empty when it is valid."""
    tasks = [t if isinstance(t, dict) else t.model_dump() for t in (plan["tasks"] if isinstance(plan, dict) else plan.tasks)]
    if not tasks:
        return ["a plan needs at least one task"]
    problems: list[str] = []
    ids = [t["id"] for t in tasks]
    seen: set[str] = set()
    for i in ids:
        if i in seen:
            problems.append(f"task id {i} is used twice")
        seen.add(i)
    by_id = {t["id"]: t for t in tasks}
    for t in tasks:
        for d in t["depends_on"]:
            if d == t["id"]:
                problems.append(f"task {t['id']} depends on itself")
            elif d not in by_id:
                problems.append(f"task {t['id']} depends on unknown task {d}")
    if problems:
        return problems

    ancestors: dict[str, set[str]] = {}

    def visit(tid: str, path: list[str]) -> set[str]:
        if tid in ancestors:
            return ancestors[tid]
        if tid in path:
            cycle = path[path.index(tid):] + [tid]
            problems.append("tasks depend on each other in a cycle: " + " -> ".join(cycle))
            return set()
        found: set[str] = set()
        for d in by_id[tid]["depends_on"]:
            found.add(d)
            found |= visit(d, path + [tid])
        ancestors[tid] = found
        return found

    for tid in ids:
        visit(tid, [])
    if problems:
        return list(dict.fromkeys(problems))

    for i, a in enumerate(tasks):
        for b in tasks[i + 1:]:
            if b["id"] in ancestors[a["id"]] or a["id"] in ancestors[b["id"]]:
                continue
            for f in a["files_allowed"]:
                if f in b["files_allowed"]:
                    problems.append(f"tasks {a['id']} and {b['id']} can run in parallel and both may write {f}")
    return problems


def validate_plan(plan: Any) -> None:
    """Raise ValueError listing every problem, if there are any."""
    problems = plan_problems(plan)
    if problems:
        raise ValueError("; ".join(problems))
