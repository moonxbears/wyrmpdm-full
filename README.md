# HackPDM (`wyrmpdm-full`)

**Open-source, local-first Product Data Management (PDM) desktop client for CAD & Odoo — Full edition.**

**HackPDM** (`wyrmpdm-full`) builds on [`wyrmpdm` (`wyrmpdm-lite` branch)](https://github.com/moonxbears/wyrmpdm/tree/wyrmpdm-lite) (consumed via the `deps/lite` submodule) to deliver the full desktop experience (**WinUI 3** on Windows; **Uno Platform Skia Desktop** on Windows, Linux, and macOS), interactive dependency graph, Material 3 theme editor, accessibility & typography controls, Picture-in-Picture previews, and opt-in automation & protocol adapters (`Src/Adapters/`).

---

## Multi-Repository Topology

| Component | Repository / Path | Role & Primary Scope |
|---|---|---|
| **Lite Kernel & Client** | [`wyrmpdm` (`wyrmpdm-lite`)](https://github.com/moonxbears/wyrmpdm/tree/wyrmpdm-lite) (`deps/lite/`) | Sealed core engine (`HackPDM.Core`, `HackPDM.Presentation`, `HackPDM.UI.Kernel`) and adapter-free `HackPDM.Lite` desktop head. |
| **Full Desktop Edition** | `wyrmpdm-full` (`Src/HackPDM.Full*`) | Full desktop shell (`HackAppHost` + `KernelModule` + `FullEditionModule`, `GraphFeatureModule`, `FileTypeManagerModule`), interactive dependency graph, Material 3 theming, and read-only local extension scanner. |
| **Adapters & SDK** | `wyrmpdm-full` (`Src/Adapters/`, `HackPDM.Adapters.sln`) | Shared `Common` host/policy layer, in-process `.NET` SDK (`Api` / `WyrmPdmClient`), `Mcp` server, and opt-in in-process `AutomationBridge` (`-p:EnableAutomationAdapter=true`). (`Rest`, `Grpc`, and `GraphQl` adapters are deferred for future implementation.) |
| **Odoo Server Addon** | [`wyrmpdm-odoo`](https://github.com/moonxbears/wyrmpdm-odoo) (optional local gitignored `deps/odoo/`) | Odoo 16 `hackpdm` addon (`addons/hackpdm/`), PostgreSQL/filestore models, RBAC guards, deployment scripts, and release publisher (`deploy/publish_client_release.py`). |

---

## Key Features

- **Shared Sealed Kernel (`deps/lite`):** Composed via `HackAppHost` and `KernelModule`, using the exact same `HackPDM.Core`, `HackPDM.Presentation`, and `HackPDM.UI.Kernel` commit as HackPDM Lite (`IPdmWorkflowService`, `IPdmReadClient`, `IOdooReadOnlyGateway`) so Full modules extend UI slots and read-only projections with strict Odoo write parity.
- **Cross-Platform SolidWorks Parser (`SwFileReader`):** Pure-C# reader (`HackPDM.Core.SolidWorks.SwFileReader`) extracting references, custom properties (including Windows-1252 OLE codepage support), and preview thumbnails from both legacy OLE and 2015+ chunked SolidWorks files without SolidWorks or Document Manager.
- **Interactive Dependency Graph (`HackPDM.Full.Graph`):** Inspect **Where Used** (parents) and **Dependents** (children) with Sugiyama layered graph layout, rasterized link rendering, and explicit server/local truncation status (`MAX_DEPTH=50`, `MAX_NODES=2000`).
- **Material 3 Themes, Typography & File Type Diagnostics (`HackPDM.Full.Theming`):** Customizable Material themes, four bundled font families (`Inter`, `IBMPlexSans`, `OpenSans`, `Barlow`, 16 TTF files), smooth scrolling, tree branch guides, Picture-in-Picture (`PipWindow`) preview, and read-only Odoo file-type manager with a local unknown-extension vault scanner.
- **Full Icon Set:** Combines Lite's `95` pinned database/status SVGs (`86` file-type SVGs + `9` status SVGs: `cm`, `co`, `dt`, `ft`, `if`, `lm`, `lo`, `nv`, `ro`) with `138` ecosystem & general SVGs (`233` SVGs total: `224` in `Assets/Icons` + `9` in `Assets/StatusIcons`).
- **Fail-Closed Credential Security:** Uses OS keychains (`WindowsCredentialStore` DPAPI, `MacKeychainStore` `SecItem*`, Linux `SecretServiceStore`); when no system keyring is available, passwords stay strictly in memory for the current session with a visible warning banner (zero plaintext/static-key fallback files).
- **Zero-Adapter Default Desktop Shipping:** Default `wyrmpdm-full` desktop builds and releases ship with **zero** `HackPDM.Adapters.*` or server-framework (`AspNetCore`, `Grpc`, `HotChocolate`, `ModelContextProtocol`) binaries. `HackPDM.Adapters.AutomationBridge` is strictly opt-in via `-p:EnableAutomationAdapter=true` (see [`docs/AUTOMATION.md`](docs/AUTOMATION.md)).

---

## Prerequisites

| Component | Requirement | Notes |
| :--- | :--- | :--- |
| **Client Build / Runtime** | [.NET 10 SDK](https://dotnet.microsoft.com/download) (`10.0.103`, `Uno.Sdk` `6.7.30`) | Pinned in [`global.json`](global.json) (byte-identical to `deps/lite/global.json`); self-contained releases require no preinstalled .NET runtime. |
| **Server** | **Odoo 16.0** + **PostgreSQL 15** | Runs `hackpdm` (`16.0.1.2.0`) behind a TLS reverse proxy. |

---

## Getting Started

### 1. Install the Client (End Users)

Download the latest release from [GitHub Releases](https://github.com/moonxbears/wyrmpdm-full/releases):

- **Windows (`x64`):** Run `HackPDM-<version>-win-x64-setup.exe` (installs per-user under `%LOCALAPPDATA%\Programs\HackPDM`; no local Administrator rights required) or extract `HackPDM-<version>-win-x64.zip`. In-app updates verify SHA-256 and launch the installer directly.
- **Linux (`x64`):** Extract `HackPDM-<version>-linux-x64.tar.gz`, then run `./install-desktop-entry.sh` from the extracted `HackPDM/` directory to register the desktop entry (`hackpdm.desktop`) and icon. On Linux/macOS, in-app updates download and SHA-256-verify the `.tar.gz` archive and open its folder so you can close HackPDM and extract/replace manually.
- **macOS (`arm64` / `x64`):** Extract `HackPDM-<version>-osx-<arch>.tar.gz` and launch `HackPDM`. In-app updates download and SHA-256-verify the `.tar.gz` archive and open its folder for manual extraction/replacement.

### 2. Clone with Submodules

```bash
git clone --recurse-submodules https://github.com/moonxbears/wyrmpdm-full.git
git config core.hooksPath .githooks
```

Coordinated cross-repo edits across `deps/lite` and `wyrmpdm-full` are supported while preserving strict upward-only dependency flow (`wyrmpdm-odoo -> wyrmpdm-lite -> wyrmpdm-full`) and zero `HackPDM.Full*` knowledge in `deps/lite`. Always push `deps/lite` to `origin/wyrmpdm-lite` before pushing `wyrmpdm-full` (enforced by `.githooks/pre-push`; on Windows, use `scripts/push-all.ps1`).

### 3. Build, Run & Test from Source

```bash
# Build the default desktop solution in Release (zero adapters)
dotnet build HackPDM.Full.sln -c Release

# Build cross-platform Uno Skia Desktop (Windows / Linux / macOS)
dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-desktop -c Release

# Build native Windows WinUI 3 (Windows only)
dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-windows10.0.26100.0 -p:Platform=x64 -c Release

# Build desktop client with opt-in AutomationBridge enabled
dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-desktop -c Debug -p:EnableAutomationAdapter=true

# Run Full unit & parity architecture tests
dotnet test Src/HackPDM.Full.Tests/HackPDM.Full.Tests.csproj -c Release

# Build and test standalone protocol adapters & AutomationBridge
dotnet build HackPDM.Adapters.sln -c Release
dotnet test Src/HackPDM.Adapters.Tests/HackPDM.Adapters.Tests.csproj -c Release
dotnet test Src/Adapters/HackPDM.Adapters.AutomationBridge.Tests/HackPDM.Adapters.AutomationBridge.Tests.csproj -c Release -f net10.0-desktop
```

---

## Repository Structure

- `deps/lite/` — Git submodule pointing to `moonxbears/wyrmpdm` (`wyrmpdm-lite` branch). Coordinated cross-repo edits are permitted while preserving strict upward-only dependency flow and zero `HackPDM.Full*` knowledge in `deps/lite`; always push `deps/lite` to `origin/wyrmpdm-lite` before `wyrmpdm-full` (via `.githooks/pre-push` or `scripts/push-all.ps1`).
- `deps/odoo/` — Optional local gitignored checkout of `moonxbears/wyrmpdm-odoo` (not a git submodule; commit and push separately when modified).
- `Src/HackPDM.Full.Graph/` — Pure `.NET 10` dependency graph layout, rasterizer, and `IOdooReadOnlyGateway` loader.
- `Src/HackPDM.Full.Theming/` — Pure `.NET 10` Material 3 role palette & theme presets.
- `Src/HackPDM.Full.Presentation/` — Pure `.NET 10` Full presentation rules & view-models.
- `Src/HackPDM.Full/` — Uno.Sdk desktop executable head (`HackPDM`), importing `deps/lite/Src/HackPDM.UI.Kernel/HackPDM.UI.Kernel.projitems`.
- `Src/HackPDM.Full.SmokeTests/` — Full smoke test steps (`-p:EnableSmokeTests=true`).
- `Src/HackPDM.Full.Tests/` — Full unit tests & `FullParityArchitectureTests`.
- `Src/Adapters/` — Opt-in automation & protocol adapters (`HackPDM.Adapters.sln`): `Common`, `Api` (`WyrmPdmClient`), `Mcp`, and `AutomationBridge` (`Rest`, `Grpc`, and `GraphQl` are deferred for future implementation).
- `tests/e2e/` — Opaque-box Python E2E harness (`-p:EnableAutomationAdapter=true`; see [`tests/e2e/README.md`](tests/e2e/README.md)).
- `docs/AUTOMATION.md` — AutomationBridge protocol, environment variables, safety gates, E2E harness, and protocol adapters.
- `docs/RELEASING.md` — Lockstep Lite/Full release sequencing, CI audits, Windows Inno Setup & Unix `.tar.gz` packaging, and Odoo rollout.

---

## License

HackPDM (`Src/`, `tests/`) is licensed under the [GNU General Public License v3.0](LICENSE).
