"""Configuration loader for the DevCrew AI Skill Vault.

Provides utilities to locate, parse, and validate ``devcrew.config.yaml``,
resolving all relative vault/source paths to absolute paths anchored at the
config file's parent directory.
"""

from __future__ import annotations

import os
from pathlib import Path
from typing import Any

import yaml

# ---------------------------------------------------------------------------
# Constants
# ---------------------------------------------------------------------------

CONFIG_FILENAME = "devcrew.config.yaml"

REQUIRED_TOP_LEVEL_KEYS: frozenset[str] = frozenset(
    {"vault", "sources", "allowed_licenses", "on_unknown_license", "on_slug_collision"}
)

REQUIRED_VAULT_KEYS: frozenset[str] = frozenset(
    {"skills_dir", "quarantine_dir", "staging_dir", "db_path"}
)

#: Environment variable that overrides ``vault.data_dir``.
VAULT_DIR_ENV = "KREVU_VAULT_DIR"

#: The vault folder's name inside a project root when no ``vault.data_dir`` is set
#: (the old layout, and the temporary layouts the tests build).
LEGACY_VAULT_DIRNAME = "DevCrew-Vault"


def _data_dir_from(vault_section: dict[str, Any], project_root: Path) -> Path | None:
    """``vault.data_dir`` as an absolute path, or None if the config sets none.

    ``$KREVU_VAULT_DIR`` overrides the value, but only for a config that sets
    ``data_dir`` at all, so temporary test projects never reach the real vault.
    """
    if not vault_section.get("data_dir"):
        return None
    raw = os.environ.get(VAULT_DIR_ENV) or vault_section.get("data_dir")
    p = Path(str(raw)).expanduser()
    return (p if p.is_absolute() else project_root / p).resolve()


def vault_dir(project_root: Path | str | None = None) -> Path:
    """The vault data folder (catalog.yaml, registry.db, skills/, mcp/ ...).

    Read from ``vault.data_dir`` in the config file at *project_root* (default:
    the folder holding the config found from the current directory), with
    ``$KREVU_VAULT_DIR`` taking precedence when that config sets ``data_dir``.
    Without one it is ``<project_root>/DevCrew-Vault``, so
    a temporary project layout (as in the tests) still works.
    """
    if project_root is None:
        try:
            project_root = find_config_file().parent
        except FileNotFoundError:
            project_root = Path.cwd()
    root = Path(project_root).resolve()
    cfg_file = root / CONFIG_FILENAME
    if cfg_file.is_file():
        try:
            raw = yaml.safe_load(cfg_file.read_text(encoding="utf-8")) or {}
        except yaml.YAMLError:
            raw = {}
        section = raw.get("vault") if isinstance(raw, dict) else None
        found = _data_dir_from(section if isinstance(section, dict) else {}, root)
        if found is not None:
            return found
    return root / LEGACY_VAULT_DIRNAME

# ---------------------------------------------------------------------------
# Public API
# ---------------------------------------------------------------------------


def find_config_file() -> Path:
    """Walk up from the current working directory to find ``devcrew.config.yaml``.

    Traverses parent directories from :func:`Path.cwd` upward until it finds a
    file named ``devcrew.config.yaml``.  Stops at the filesystem root.

    Returns
    -------
    Path
        Absolute path to the located config file.

    Raises
    ------
    FileNotFoundError
        If no ``devcrew.config.yaml`` can be found in the current directory or
        any of its ancestors.
    """
    current = Path.cwd().resolve()
    for directory in (current, *current.parents):
        candidate = directory / CONFIG_FILENAME
        if candidate.is_file():
            return candidate
    raise FileNotFoundError(
        f"Could not find '{CONFIG_FILENAME}' in '{current}' or any parent directory. "
        "Make sure you are running from within a DevCrew project."
    )


