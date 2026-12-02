"""Load contracts/schema/*.schema.json into one flat table of named definitions.

Every `$defs` entry, in every file, becomes a named definition; names are unique
across files (checked). A file whose root is a union (`oneOf`) or a `$ref` also
becomes a definition named after its `title`. References like
`common.schema.json#/$defs/AgentId` and `#/$defs/AgentId` both resolve to the
name `AgentId`.

Used by the C# generator (gen_csharp.py). The TypeScript and Python
generators are off-the-shelf tools and read the schema files themselves.
"""

from __future__ import annotations

import json
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

SCHEMA_DIR = Path(__file__).resolve().parents[1] / "schema"


@dataclass
class Schema:
    defs: dict[str, dict[str, Any]] = field(default_factory=dict)     # name -> schema node
    origin: dict[str, str] = field(default_factory=dict)              # name -> file it came from
    order: list[str] = field(default_factory=list)                    # names in file order

    def ref_name(self, ref: str) -> str:
        """`file.schema.json#/$defs/X` or `#/$defs/X` -> `X`."""
        frag = ref.split("#", 1)[1] if "#" in ref else ""
        if not frag.startswith("/$defs/"):
            raise ValueError(f"unsupported $ref {ref!r}: only $defs references are used")
        name = frag[len("/$defs/"):]
        if name not in self.defs:
            raise KeyError(f"$ref {ref!r} points at an unknown definition")
        return name


def load(schema_dir: Path = SCHEMA_DIR) -> Schema:
    s = Schema()
    for path in sorted(schema_dir.glob("*.schema.json")):
        doc = json.loads(path.read_text(encoding="utf-8"))
        for name, node in (doc.get("$defs") or {}).items():
            if name in s.defs:
                raise ValueError(f"{name} is defined in both {s.origin[name]} and {path.name}")
            s.defs[name] = node
            s.origin[name] = path.name
            s.order.append(name)
        if "oneOf" in doc:
            name = doc["title"]
            if name in s.defs:
                raise ValueError(f"{name} is defined twice")
            s.defs[name] = {k: v for k, v in doc.items() if k in ("oneOf", "discriminator", "description")}
            s.origin[name] = path.name
            s.order.append(name)
    return s
