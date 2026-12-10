"""Configuration and safety guards for the HackPDM E2E test harness."""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import datetime, timezone
import os
from pathlib import Path
from typing import Any, Mapping
from urllib.parse import urlparse


FORBIDDEN_CONTAINER_SUBSTRINGS = ("hackpdm-dev", "hackpdm-smoke")
FORBIDDEN_MANAGED_PORTS = frozenset({8069, 5432})
DEFAULT_ODOO_PORT = 28069
DEFAULT_ODOO_URL = f"http://127.0.0.1:{DEFAULT_ODOO_PORT}"

_PLACEHOLDER_DIGEST = "@sha256:" + ("0" * 64)


def forbidden_container_substrings(environ: Mapping[str, str] | None = None) -> tuple[str, ...]:
    """Return built-in forbidden container substrings plus any HACKPDM_E2E_FORBIDDEN_CONTAINERS overrides."""
    env = os.environ if environ is None else environ
    extras = [
        token.strip().lower()
        for token in (env.get("HACKPDM_E2E_FORBIDDEN_CONTAINERS") or "").split(",")
        if token.strip()
    ]
    return tuple(dict.fromkeys((*FORBIDDEN_CONTAINER_SUBSTRINGS, *extras)))

_ENV_STR_DEFAULTS = (
    ("db_name", "HACKPDM_E2E_DB", "e2e_hackpdm"),
    ("admin_login", "HACKPDM_E2E_ADMIN_LOGIN", "admin"),
    ("admin_password", "HACKPDM_E2E_ADMIN_PASSWORD", "admin"),
    ("container_prefix", "HACKPDM_E2E_CONTAINER_PREFIX", "e2e_hackpdm"),
    ("pg_image", "HACKPDM_E2E_PG_IMAGE", "postgres:15"),
)


def resolve_default_odoo_image(repo_root: Path, environ: Mapping[str, str] | None = None) -> str:
    """Resolve Odoo OCI image from env override, .github/odoo-image.env, or local tag."""
    env = os.environ if environ is None else environ
    explicit = env.get("HACKPDM_E2E_ODOO_IMAGE") or env.get("HACKPDM_ODOO_IMAGE")
    if explicit and explicit.strip():
        return explicit.strip()

    env_file = Path(repo_root) / ".github" / "odoo-image.env"
    if env_file.is_file():
        for raw_line in env_file.read_text(encoding="utf-8").splitlines():
            line = raw_line.strip()
            if not line or line.startswith("#") or "=" not in line:
                continue
            key, val = line.split("=", 1)
            if key.strip() == "ODOO_IMAGE_REF" and val.strip():
                ref = val.strip().strip("'\"")
                if ref.endswith(_PLACEHOLDER_DIGEST):
                    raise ValueError(
                        f"ODOO_IMAGE_REF in {env_file} uses an unpinned all-zero placeholder digest ({ref!r}). "
                        "Pin .github/odoo-image.env to a real immutable wyrmpdm-odoo CI digest or set "
                        "HACKPDM_E2E_ODOO_IMAGE for local development."
                    )
                return ref
    return "hackpdm-odoo:16.0-local"


_ENV_BOOL_FIELDS = (
    ("headless_ok", "HACKPDM_E2E_HEADLESS_OK"),
    ("skip_client_build", "HACKPDM_E2E_SKIP_CLIENT_BUILD"),
    ("keep_stack", "HACKPDM_E2E_KEEP_STACK"),
    ("baseline_mode", "HACKPDM_E2E_BASELINE_MODE"),
    ("build_odoo_image", "HACKPDM_E2E_BUILD_ODOO_IMAGE"),
    ("prefer_xvfb", "HACKPDM_E2E_PREFER_XVFB"),
)
_ARG_BOOL_FLAGS = ("skip_client_build", "keep_stack", "baseline_mode", "headless_ok")


def detect_repo_root() -> Path:
    """Resolve the repository root from tests/e2e/harness/config.py."""
    return Path(__file__).resolve().parents[3]


def _parse_bool(value: str | bool | None, default: bool = False) -> bool:
    if value is None:
        return default
    if isinstance(value, bool):
        return value
    return value.strip().lower() in {"1", "true", "yes", "on"}


def _optional_path(raw: str | Path | None) -> Path | None:
    return Path(raw) if raw else None