def load_config(path: Path | None = None) -> dict[str, Any]:
    """Load and validate ``devcrew.config.yaml``, resolving all relative paths.

    If *path* is ``None`` the config file is located automatically via
    :func:`find_config_file`.

    All path-like values inside the ``vault`` section (``skills_dir``,
    ``quarantine_dir``, ``staging_dir``, ``db_path``) are resolved to absolute
    :class:`~pathlib.Path` objects relative to the directory that contains the
    config file.

    Parameters
    ----------
    path:
        Explicit path to ``devcrew.config.yaml``.  When ``None`` the file is
        discovered by walking up from :func:`Path.cwd`.

    Returns
    -------
    dict
        Fully validated and path-resolved configuration dictionary.

    Raises
    ------
    FileNotFoundError
        If the config file cannot be located.
    ValueError
        If the YAML is malformed or required keys are missing.
    """
    config_path = Path(path).resolve() if path is not None else find_config_file()

    if not config_path.is_file():
        raise FileNotFoundError(
            f"Config file not found: '{config_path}'"
        )

    raw_text = config_path.read_text(encoding="utf-8")

    try:
        config: dict[str, Any] = yaml.safe_load(raw_text)
    except yaml.YAMLError as exc:
        raise ValueError(
            f"Failed to parse '{config_path}' as YAML: {exc}"
        ) from exc

    if not isinstance(config, dict):
        raise ValueError(
            f"'{config_path}' must contain a YAML mapping at the top level, "
            f"got {type(config).__name__}."
        )

    _validate_required_keys(config, REQUIRED_TOP_LEVEL_KEYS, context="top-level")

    vault_section = config["vault"]
    if not isinstance(vault_section, dict):
        raise ValueError(
            f"'vault' in '{config_path}' must be a mapping, "
            f"got {type(vault_section).__name__}."
        )

    _validate_required_keys(vault_section, REQUIRED_VAULT_KEYS, context="vault")

    # Vault paths resolve against the vault data folder (vault.data_dir, which
    # lives outside the repo) or, without one, against the config file's folder.
    project_root = config_path.parent
    config["_project_root"] = project_root
    config["_config_path"] = config_path
    data_dir = _data_dir_from(vault_section, project_root)
    config["_vault_dir"] = data_dir if data_dir is not None else project_root / LEGACY_VAULT_DIRNAME
    base = data_dir if data_dir is not None else project_root

    for key in REQUIRED_VAULT_KEYS:
        raw_value = vault_section[key]
        if not isinstance(raw_value, str):
            raise ValueError(
                f"'vault.{key}' must be a string path, got {type(raw_value).__name__}."
            )
        resolved = (base / raw_value).resolve()
        vault_section[key] = resolved

    # Validate sources list.
    sources = config.get("sources")
    if not isinstance(sources, list):
        raise ValueError(
            f"'sources' in '{config_path}' must be a list, "
            f"got {type(sources).__name__}."
        )

    for idx, source in enumerate(sources):
        if not isinstance(source, dict):
            raise ValueError(
                f"'sources[{idx}]' must be a mapping, got {type(source).__name__}."
            )
        for required_source_key in ("name", "url"):
            if required_source_key not in source:
                raise ValueError(
                    f"'sources[{idx}]' is missing required key '{required_source_key}'."
                )
        # Apply defaults for optional source keys
        source.setdefault("ref", "main")
        source.setdefault("skills_glob", "**/**/SKILL.md")

    # Validate scalar policy fields.
    _validate_choice(
        config, "on_unknown_license", ("quarantine", "skip", "allow"), config_path
    )
    _validate_choice(
        config, "on_slug_collision", ("namespace", "skip", "overwrite"), config_path
    )

    return config


# ---------------------------------------------------------------------------
# Private helpers
# ---------------------------------------------------------------------------


def _validate_required_keys(
    mapping: dict[str, Any],
    required: frozenset[str],
    context: str,
) -> None:
    """Raise :class:`ValueError` if any *required* key is absent from *mapping*."""
    missing = required - mapping.keys()
    if missing:
        sorted_missing = ", ".join(f"'{k}'" for k in sorted(missing))
        raise ValueError(
            f"Config is missing required {context} key(s): {sorted_missing}."
        )


def _validate_choice(
    config: dict[str, Any],
    key: str,
    choices: tuple[str, ...],
    config_path: Path,
) -> None:
    """Raise :class:`ValueError` if *config[key]* is not one of *choices*."""
    value = config.get(key)
    if value not in choices:
        raise ValueError(
            f"'{key}' in '{config_path}' must be one of {choices!r}, got {value!r}."
        )


def reports_dir_for(vault: Path | str, project_root: Path | str | None = None) -> Path:
    """Where generated reports (MCP-REPORT.md, RESULT-REPORT.md ...) are written.

    For the configured vault (``vault.data_dir``) this is ``reports_dir`` from
    the config file, relative to the config folder (``../docs/vault/reports``
    in the Krevu repo). For any other vault folder, such as a temporary one in
    the tests, it is the vault folder's parent, as in the old layout.
    """
    v = Path(vault).resolve()
    if project_root is None:
        try:
            project_root = find_config_file().parent
        except FileNotFoundError:
            return v.parent
    root = Path(project_root).resolve()
    if v != vault_dir(root):
        return v.parent
    cfg_file = root / CONFIG_FILENAME
    raw = yaml.safe_load(cfg_file.read_text(encoding="utf-8")) if cfg_file.is_file() else None
    rel = raw.get("reports_dir") if isinstance(raw, dict) else None
    if not rel:
        return v.parent
    out = (root / str(rel)).resolve()
    out.mkdir(parents=True, exist_ok=True)
    return out


# ---------------------------------------------------------------------------
# Workspace and forbidden roots (where agents and MCP servers may work)
# ---------------------------------------------------------------------------

#: The user's project folder when the config sets none. Never inside the repo.
DEFAULT_WORKSPACE_ROOT = "D:/krevu-projects"


def repo_root(project_root: Path | str) -> Path:
    """The git repo that holds *project_root* (the folder with ``.git``), or *project_root* itself."""
    start = Path(project_root).resolve()
    for d in (start, *start.parents):
        if (d / ".git").exists():
            return d
    return start


def workspace_root(config: dict[str, Any]) -> str:
    """The configured workspace root (``mcp.workspace_root``), or :data:`DEFAULT_WORKSPACE_ROOT`."""
    mcp = config.get("mcp") or {}
    return str(mcp.get("workspace_root") or DEFAULT_WORKSPACE_ROOT)


def forbidden_roots(config: dict[str, Any]) -> list[str]:
    """Roots no workspace or filesystem/git server may equal, sit inside or contain.

    Always the Krevu repo and the vault data folder, plus whatever
    ``mcp.forbidden_roots`` lists, so a config can add roots but never drop those two.
    """
    mcp = config.get("mcp") or {}
    roots: list[str] = [str(r) for r in (mcp.get("forbidden_roots") or [])]
    project_root = config.get("_project_root")
    if project_root is not None:
        roots.append(str(repo_root(project_root)))
        roots.append(str(config.get("_vault_dir") or vault_dir(project_root)))
    seen: set[str] = set()
    out: list[str] = []
    for r in roots:
        key = Path(r).resolve().as_posix().lower()
        if key not in seen:
            seen.add(key)
            out.append(Path(r).resolve().as_posix())
    return out
