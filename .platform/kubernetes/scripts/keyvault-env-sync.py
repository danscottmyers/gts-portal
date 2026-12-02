#!/usr/bin/env python3
"""
keyvault-env-sync.py

Syncs .env.{env} files to/from their corresponding Azure Key Vault as a single JSON secret (key-value pairs). Each
P6M environment (dev/stg/prd) has its own Key Vault; the secret NAME is the same in every vault (default:
"app-secrets") and only the target vault changes per environment. The platform injects each key as an
environment variable into the pod. (Template from the ashley-cloud-p6m skills.)

Usage:
  python scripts/keyvault-env-sync.py <dev|stg|prd|all> --push-secrets [--secret-name <name>] [--dry-run]
  python scripts/keyvault-env-sync.py <dev|stg|prd|all> --pull-secrets [--secret-name <name>] [--dry-run] [--force]

Run from .platform/kubernetes/ (the env files are written relative to the working directory and
the folder's .gitignore covers them there). GTS Portal currently reads NO secret env vars, so
ALLOWED_KEYS below is empty and every push is refused until a real key is declared - see the
comment on ALLOWED_KEYS and base/application.yaml's no-secrets note.

Requires the Azure CLI (`az`) installed and logged in (`az login`) with access to the target Key Vault.
The vault does not exist until the platform has deployed the app's kustomize that references the secret; its name is
then the collision-resistant name the platform generated (see `kubectl -n <namespace> get secretstore -o yaml`).

The env files are gitignored (.env.dev, .env.stg, .env.prd). Never commit them.
"""

import argparse
import json
import os
import platform
import re
import shutil
import subprocess
import sys
import tempfile

ENVIRONMENTS = {
    "dev": {"env_file": ".env.dev", "vault_name": "todo"},
    "stg": {"env_file": ".env.stg", "vault_name": "todo"},
    "prd": {"env_file": ".env.prd", "vault_name": "todo"},
}

DEFAULT_SECRET_NAME = "app-secrets"

# What this app reads from its secret. A push containing anything else is refused: it is how one app's whole secret ends
# up in another app's vault by accident.
#
# EMPTY ON PURPOSE (2026-12-01): GTS Portal reads NO secret environment variables today. The SPA
# signs users in itself (public PKCE OIDC client) and the API validates Keycloak JWTs - realm URL
# and client id are configuration, not secrets - and the Postgres connection details arrive from
# the platform's CNPG injection (PORTAL_* env vars), not the vault. spec.secrets is therefore
# omitted from base/application.yaml as well (decision log, 2026-12-01, P6M Phase 2).
# With an empty ALLOWED_KEYS any push is refused - the tooling is staged here so that on the day
# a real secret arrives you only need to: (1) add the key's env-var name to this set, (2) add the
# spec.secrets block to base/application.yaml (name: app-secrets, admins: the owning team's Entra
# GROUP object IDs, display name in a trailing comment), (3) put KEY= in .env.<env> locally and
# push. Until then a pull against an unfilled vault also fails cleanly.
ALLOWED_KEYS = set()  # TEMPLATE: replace with the env var names this app reads


def run_az(raw_args: list[str], *, capture: bool = False) -> str:
    """Runs the Azure CLI (az.cmd through the shell on Windows, with every argument quoted)."""
    is_windows = platform.system() == "Windows"
    if is_windows:
        cmd = ["az.cmd"] + [f'"{str(a).replace(chr(34), chr(34) * 2)}"' for a in raw_args]
    else:
        cmd = ["az"] + raw_args
    result = subprocess.run(cmd, shell=is_windows, capture_output=capture, text=True, check=True)
    return result.stdout if capture else ""


def load_env_as_json(env_file_path: str) -> dict:
    if not os.path.exists(env_file_path):
        raise FileNotFoundError(f"Env file not found: {env_file_path}")
    kvp = {}
    with open(env_file_path, encoding="utf-8") as f:
        for line in f:
            stripped = line.rstrip("\n").strip()
            if not stripped or stripped.startswith("#") or "=" not in stripped:
                continue
            key, _, value = stripped.partition("=")
            key, value = key.strip(), value.strip()
            # Strip surrounding quotes (single, double, or backtick). Escapes are NOT interpreted:
            # a literal \n stays \n.
            if len(value) >= 2 and value[0] in ('"', "'", "`") and value[-1] == value[0]:
                value = value[1:-1]
            kvp[key] = value
    if not kvp:
        raise ValueError(f"No key-value pairs found in {env_file_path}")
    return kvp


def check_keys(kvp: dict, *, allow_extra: bool = False) -> None:
    extra = sorted(set(kvp) - ALLOWED_KEYS)
    if extra and not allow_extra:
        raise ValueError(
            f"refusing to push keys this app does not read: {', '.join(extra)} "
            f"(allowed: {', '.join(sorted(ALLOWED_KEYS))}). "
            "If you really mean it, pass --allow-extra-keys."
        )


def quote_env_value(key: str, value: str) -> str:
    """Quotes a single .env value so it round-trips through load_env_as_json verbatim. Only quotes when necessary."""
    needs_quotes = bool(re.search(r'^\s|\s$|[\n\r#"\'`=]', value)) or value == ""
    if not needs_quotes:
        return value
    if value.endswith("\\"):
        raise ValueError(f"Cannot safely write {key}: value ends with a backslash")
    quote = next((q for q in ('"', "'", "`") if q not in value), None)
    if quote is None:
        raise ValueError(f"Cannot safely write {key}: value contains all of \" ' and `")
    if re.search(r"[\n\r]", value):
        # The loader reads one line at a time, so a real line break cannot round-trip.
        # Store a PEM as ONE line with literal \n.
        raise ValueError(
            f"Cannot safely write {key}: value contains a real line break; store it on one line with literal \\n"
        )
    return f"{quote}{value}{quote}"


