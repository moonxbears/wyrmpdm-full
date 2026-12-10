# HackPDM End-to-End (E2E) Test Harness

Automated black-box and white-box E2E tests for **HackPDM Full (`wyrmpdm-full`)**, exercising the full stack against the pinned `wyrmpdm-odoo` OCI image:

```text
PostgreSQL 15  <->  Odoo 16.0 (wyrmpdm-odoo)  <->  HackPDM Full Desktop Client (.NET 10 / Uno)
    [Docker]              [Docker]                      [Subprocess + AutomationBridge UDS]
```

> **Note:** Server-side RBAC, record-rule, and RPC security tests live in the standalone **`wyrmpdm-odoo`** repository (`tests/e2e/security/`). This repository owns the Full desktop client & UI automation E2E suite (`tests/e2e/client/`) and harness self-check.

## Quick Start

**Prerequisites:**
- **Linux or WSL2 with Xvfb/X11** — the desktop client E2E harness is **Linux/WSL2-only** (it relies on `AF_UNIX` Unix Domain Sockets, `xvfb-run` or a live X11 `DISPLAY`, optional `wmctrl`/`xprop`, and POSIX process groups; native Windows is unsupported here — Windows Named Pipe security and protocol coverage runs in `HackPDM.Adapters.AutomationBridge.Tests`)
- Docker Engine / Docker Desktop with Linux containers reachable from Linux/WSL2 (for isolated PostgreSQL 15 + `wyrmpdm-odoo` containers)
- .NET 10 SDK (`global.json` pins `10.0.103`; needed unless `--skip-client-build` / `--client-bin` is passed)
- Python 3.10+ (standard library only; no third-party pip packages required)
- Headless Linux environments: `xvfb-run` is checked when `DISPLAY` is unset; pass `--headless-ok` / `HACKPDM_E2E_HEADLESS_OK=1` to cleanly skip UI tests if neither X11 `DISPLAY` nor `xvfb-run` is available

**Run the full client E2E suite:**
```bash
python3 tests/e2e/run_e2e.py
```

**Run specific suites or tiers:**
```bash
# End-to-end harness self-check (ephemeral Docker stack unless --odoo-url is set,
# seeds fixtures, checks 4 RBAC roles, UDS framing, live client login/nav/snapshot, and Docker cleanup)
python3 tests/e2e/run_e2e.py --suite self-check

# Desktop client & UI automation suite (88 tests across 7 modules)
python3 tests/e2e/run_e2e.py --suite client

# Filter by tier (1, 2, 3, 4, comma-separated like 1,2, or all) and substring pattern
python3 tests/e2e/run_e2e.py --suite client --tier 1,2 --filter bridge
```

---

## CLI Options (`tests/e2e/run_e2e.py`)

| Option | Default | Description |
|---|---|---|
| `--suite {all,client,self-check}` | `all` | Which suite(s) to execute (`all` runs `client`). |
| `--tier TIER` | `all` | Tier filter: `1`, `2`, `3`, `4`, comma-separated (e.g. `1,2`), or `all`. |
| `--odoo-url URL` | *(Docker stack)* | External Odoo base URL (skips ephemeral Docker lifecycle when set). |
| `--odoo-port PORT` | `28069` | Host port for the isolated E2E Odoo container (**ports `8069` and `5432` are forbidden**). |
| `--db NAME` | `e2e_hackpdm` | Target Odoo database name. |
| `--skip-client-build` | `False` | Skip `dotnet build` of the client project (with `-p:EnableAutomationAdapter=true`). |
| `--client-csproj PATH` | `Src/HackPDM.Full/HackPDM.Full.csproj` | Path to client `.csproj` to build. |
| `--client-bin PATH` | *(auto-discovered)* | Path to prebuilt `HackPDM.dll`. |
| `--keep-stack` | `False` | Keep ephemeral `e2e_*` Docker containers running after exit. |
| `--baseline-mode` | `False` | Mark report as pre-fix baseline mode (records failures transparently; still exits `1` unless `--allow-baseline-failures` is set). |
| `--allow-baseline-failures` | `False` | Exit `0` when tests fail under `--baseline-mode` (requires `--baseline-mode`). |
| `--headless-ok` | `False` | Cleanly skip desktop UI tests if neither `xvfb-run` nor a live X11 `DISPLAY` exists. |
| `--artifacts-dir DIR` | `TestResults/e2e/<UTC_STAMP>` | Directory for logs and isolated client workspaces. |
| `--json-out PATH` | *(None)* | Optional output path for structured JSON summary report. |
| `--filter SUBSTRING` | *(None)* | Substring filter for test names / IDs. |

---

## Environment Variables (`tests/e2e/harness/config.py`)

All `HACKPDM_E2E_*` settings can override defaults (CLI flags take precedence where both exist):

