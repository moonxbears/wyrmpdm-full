# HackPDM Automation & Protocol Adapters

This document describes the opt-in desktop automation bridge (`HackPDM.Adapters.AutomationBridge`), the opaque-box Python E2E test harness (`tests/e2e/`), and the standalone SDK/protocol adapter hosts in `HackPDM.Adapters.sln`.

---

## 1. Zero-Adapter Default Shipping Policy & Opt-In Build

By design (`#32 Option A`), **default desktop builds and shipped releases carry zero adapter or server-framework footprint**:

- **`wyrmpdm-lite` (`deps/lite`):** Strictly adapter-free (`HackPDM.Lite`, `HackPDM.Core`, `HackPDM.Presentation` only).
- **`wyrmpdm-full` default Release builds:** `Src/HackPDM.Full/HackPDM.Full.csproj` does **not** reference `HackPDM.Adapters.AutomationBridge` unless `-p:EnableAutomationAdapter=true` is passed at build time. CI (`ci.yml`, `desktop-release.yml`, `windows-release.yml`) audits the published output to guarantee zero `HackPDM.Adapters.*`, `Microsoft.AspNetCore.*`, `Grpc.*`, `HotChocolate.*`, or `ModelContextProtocol*` DLLs are shipped.

To compile `AutomationBridgeModule` (`AUTOMATION_ADAPTER`) into the desktop client for local automation or E2E testing:

```bash
dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-desktop -p:Platform=x64 -p:EnableAutomationAdapter=true -c Debug
```

When compiled with `-p:EnableAutomationAdapter=true`, `HackApp.ConfigureEditionModules` registers `AutomationBridgeModule` (`IWindowTracker`, `AutomationAwareDialogService`, and `IUiAutomationBootstrap` / `AutomationHost`).

---

## 2. AutomationBridge Configuration & Environment Variables

`AutomationOptions` (`Src/Adapters/HackPDM.Adapters.AutomationBridge/AutomationOptions.cs`) reads environment variables first, falling back to `settings.json` keys where applicable:

