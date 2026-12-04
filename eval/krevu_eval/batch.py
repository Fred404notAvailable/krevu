"""A batch of evaluation tasks: the order, the total cap in live mode, the results on disk, and the comparison
of two batches (docs/eval-plan.md, "Modes")."""

from __future__ import annotations

import datetime as dt
import json
import tempfile
from pathlib import Path
from typing import Any, Callable

from .runner import load_task

ROOT = Path(__file__).resolve().parents[2]
TASKS = ROOT / "eval" / "tasks"
RESULTS = ROOT / "eval" / "results"
DEFAULT_TOTAL_CAP = 2.00

RunOne = Callable[[dict[str, Any], Path], dict[str, Any]]


def all_tasks(only: list[str] | None = None) -> list[dict[str, Any]]:
    tasks = [load_task(d) for d in sorted(TASKS.iterdir()) if (d / "task.json").is_file()]
    tasks.sort(key=lambda t: t.get("order", 99))
    if only:
        missing = set(only) - {t["id"] for t in tasks}
        if missing:
            raise SystemExit(f"Unknown task(s): {', '.join(sorted(missing))}")
        tasks = [t for t in tasks if t["id"] in only]
    return tasks


def worst_case(tasks: list[dict[str, Any]], total_cap: float) -> float:
    """The most a live batch can spend: every task's cap, but never more than the total cap."""
    return round(min(sum(float(t["costCap"]) for t in tasks), total_cap), 2)


def eval_root() -> Path:
    """<data>\\eval: KREVU_EVAL_DATA_DIR, else the temporary folder. Batches never use the person's data folder."""
    import os
    base = Path(os.environ.get("KREVU_EVAL_DATA_DIR") or tempfile.gettempdir()) / "krevu-eval-data"
    return base / "eval"


def run_batch(tasks: list[dict[str, Any]], mode: str, run_one: RunOne, total_cap: float = DEFAULT_TOTAL_CAP,
              work: Path | None = None, out: Path | None = None, say: Callable[[str], None] = print) -> dict[str, Any]:
    """Runs the tasks in order. In live mode a task starts only if the money spent so far plus its own cap
    stays within the total cap; the rest are recorded as skipped, and the batch stops cleanly."""
    stamp = dt.datetime.now(dt.timezone.utc)
    work = work or eval_root() / f"{stamp:%Y%m%d-%H%M%S}-{mode}"
    out = out or unique(RESULTS / f"{stamp:%Y-%m-%d}-{mode}")
    out.mkdir(parents=True, exist_ok=True)
    spent = 0.0
    results: list[dict[str, Any]] = []
    stopped_at_cap = False
    for t in tasks:
        cap = float(t["costCap"])
        if mode == "live" and (stopped_at_cap or spent + cap > total_cap + 1e-9):
            stopped_at_cap = True
            r = {"task": t["id"], "title": t.get("title", t["id"]), "stack": t["stack"], "mode": mode, "costCap": cap,
                 "result": "skipped", "checks": [], "reason": f"the total cap: ${spent:.2f} spent, this task's cap ${cap:.2f}, total cap ${total_cap:.2f}"}
            say(f"  {t['id']}: skipped (the total cap)")
        else:
            say(f"  {t['id']}: running ({t['stack']}, cap ${cap:.2f})")
            r = run_one(t, work / t["id"])
            spent += float(r.get("cost") or 0)
            say(f"  {t['id']}: {r['result']}" + (f" (expected {r['expected']})" if r.get("expected") and r["expected"] != r["result"] else "")
                + f", ${float(r.get('cost') or 0):.4f}")
        results.append(r)
        (out / f"{t['id']}.json").write_text(json.dumps(r, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    summary = summarize(results, mode, total_cap, spent, stamp)
    (out / "summary.json").write_text(json.dumps(summary, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    summary["_out"] = str(out)
    return summary


def unique(path: Path) -> Path:
    if not path.exists():
        return path
    n = 2
    while (path.parent / f"{path.name}-{n}").exists():
        n += 1
    return path.parent / f"{path.name}-{n}"


def summarize(results: list[dict[str, Any]], mode: str, total_cap: float, spent: float, stamp: dt.datetime) -> dict[str, Any]:
    counts = {k: sum(r["result"] == k for r in results) for k in ("pass", "partial", "fail", "skipped")}
    unexpected = [r["task"] for r in results if mode == "scripted" and r.get("expected") and r["result"] != r["expected"]]
    return {
        "format": 1, "mode": mode, "startedAt": stamp.strftime("%Y-%m-%dT%H:%M:%SZ"), "totalCap": total_cap,
        "spent": round(spent, 6), "counts": counts, "unexpected": unexpected,
        "tasks": [{k: r.get(k) for k in ("task", "stack", "result", "expected", "outcome", "cost", "tokens", "wallSeconds",
                                         "healAttempts", "securityRounds", "reviewRounds", "filesChanged")} for r in results],
    }


def compare(a: dict[str, Any], b: dict[str, Any]) -> dict[str, list[str]]:
    """Tasks that got better, worse or more expensive from batch a to batch b (pass > partial > fail > skipped)."""
    rank = {"pass": 3, "partial": 2, "fail": 1, "skipped": 0}
    old = {t["task"]: t for t in a["tasks"]}
    out: dict[str, list[str]] = {"better": [], "worse": [], "more_expensive": [], "cheaper": [], "new": [], "gone": []}
    for t in b["tasks"]:
        o = old.get(t["task"])
        if o is None:
            out["new"].append(t["task"])
            continue
        if rank.get(t["result"], 0) > rank.get(o["result"], 0):
            out["better"].append(f"{t['task']}: {o['result']} -> {t['result']}")
        elif rank.get(t["result"], 0) < rank.get(o["result"], 0):
            out["worse"].append(f"{t['task']}: {o['result']} -> {t['result']}")
        oc, nc = float(o.get("cost") or 0), float(t.get("cost") or 0)
        if nc > oc * 1.10 + 0.0005:
            out["more_expensive"].append(f"{t['task']}: ${oc:.4f} -> ${nc:.4f}")
        elif nc < oc * 0.90 - 0.0005:
            out["cheaper"].append(f"{t['task']}: ${oc:.4f} -> ${nc:.4f}")
    out["gone"] = [k for k in old if k not in {t["task"] for t in b["tasks"]}]
    return out
