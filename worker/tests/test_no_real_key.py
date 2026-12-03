"""Step A: under test-all, the key is absent from the worker's tests and from what they start."""

from __future__ import annotations

import os
import subprocess
import sys

import pytest


def test_the_key_is_absent_from_this_process():
    # conftest.py removes it whatever ran us; under test-all it was never here.
    assert "KREVU_DEEPSEEK_API_KEY" not in os.environ


@pytest.mark.skipif(os.environ.get("KREVU_TEST_ALL") != "1", reason="runs only under scripts\\test-all.ps1")
def test_under_test_all_a_worker_process_started_from_here_has_no_key():
    out = subprocess.run([sys.executable, "-c", "import os; print('KREVU_DEEPSEEK_API_KEY' in os.environ)"],
                         capture_output=True, text=True, check=True).stdout.strip()
    assert out == "False"
