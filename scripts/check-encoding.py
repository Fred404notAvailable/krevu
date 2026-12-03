"""Fails when a tracked text file starts with a UTF-8 byte-order mark or holds mojibake from a
cp1252 round trip (a UTF-8 "·" read as cp1252 and saved again, and the like).

    python scripts/check-encoding.py

Run by scripts/test-all.ps1. Edit files with the editor tools, or PowerShell 7 with UTF-8 without
a BOM; never with Windows PowerShell 5.1 Get-Content/Set-Content.
"""

from __future__ import annotations

import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
BOM = b"\xef\xbb\xbf"
#: "·", "→" and dashes or quotes after a cp1252 round trip. Built with chr() so this file passes its own check.
MOJIBAKE = [chr(0xC2) + chr(0xB7), chr(0xE2) + chr(0x2020) + chr(0x2019), chr(0xE2) + chr(0x20AC)]
BINARY = {".png", ".jpg", ".jpeg", ".gif", ".ico", ".webp", ".woff", ".woff2", ".ttf", ".otf", ".pdf", ".zip", ".exe",
          ".dll", ".db", ".sqlite", ".mp4", ".webm", ".pyc"}


def tracked() -> list[str]:
    out = subprocess.run(["git", "ls-files", "-z"], cwd=ROOT, capture_output=True, check=True).stdout
    return [p for p in out.decode("utf-8").split("\0") if p]


def problems(path: str, data: bytes) -> list[str]:
    found = []
    if data.startswith(BOM):
        found.append("starts with a byte-order mark")
    if b"\0" in data[:8000]:
        return found                        # binary after all
    try:
        text = data.decode("utf-8")
    except UnicodeDecodeError:
        return found + ["is not valid UTF-8"]
    for n, line in enumerate(text.splitlines(), start=1):
        if any(m in line for m in MOJIBAKE):
            found.append(f"line {n} holds mojibake: {line.strip()[:80]!r}")
    return found


def main() -> int:
    bad = 0
    for path in tracked():
        if Path(path).suffix.lower() in BINARY:
            continue
        full = ROOT / path
        if not full.is_file():
            continue
        for p in problems(path, full.read_bytes()):
            print(f"{path}: {p}")
            bad += 1
    if bad:
        print(f"\n{bad} encoding problem(s). Fix them with an editor that writes UTF-8 without a BOM.")
        return 1
    print("Encoding check: no byte-order marks or mojibake in tracked text files.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