| Environment Variable | `settings.json` Fallback | Default | Purpose |
|---|---|---|---|
| `HACKPDM_AUTOMATION` | `AutomationBridgeEnabled` | `false` | Set to `1`, `true`, or `yes` to start the bridge server (deferred until the main window's first frame loads). |
| `HACKPDM_AUTOMATION_PIPE` | *(none)* | `hackpdm-automation-<pid>` | Overrides the Named Pipe / Unix Domain Socket name. |
| `HACKPDM_AUTOMATION_TOKEN` | *(none)* | Random 32-byte hex string | Pre-shared bearer token required for `initialize`. Values shorter than 16 characters are ignored and replaced with a generated CSPRNG token. |
| `HACKPDM_AUTOMATION_READONLY` | `AutomationReadOnly` | `false` | Blocks all commands without `AutomationHints.ReadOnly`. |
| `HACKPDM_AUTOMATION_NO_DESTRUCTIVE` | `AutomationNoDestructive` | `false` | Sets `AllowDestructive = false`, blocking commands marked `AutomationHints.Destructive` (and `pdm.undo_checkout` with `revert_local_changes: true`). |
| `HACKPDM_AUTOMATION_DENY` | *(none)* | *(empty)* | Comma- or semicolon-separated deny list of exact command names or `category.*` wildcards (e.g., `pdm.permanent_delete,settings.*`). |
| `HACKPDM_AUTOMATION_SCREENSHOT_DIR` | *(none)* | *(empty)* | Additional allowlisted root directory for `ui.screenshot` `save_path` (absolute `.png` paths only; allowed alongside `Path.GetTempPath()`, `PdmConstants.TemporaryPath`, and `AppDataPaths.Data`). Writing screenshots to disk is denied when `ReadOnly` is enabled or `AllowDestructive` is `false`. |
| `HACKPDM_AUTOMATION_PLUGINS` | *(none)* | *(empty)* | `Path.PathSeparator`-delimited list of `.dll` paths or directories loaded by `AutomationPluginLoader` for exported `IAutomationPlugin` implementations. |

---

## 3. Discovery File & Named-Pipe / UDS Protocol

### Discovery JSON

When `AutomationBridgeServer` starts, it cleans stale `bridge-<deadPid>.json` files and atomically writes a discovery file under `AutomationOptions.DiscoveryDirectory` (`<AppDataPaths.Data>/automation/bridge-<pid>.json`, mode `0600` on Unix):

```json
{
  "protocol": "hackpdm-automation",
  "protocolVersion": "1.0",
  "clientVersion": "1.2.0",
  "pid": 12345,
  "pipeName": "hackpdm-automation-12345",
  "unixSocketPath": "/tmp/CoreFxPipe_hackpdm-automation-12345",
  "windowsPipePath": "\\\\.\\pipe\\hackpdm-automation-12345",
  "token": "<64-hex-token>",
  "framing": "ndjson",
  "startedAt": "2026-12-09T12:00:00.0000000+00:00",
  "policy": {
    "readOnly": false,
    "allowDestructive": true,
    "denied": []
  }
}
```

- **Windows transport:** `NamedPipeServerStream` at `\\.\pipe\<pipeName>` with `PipeOptions.CurrentUserOnly`.
- **Linux / macOS transport:** `AF_UNIX` Unix Domain Socket at `<Path.GetTempPath()>/CoreFxPipe_<pipeName>` (created by .NET `NamedPipeServerStream` with current-user permissions).
- **Framing:** Newline-delimited JSON-RPC 2.0 (`ndjson`), max 32 MiB per request line, max 8 concurrent connections.

### Handshake & Built-In RPC Methods

Every connection **must** authenticate on its first message using `initialize` with the discovery `token` (verified via SHA-256 + `CryptographicOperations.FixedTimeEquals`):

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"token":"<token>","clientName":"e2e"}}
```

After `initialize` succeeds, the connection may invoke:

| RPC Method | Description |
|---|---|
| `ping` | Liveness check (`{"pong":true,"time":...}`). |
| `commands.list` | Lists registered commands with optional `category`, `search`, and `schemas` (`true`/`false`) filters. |
| `commands.invoke` | Invokes a command by `name`, `arguments` (JSON object), and optional `timeoutMs`. |
| `events.subscribe` | Streams `event` JSON-RPC notifications (bounded channel of 2000 events, optional `kindPrefix`). |
| `events.unsubscribe` | Stops streaming `event` notifications. |
| `$/cancelRequest` | Cancels an in-flight `commands.invoke` call by request `id`. |

JSON-RPC transport errors use `-32700` (parse), `-32600` (invalid request), `-32601` (method not found), `-32602` (invalid params), `-32603` (internal), `-32001` (unauthorized), and `-32002` (not initialized). Command execution failures return `AutomationResult` (`ok: false`) with `AutomationErrorCodes`: `unknown_command`, `invalid_arguments`, `not_logged_in`, `ui_unavailable`, `not_found`, `busy`, `disabled`, `server_error`, `cancelled`, `timeout`, or `internal_error`.

---

## 4. Automation Command Surface (20 Categories)

`AutomationBridge` exposes a **20-category** command surface (`P0-5`) built strictly on sealed Core ports (`IPdmWorkflowService`, `IPdmReadClient`, `IOdooReadOnlyGateway`, `IPdmSessionContext`) and UI services. Legacy direct `odoo.*` commands are retired in favor of typed PDM & read-only gateway commands (`dirs.*`, `entries.*`, `pdm.*`, `session.lookups`):

| Domain | Categories | Scope & Key Safety Notes |
|---|---|---|
| **Bridge & Events** | `automation`, `events` | `automation.list`, `automation.describe`, `events.poll`, `events.wait`. |
| **Session & Lookups** | `session` | `session.status`, `session.lookups` (read-only lookup tables: `types`, `categories`, `properties`, `filters`), plus UI login/profile helpers. |
| **Vault & Core PDM** | `dirs`, `entries`, `files`, `search`, `graph`, `pdm` | `dirs.tree`/`find`; `entries.list`/`history`/`parents`/`children`/`properties`/`versions`/`preview`/`upload_preview`/`directory_entry_ids`; `files.open`/`open_folder`/`list_local`; `search.entries`/`properties`; `graph.load`; `pdm.get_latest`, `checkout`, `undo_checkout`, `commit`, `commit_preview`, `delete`, `restore`, `permanent_delete`, `is_admin`, `plan_version_download`, `download_versions`, `resumable_download`, `resume_download`, `clear_resumable_download`, `has_active_commit`. |
| **Config & Diagnostics** | `paths`, `config`, `settings`, `logs` | `paths.convert`, `config.get`, `settings.get`, `settings.set` (marked `AutomationHints.Destructive`), `logs.tail`. |
| **Desktop UI** | `nav`, `panels`, `ui`, `dialogs`, `vm`, `operations`, `file_manager` | Navigation (`nav.*`), dockable panels (`panels.*`), visual tree inspection/invocation (`ui.*`), automated dialog capture/response (`dialogs.*`), view-model inspection (`vm.*`), active operation status/cancel (`operations.*`), and file manager commands (`file_manager.*`). |

---

## 5. Policy & Safety Gates (`PdmExecutionPolicy`, `PdmPolicyCommandGuard`, `CompositeOperationCatalog`)

All automation and protocol adapters share `HackPDM.Core.Application.PdmExecutionPolicy`:

- `ReadOnly`: Permits only `ReadOnly` operations (`PdmOperationCapabilities.ReadOnly` / `AutomationHints.ReadOnly`).
- `AllowDestructive`: Controls destructive commands (`delete`, `permanent_delete`, `settings.set`, `entries.upload_preview`, `download_versions`) as well as conditional destructive flags on otherwise non-destructive commands.
- `RequirePlanConfirmationToken`: Requires a valid `ExpectedPlanDigest` matching a freshly computed plan (`Plan*Async`) before mutating `Execute*Async` commands execute (`P0-3`).
- `DeniedOperations`: Explicit operation deny list (`category.*` or exact names).
- `MaxConcurrentReads`: Bounds concurrent read fan-out (defaults to `4` in `PdmExecutionPolicy.HeadlessSafeDefault`).

### `PdmPolicyCommandGuard` & Parity Invariants

`HackPDM.Adapters.Common.PdmPolicyCommandGuard` enforces `AllowDestructive` parity across **all** active adapter hosts (`PolicyGuardedWorkflowService` in `WyrmPdmClient` and `McpToolExecutor`, alongside `AutomationBridge`'s `AutomationPolicy`), rejecting conditional destructive flags with `PdmErrorCode.PolicyDenied` when `AllowDestructive == false`:

- `ExecuteGetLatestCommand.OverwriteLocalModified`
- `ExecuteUnCheckoutCommand.RevertLocalChanges` (and `ForceOtherMachine` where enforced)
- `ExecuteDownloadVersionsCommand.ConflictResolution == FileConflictResolution.Overwrite`
- `ExecuteLogicalDeleteCommand.DeleteUnmodifiedLocalFiles`

`CompositeOperationCatalog` (`HackPDM.Adapters.Common`) enforces **server-mutation parity** (`AdapterParityArchitectureTests`): the set of mutation names exposed by any adapter **must** exactly equal `CoreOperationCatalog.Instance` mutations. Full-edition extensions may only register strictly `OperationKind.Query` + `ReadOnly` operations (such as `pdm.dependency_graph`).

---

## 6. Opaque-Box Python E2E Harness (`tests/e2e/`)

The Python stdlib-only E2E suite in `tests/e2e/` (Linux/WSL2 + Docker + Xvfb/X11) builds `Src/HackPDM.Full/HackPDM.Full.csproj` with `-p:EnableAutomationAdapter=true`, starts an isolated PostgreSQL 15 + `wyrmpdm-odoo` container stack (from `.github/odoo-image.env`), launches the desktop client with `HACKPDM_AUTOMATION=1`, `HACKPDM_CREDENTIAL_STORE=memory` (fail-closed session-only in-memory credentials; zero disk credential files), `HACKPDM_AUTOMATION_SCREENSHOT_DIR` (scoped to the run's `isolated_home`), and isolated `HOME`/`XDG_*`/`HACKPDM_CONFIG_DIR`/`HACKPDM_DATA_DIR`, and drives it over the `AutomationBridge` Unix Domain Socket.

```bash
# Run the full client E2E suite against an isolated Docker stack
python3 tests/e2e/run_e2e.py

