"""No worker test may reach the real model by accident.

This machine's user environment can hold a real KREVU_DEEPSEEK_API_KEY. Unless the live tests were
asked for explicitly (-m live, through scripts\\live-test.ps1 -Confirm), the key is removed from this
process at the start, so neither the tests nor any process they start can see it.
"""

from __future__ import annotations

import os


def pytest_configure(config) -> None:
    markexpr = (config.getoption("markexpr", "") or "").replace(" ", "")
    if "live" not in markexpr or "notlive" in markexpr:
        os.environ.pop("KREVU_DEEPSEEK_API_KEY", None)