def format_env_file(kvp: dict) -> str:
    return "\n".join(f"{k}={quote_env_value(k, '' if v is None else str(v))}" for k, v in kvp.items()) + "\n"


def push_secret(
    *, env_key: str, env_file: str, vault_name: str, secret_name: str, dry_run: bool, allow_extra: bool = False
) -> None:
    print(f'\n[{env_key}] Reading {env_file} -> vault "{vault_name}" secret "{secret_name}"')
    kvp = load_env_as_json(env_file)
    check_keys(kvp, allow_extra=allow_extra)
    empty = sorted(k for k, v in kvp.items() if not v)
    if empty:
        raise ValueError(f"refusing to push empty values for: {', '.join(empty)} (fill them in {env_file} first)")
    if dry_run:
        print(f"[{env_key}] DRY RUN - would push {len(kvp)} keys:")
        print("\n".join(f"  - {k}" for k in kvp))
        return
    if vault_name == "todo":
        raise ValueError(
            f"[{env_key}] the vault name is not set yet: "
            f"fill ENVIRONMENTS['{env_key}']['vault_name'] once the platform has created it"
        )
    # Via a temp file so secret values are never passed through the shell as arguments.
    tmp_dir = tempfile.mkdtemp(prefix="push-env-secrets-")
    tmp_file = os.path.join(tmp_dir, f"{secret_name}.json")
    try:
        os.chmod(tmp_dir, 0o700)
        with open(tmp_file, "w", encoding="utf-8") as f:
            f.write(json.dumps(kvp, indent=2))
        run_az(
            [
                "keyvault",
                "secret",
                "set",
                "--vault-name",
                vault_name,
                "--name",
                secret_name,
                "--file",
                tmp_file,
                "--output",
                "none",
            ]
        )
        print(f'[{env_key}] Pushed {len(kvp)} keys to "{secret_name}" in "{vault_name}".')
    finally:
        shutil.rmtree(tmp_dir, ignore_errors=True)


def pull_secret(*, env_key: str, env_file: str, vault_name: str, secret_name: str, dry_run: bool, force: bool) -> None:
    print(f'\n[{env_key}] Reading vault "{vault_name}" secret "{secret_name}" -> {env_file}')
    if vault_name == "todo":
        raise ValueError(f"[{env_key}] the vault name is not set yet")
    raw = run_az(
        [
            "keyvault",
            "secret",
            "show",
            "--vault-name",
            vault_name,
            "--name",
            secret_name,
            "--query",
            "value",
            "--output",
            "tsv",
        ],
        capture=True,
    )
    try:
        kvp = json.loads(raw.strip())
    except json.JSONDecodeError as err:
        raise ValueError(
            f'Secret "{secret_name}" in "{vault_name}" is not valid JSON - refusing to write {env_file}'
        ) from err
    if not isinstance(kvp, dict) or not kvp:
        raise ValueError(f'Secret "{secret_name}" in "{vault_name}" is not a non-empty JSON object')
    keys = list(kvp)
    if dry_run:
        print(f"[{env_key}] DRY RUN - would write {len(keys)} keys to {env_file}:")
        print("\n".join(f"  - {k}" for k in keys))
        return
    rendered = format_env_file(kvp)
    # Never silently clobber local edits: keep a single .bak alongside the file.
    if os.path.exists(env_file):
        with open(env_file, encoding="utf-8") as f:
            existing = f.read()
        if existing == rendered:
            print(f"[{env_key}] {env_file} already matches the vault - no changes.")
            return
        if not force:
            with open(f"{env_file}.bak", "w", encoding="utf-8") as f:
                f.write(existing)
            os.chmod(f"{env_file}.bak", 0o600)
            print(f"[{env_key}] Backed up existing {env_file} to {env_file}.bak")
    fd = os.open(env_file, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    with os.fdopen(fd, "w", encoding="utf-8") as f:
        f.write(rendered)
    print(f'[{env_key}] Wrote {len(keys)} keys from "{secret_name}" in "{vault_name}" to {env_file}.')


def main() -> None:
    parser = argparse.ArgumentParser(description="Push/pull .env files to/from Azure Key Vault.")
    parser.add_argument("target", choices=[*ENVIRONMENTS, "all"])
    parser.add_argument("--secret-name", default=DEFAULT_SECRET_NAME)
    parser.add_argument("--dry-run", action="store_true")
    direction = parser.add_mutually_exclusive_group()
    direction.add_argument("--push-secrets", action="store_true")
    direction.add_argument("--pull-secrets", action="store_true")
    parser.add_argument("--force", action="store_true")
    parser.add_argument(
        "--allow-extra-keys", action="store_true", help="push keys this app does not read (rarely right)"
    )
    args = parser.parse_args()
    if not args.push_secrets and not args.pull_secrets:
        parser.error("one of --push-secrets or --pull-secrets is required")
    for env_key in list(ENVIRONMENTS) if args.target == "all" else [args.target]:
        cfg = ENVIRONMENTS[env_key]
        common = dict(
            env_key=env_key,
            env_file=cfg["env_file"],
            vault_name=cfg["vault_name"],
            secret_name=args.secret_name,
            dry_run=args.dry_run,
        )
        try:
            if args.pull_secrets:
                pull_secret(**common, force=args.force)
            else:
                push_secret(**common, allow_extra=args.allow_extra_keys)
        except (ValueError, FileNotFoundError, subprocess.CalledProcessError) as e:
            print(f"ERROR: {e}", file=sys.stderr)
            sys.exit(1)


if __name__ == "__main__":
    main()
