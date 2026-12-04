"""python -m krevu_eval run [--live --confirm] [--total-cap 2.00] [--tasks a,b] [--out folder]
   python -m krevu_eval compare <batchA> <batchB>

Run it through scripts\\eval.ps1 and scripts\\eval-compare.ps1, which set up the paths."""

from __future__ import annotations

import argparse
import json
import os
import sys
from pathlib import Path

from .batch import DEFAULT_TOTAL_CAP, all_tasks, compare, run_batch, worst_case


def _vault(work: Path) -> Path:
    sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "worker" / "tests"))
    from make_vault import make
    v = work / "vault"
    if not (v / "registry.db").exists():
        make(str(v))
    return v


def cmd_run(a: argparse.Namespace) -> int:
    from .batch import eval_root
    from .runner import run_task

    mode = "live" if a.live else "scripted"
    tasks = all_tasks([t for t in a.tasks.split(",") if t] if a.tasks else None)
    print(f"Krevu evaluation, {mode} mode: {len(tasks)} task(s).")
    key = None
    if mode == "live":
        worst = worst_case(tasks, a.total_cap)
        key = os.environ.get("KREVU_DEEPSEEK_API_KEY") or ""
        print(f"Worst case: ${worst:.2f} (each task's cap; total cap ${a.total_cap:.2f}).")
        print(f"Key: {'...' + key[-4:] if len(key) >= 8 else 'none in KREVU_DEEPSEEK_API_KEY'}")
        if not a.confirm:
            print("This spends real money. Run again with -Confirm to start. Nothing was run.")
            return 2
        if len(key) < 8:
            print("Set KREVU_DEEPSEEK_API_KEY in this shell first (never in a file). Nothing was run.")
            return 2
    else:
        os.environ.pop("KREVU_DEEPSEEK_API_KEY", None)

    root = eval_root()
    root.mkdir(parents=True, exist_ok=True)
    vault = _vault(root)
    summary = run_batch(tasks, mode, lambda t, d: run_task(t, d, vault, mode, key=key), total_cap=a.total_cap,
                        out=Path(a.out) if a.out else None)
    c = summary["counts"]
    print(f"Done: {c['pass']} pass, {c['partial']} partial, {c['fail']} fail, {c['skipped']} skipped; "
          f"${summary['spent']:.4f}. Results: {summary['_out']}")
    if summary["unexpected"]:
        print(f"Not as expected: {', '.join(summary['unexpected'])}")
        return 1
    return 0


def cmd_compare(a: argparse.Namespace) -> int:
    def load(p: str) -> dict:
        path = Path(p)
        return json.loads((path / "summary.json" if path.is_dir() else path).read_text(encoding="utf-8"))
    diff = compare(load(a.a), load(a.b))
    labels = {"better": "Better", "worse": "Worse", "more_expensive": "More expensive", "cheaper": "Cheaper",
              "new": "Only in the second batch", "gone": "Only in the first batch"}
    for k, label in labels.items():
        print(f"{label}: {', '.join(diff[k]) if diff[k] else 'none'}")
    return 0


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(prog="krevu_eval")
    sub = p.add_subparsers(dest="cmd", required=True)
    r = sub.add_parser("run")
    r.add_argument("--live", action="store_true")
    r.add_argument("--confirm", action="store_true")
    r.add_argument("--total-cap", type=float, default=DEFAULT_TOTAL_CAP)
    r.add_argument("--tasks", default="")
    r.add_argument("--out", default="")
    c = sub.add_parser("compare")
    c.add_argument("a")
    c.add_argument("b")
    a = p.parse_args(argv)
    return cmd_run(a) if a.cmd == "run" else cmd_compare(a)


if __name__ == "__main__":
    sys.exit(main())
