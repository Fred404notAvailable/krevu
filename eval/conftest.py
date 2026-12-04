"""The harness's tests import krevu_eval (eval/) and the worker's secret patterns (worker/)."""

import os
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
for p in (ROOT / "eval", ROOT / "worker"):
    if str(p) not in sys.path:
        sys.path.insert(0, str(p))

# No test here may reach the real model: the key is removed from this process.
os.environ.pop("KREVU_DEEPSEEK_API_KEY", None)