| Variable | Default | Purpose |
|---|---|---|
| `HACKPDM_E2E_REPO_ROOT` | Auto-detected repo root | Override repository root path. |
| `HACKPDM_E2E_ODOO_PORT` | `28069` | Host port mapped to Odoo `8069` (must not be `8069` or `5432`). |
| `HACKPDM_E2E_ODOO_URL` | `""` | Existing Odoo URL (skips managed Docker stack startup when set). |
| `HACKPDM_E2E_DB` | `e2e_hackpdm` | Odoo database name. |
| `HACKPDM_E2E_ADMIN_LOGIN` | `admin` | Odoo administrator login used by harness seeding/setup. |
| `HACKPDM_E2E_ADMIN_PASSWORD` | `admin` | Odoo administrator password for E2E DB. |
| `HACKPDM_E2E_CONTAINER_PREFIX` | `e2e_hackpdm` | Docker container/network prefix (must start with `e2e_`). |
| `HACKPDM_E2E_FORBIDDEN_CONTAINERS` | `""` | Optional comma-separated extra container name substrings refused by safety guards. |
| `HACKPDM_E2E_ARTIFACTS_DIR` | `TestResults/e2e/<UTC_STAMP>` | Output folder for test runs and logs. |
| `HACKPDM_E2E_CLIENT_CSPROJ` | `Src/HackPDM.Full/HackPDM.Full.csproj` | Client `.csproj` built with `-p:EnableAutomationAdapter=true`. |
| `HACKPDM_E2E_CLIENT_BIN` | `""` | Prebuilt `HackPDM.dll` path. |
| `HACKPDM_E2E_HEADLESS_OK` | `0` | `1`/`true` cleanly skips UI tests without X11 `DISPLAY` / `xvfb-run`. |
| `HACKPDM_E2E_SKIP_CLIENT_BUILD` | `0` | `1`/`true` skips `dotnet build`. |
| `HACKPDM_E2E_KEEP_STACK` | `0` | `1`/`true` keeps Docker containers alive after exit. |
| `HACKPDM_E2E_BASELINE_MODE` | `0` | `1`/`true` enables baseline reporting mode. |
| `HACKPDM_E2E_ODOO_IMAGE` | Pinned `ODOO_IMAGE_REF` from `.github/odoo-image.env` | Docker image ref for the `wyrmpdm-odoo` E2E container (fails closed on all-zero placeholder digest unless overridden for local dev). |
| `HACKPDM_E2E_PG_IMAGE` | `postgres:15` | PostgreSQL Docker image for E2E stack. |
| `HACKPDM_E2E_BUILD_ODOO_IMAGE` | `0` | `1`/`true` only applies if building a local `wyrmpdm-odoo` checkout context. |
| `HACKPDM_E2E_PREFER_XVFB` | `0` | `1`/`true` prefers `xvfb-run` when launching headless Linux UI tests. |

---

## Suite Architecture

### Harness (`tests/e2e/harness/`)
- `config.py` — `E2EConfig` loader, path discovery, `.github/odoo-image.env` resolution, and container/port safety assertions (`validate_safety()`).
- `docker_stack.py` — Isolated ephemeral Docker network, PostgreSQL 15, `wyrmpdm-odoo` 16.0 container lifecycle, `hackpdm` DB bootstrap, and container log capture.
- `odoo_rpc.py` — Lightweight stdlib JSON-RPC 2.0 client (`OdooJsonRpcClient`) for seeding and white-box RPC assertions.
- `seed_e2e.py` — Idempotent fixture seeding (admin, engineer, viewer users, nodes, categories, properties, types, initial directories/entries/versions, and release reviews).
- `client_driver.py` — Builds/launches `Src/HackPDM.Full/HackPDM.Full.csproj` (`net10.0-desktop`, `-p:EnableAutomationAdapter=true`) with `HACKPDM_AUTOMATION=1` and isolated workspace env vars (`HOME`, `XDG_CONFIG_HOME`, `XDG_DATA_HOME`, `HACKPDM_CONFIG_DIR`, `HACKPDM_DATA_DIR`, `HACKPDM_CREDENTIAL_STORE=memory`, `HACKPDM_AUTOMATION_PIPE`, `HACKPDM_AUTOMATION_SCREENSHOT_DIR`, `HACKPDM_X11_RENDERER=software`, `TMPDIR`), connects to `AutomationBridgeServer` over `AF_UNIX` NDJSON Unix Domain Socket (`unixSocketPath`), and provides high-level UI/workflow helpers + cleanup.
- `reporting.py` — Console and structured JSON test result reporter.

### Client & UI Automation Suite (`tests/e2e/client/`, E2E-M3 — 88 tests across 7 modules; T1: 38, T2: 38, T3: 6, T4: 6)
- `_helpers.py` — Shared `E2EContext`, `ClientE2ETestCase`, and `SharedClientTestCase` base classes for isolated vs. shared-client test runs.
- `test_automation_bridge.py` (12 tests) — Automation bridge handshake, protocol error handling, command discovery, and event streams.
- `test_startup_settings_shell.py` (20 tests) — App startup, profile settings persistence, navigation shell, and window/tab switching.
- `test_auth_updater_themes.py` (12 tests) — Login/logout flows, fail-closed session-only memory credentials (`HACKPDM_CREDENTIAL_STORE=memory`), update policy prompts (`hp.settings`), and theme switching.
- `test_graph_and_filemanager_async.py` (20 tests) — Dependency graph loading/rendering and asynchronous directory/entry loading + status computation.
- `test_pdm_workflows.py` (12 tests) — End-to-end client commit, checkout, undo checkout, get latest, logical/permanent delete, and version history download.
- `test_pairwise_tier3.py` (6 tests) — Pairwise combinations of user roles, file types/sizes, offline/online modes, and vault states.
- `test_scenarios_tier4.py` (6 tests) — Multi-user collaboration, assembly dependency propagation, conflict prevention, and large-file chunked transfers.