# Run only the harness self-check
python3 tests/e2e/run_e2e.py --suite self-check

# Run against an already-running CI Odoo instance with a prebuilt client
python3 tests/e2e/run_e2e.py --suite client --tier all --odoo-url http://localhost:8069 --db hackpdm_ci --skip-client-build
```

See [`tests/e2e/README.md`](../tests/e2e/README.md) for all CLI flags, `HACKPDM_E2E_*` environment variables, safety port locks (ports `8069` and `5432` are forbidden for managed stacks), and the in-process `SMOKE_TESTS` runner (`-p:EnableSmokeTests=true`).

---

## 7. Active Adapters (`HackPDM.Adapters.sln`)

`HackPDM.Adapters.sln` builds the 4 active adapter projects (`Common`, `Api`, `Mcp`, and `AutomationBridge`). The standalone headless adapters (`Common`, `Api`, `Mcp`) wrap `PdmAdapterHost` (`IPdmWorkflowService`, `IPdmReadClient`, `IDependencyGraphService`, `IPdmEventStream`), while `AutomationBridge` is the opt-in in-process UI automation bridge (`-p:EnableAutomationAdapter=true`). (`Rest`, `Grpc`, and `GraphQl` adapters are deferred for future implementation.)

| Project | Purpose & Entry Point |
|---|---|
| `HackPDM.Adapters.Common` | Shared `PdmAdapterHostBuilder`, `CompositeOperationCatalog`, `PdmPolicyCommandGuard`, `AdapterCallContextFactory`, `OperationJobRegistry`, and `PdmErrorCatalog`. |
| `HackPDM.Adapters.Api` | In-process `.NET` SDK (`WyrmPdmClient.ConnectAsync` / `FromHost`, `IWyrmPdmClient`, `PolicyGuardedWorkflowService`). |
| `HackPDM.Adapters.Mcp` | Model Context Protocol server (`--stdio` default, or `--http` bound to `127.0.0.1:5190/mcp` with `WYRMPDM_MCP_TOKEN` bearer auth & `McpHttpSecurityValidator`). Defaults to `AllowDestructive = false` and `RequirePlanConfirmationToken = true`. |
| `HackPDM.Adapters.AutomationBridge` | Opt-in in-process desktop UI & PDM automation server (`AutomationBridgeModule`, Named Pipe / `AF_UNIX` NDJSON JSON-RPC 2.0, 20-category command surface). |

Build and test the adapters solution with:

```bash
dotnet build HackPDM.Adapters.sln -c Release
dotnet test Src/HackPDM.Adapters.Tests/HackPDM.Adapters.Tests.csproj -c Release
dotnet test Src/Adapters/HackPDM.Adapters.AutomationBridge.Tests/HackPDM.Adapters.AutomationBridge.Tests.csproj -c Release -f net10.0-desktop
```