@dataclass
class E2EConfig:
    """Runtime configuration for ephemeral Docker Odoo + Desktop client E2E runs."""

    repo_root: Path = field(default_factory=detect_repo_root)
    odoo_url: str = DEFAULT_ODOO_URL
    odoo_port: int = DEFAULT_ODOO_PORT
    db_name: str = "e2e_hackpdm"
    admin_login: str = "admin"
    admin_password: str = "admin"
    container_prefix: str = "e2e_hackpdm"
    artifacts_dir: Path | None = None
    client_bin: Path | None = None
    client_csproj: Path | None = None
    display: str | None = field(default_factory=lambda: os.environ.get("DISPLAY"))
    headless_ok: bool = False
    skip_client_build: bool = False
    keep_stack: bool = False
    baseline_mode: bool = False
    odoo_image: str = "hackpdm-odoo:16.0-local"
    pg_image: str = "postgres:15"
    external_odoo: bool = False
    build_odoo_image: bool = False
    prefer_xvfb: bool = False
    forbidden_containers: tuple[str, ...] = field(default_factory=forbidden_container_substrings)

    def __post_init__(self) -> None:
        self.repo_root = Path(self.repo_root).resolve()
        self.odoo_url = self.odoo_url.rstrip("/")
        if not self.external_odoo and self.odoo_url == DEFAULT_ODOO_URL and self.odoo_port != DEFAULT_ODOO_PORT:
            self.odoo_url = f"http://127.0.0.1:{self.odoo_port}"
        if self.artifacts_dir is None:
            stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
            self.artifacts_dir = self.repo_root / "TestResults" / "e2e" / stamp
        else:
            self.artifacts_dir = Path(self.artifacts_dir).resolve()
        if self.client_bin is not None:
            self.client_bin = Path(self.client_bin).resolve()
        if self.client_csproj is None:
            self.client_csproj = self.repo_root / "Src" / "HackPDM.Full" / "HackPDM.Full.csproj"
        else:
            csproj = Path(self.client_csproj)
            self.client_csproj = (csproj if csproj.is_absolute() else self.repo_root / csproj).resolve()
        self.validate_safety()

    @property
    def resolved_client_bin(self) -> Path:
        if self.client_bin is not None:
            return self.client_bin
        return (
            self.repo_root / "Src" / "HackPDM.Full" / "bin" / "x64" / "Debug" / "net10.0-desktop" / "HackPDM.dll"
        )

    def validate_safety(self) -> None:
        """Enforce strict container naming and port isolation guards."""
        prefix = (self.container_prefix or "").strip()
        if not prefix.startswith("e2e_"):
            raise ValueError(
                f"Unsafe container_prefix {prefix!r}: must start with 'e2e_' to isolate from dev/smoke containers."
            )
        lowered = prefix.lower()
        forbidden = tuple(
            dict.fromkeys(
                (
                    *FORBIDDEN_CONTAINER_SUBSTRINGS,
                    *(s.strip().lower() for s in self.forbidden_containers if s and s.strip()),
                )
            )
        )
        for bad in forbidden:
            if bad in lowered:
                raise ValueError(f"Unsafe container_prefix {prefix!r}: forbidden substring {bad!r}.")

        if self.external_odoo:
            return
        if self.odoo_port in FORBIDDEN_MANAGED_PORTS:
            raise ValueError(
                f"Refusing to manage an ephemeral Docker Odoo stack on forbidden host port {self.odoo_port} "
                f"(dev/Postgres ports {sorted(FORBIDDEN_MANAGED_PORTS)} are reserved)."
            )
        parsed = urlparse(self.odoo_url)
        if parsed.port in FORBIDDEN_MANAGED_PORTS:
            raise ValueError(
                f"Refusing managed Docker Odoo URL {self.odoo_url!r} using forbidden port {parsed.port}."
            )
        if parsed.hostname not in (None, "127.0.0.1", "localhost"):
            raise ValueError(
                f"Managed Docker Odoo URL must bind to loopback (127.0.0.1/localhost), got {parsed.hostname!r}."
            )

    @classmethod
    def from_env_and_args(
        cls,
        args: Any | None = None,
        env: Mapping[str, str] | None = None,
    ) -> "E2EConfig":
        """Build an E2EConfig from defaults -> HACKPDM_E2E_* env vars -> CLI args."""
        environ = os.environ if env is None else env
        odoo_port = int(environ.get("HACKPDM_E2E_ODOO_PORT", str(DEFAULT_ODOO_PORT)))
        env_odoo_url = environ.get("HACKPDM_E2E_ODOO_URL")
        arg_url = getattr(args, "odoo_url", None) if args is not None else None
        external_odoo = bool(env_odoo_url or arg_url)

        repo_root = Path(environ.get("HACKPDM_E2E_REPO_ROOT") or detect_repo_root()).resolve()
        if external_odoo:
            explicit_image = environ.get("HACKPDM_E2E_ODOO_IMAGE") or environ.get("HACKPDM_ODOO_IMAGE")
            odoo_image = explicit_image.strip() if explicit_image and explicit_image.strip() else "hackpdm-odoo:16.0-local"
        else:
            odoo_image = resolve_default_odoo_image(repo_root, environ)

        cfg: dict[str, Any] = {
            "repo_root": repo_root,
            "odoo_port": odoo_port,
            "external_odoo": external_odoo,
            "odoo_url": env_odoo_url or f"http://127.0.0.1:{odoo_port}",
            "artifacts_dir": _optional_path(environ.get("HACKPDM_E2E_ARTIFACTS_DIR")),
            "client_bin": _optional_path(environ.get("HACKPDM_E2E_CLIENT_BIN")),
            "client_csproj": _optional_path(environ.get("HACKPDM_E2E_CLIENT_CSPROJ")),
            "display": environ.get("DISPLAY"),
            "odoo_image": odoo_image,
            "forbidden_containers": forbidden_container_substrings(environ),
            **{attr: environ.get(env_key, default) for attr, env_key, default in _ENV_STR_DEFAULTS},
            **{attr: _parse_bool(environ.get(env_key), False) for attr, env_key in _ENV_BOOL_FIELDS},
        }

        if args is not None:
            arg_url = getattr(args, "odoo_url", None)
            if arg_url:
                cfg["odoo_url"] = arg_url
                cfg["external_odoo"] = True
                parsed = urlparse(arg_url)
                if parsed.port is not None:
                    cfg["odoo_port"] = parsed.port
            if getattr(args, "odoo_port", None) is not None:
                cfg["odoo_port"] = int(args.odoo_port)
                if not arg_url and not env_odoo_url:
                    cfg["odoo_url"] = f"http://127.0.0.1:{cfg['odoo_port']}"
            if getattr(args, "db", None):
                cfg["db_name"] = args.db
            for attr in ("artifacts_dir", "client_bin", "client_csproj"):
                if getattr(args, attr, None):
                    cfg[attr] = Path(getattr(args, attr))
            for attr in _ARG_BOOL_FLAGS:
                if getattr(args, attr, False):
                    cfg[attr] = True

        cfg["odoo_url"] = cfg["odoo_url"].rstrip("/")
        return cls(**cfg)