---

## In-Process Desktop Smoke Tests (`deps/lite/Src/HackPDM.SmokeTests.Core/` + `Src/HackPDM.Full.SmokeTests/`)

Alongside the Python E2E harness, HackPDM Full compiles the in-process smoke runner from `deps/lite/Src/HackPDM.SmokeTests.Core/` and `Src/HackPDM.Full.SmokeTests/` when `-p:EnableSmokeTests=true` (`SMOKE_TESTS`) is passed to `Src/HackPDM.Full/HackPDM.Full.csproj` (used by [`.github/workflows/odoo-integration.yml`](../../.github/workflows/odoo-integration.yml)):

```bash
# Build Full desktop client with in-process smoke runner enabled
dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-desktop -p:Platform=x64 -p:EnableSmokeTests=true -c Debug

# Run against a seeded wyrmpdm-odoo instance (exits 0 on pass, 1 on fail, 2 on timeout)
HACKPDM_SMOKE_TEST=1 HACKPDM_ODOO_ADDRESS=localhost HACKPDM_ODOO_PORT=8069 \
  HACKPDM_ODOO_DB=hackpdm_ci HACKPDM_ODOO_USER=admin HACKPDM_ODOO_PASSWORD=admin \
  HACKPDM_SMOKE_DIRECTORY=Parts HACKPDM_SMOKE_MIN_ENTRIES=3 \
  HACKPDM_SMOKE_REPORT=TestResults/smoke-report.json \
  xvfb-run -a -s "-screen 0 1600x1000x24" \
  dotnet Src/HackPDM.Full/bin/x64/Debug/net10.0-desktop/HackPDM.dll
```

- **Key `SmokeTestRunner` env vars:** `HACKPDM_SMOKE_TEST=1`, `HACKPDM_ODOO_ADDRESS` (`localhost`), `HACKPDM_ODOO_PORT` (`8069`), `HACKPDM_ODOO_DB` (required), `HACKPDM_ODOO_USER` (`admin`), `HACKPDM_ODOO_PASSWORD` (`admin`), `HACKPDM_SMOKE_DIRECTORY`, `HACKPDM_SMOKE_MIN_ENTRIES` (`1`), `HACKPDM_SMOKE_TIMEOUT` (`240`), `HACKPDM_SMOKE_PWA`, `HACKPDM_SMOKE_GROUPING` (`0`/`1`), `HACKPDM_SMOKE_PERF` (`1` for perf-only), `HACKPDM_SMOKE_A11Y` (`1`), `HACKPDM_SMOKE_TEXT_SIZE`, `HACKPDM_SMOKE_A11Y_EXTRAS` (`0` to skip), `HACKPDM_SMOKE_THEME` (read by `ThemeService`, e.g. `NavyBlue:Fancy`), `HACKPDM_SMOKE_SCREENSHOT`, `HACKPDM_SMOKE_REPORT` (`smoke-report.json`).
- **CI integration workflow ([`.github/workflows/odoo-integration.yml`](../../.github/workflows/odoo-integration.yml)):** Pulls the pinned `wyrmpdm-odoo` OCI image from `.github/odoo-image.env`, seeds test data using `/opt/hackpdm/seed_smoke_data.py` inside the container, runs `HackPDM.Full.Tests` and `deps/lite` `HackPDM.Tests`, runs the in-process smoke suite under Xvfb with `HACKPDM_CREDENTIAL_STORE=memory`, and executes the Python client E2E suite.

---

## Safety Isolation Rules

- Managed `container_prefix` values must start with `e2e_` and cannot contain forbidden substrings (`hackpdm-dev`, `hackpdm-smoke`, plus any comma-separated entries configured via `HACKPDM_E2E_FORBIDDEN_CONTAINERS`).
- Managed Docker Odoo stacks refuse host ports `8069` and `5432` (`FORBIDDEN_MANAGED_PORTS`) and require loopback hostnames (`127.0.0.1` / `localhost`).
- All desktop client tests run with isolated `HOME`, `XDG_CONFIG_HOME`, `XDG_DATA_HOME`, `HACKPDM_CONFIG_DIR`, `HACKPDM_DATA_DIR`, `HACKPDM_CREDENTIAL_STORE=memory`, `HACKPDM_AUTOMATION_SCREENSHOT_DIR`, `TMPDIR`, and temporary vault directories under the run's artifact workspace (`TestResults/e2e/<UTC_STAMP>` by default) so developer profiles and local vaults are never modified.
