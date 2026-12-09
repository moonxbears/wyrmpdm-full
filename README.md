# HackPDM (`wyrmpdm-full`)

**Open-source, local-first Product Data Management (PDM) desktop client for CAD & Odoo — Full edition.**

**HackPDM** (`wyrmpdm-full`) builds on [`wyrmpdm` (`wyrmpdm-lite` branch)](https://github.com/moonxbears/wyrmpdm/tree/wyrmpdm-lite) (consumed via the read-only `deps/lite` submodule) to deliver the full desktop experience (**WinUI 3** on Windows; **Uno Platform Skia Desktop** on Windows, Linux, and macOS), interactive dependency graph, Material 3 theme editor, accessibility & typography controls, Picture-in-Picture previews, and opt-in protocol adapters (`Src/Adapters/`).

---

## Key Features

- **Shared Sealed Kernel (`deps/lite`):** Uses the exact same `HackPDM.Core`, `HackPDM.Presentation`, and `HackPDM.UI.Kernel` commit as HackPDM Lite (`IPdmWorkflowService`, `IPdmReadClient`, `IOdooReadOnlyGateway`), enforcing strict Odoo write parity.
- **Interactive Dependency Graph (`HackPDM.Full.Graph`):** Inspect **Where Used** (parents) and **Dependents** (children) with Sugiyama layered graph layout and rasterized link rendering.
- **Material 3 Themes & Typography (`HackPDM.Full.Theming`):** Customizable Material themes, four bundled font families (`Inter`, `IBMPlexSans`, `OpenSans`, `Barlow`), smooth scrolling, tree branch guides, Picture-in-Picture (`PipWindow`) preview, and Odoo file-type manager.
- **Full Icon Set:** Combines Lite's 96 pinned database/status SVGs with 138 ecosystem & general SVGs (`234` SVGs total).
- **Opt-In Automation & Protocol Adapters (`Src/Adapters/`):** `HackPDM.Adapters.AutomationBridge` for E2E testing (`-p:EnableAutomationAdapter=true`) and standalone adapter hosts in `HackPDM.Adapters.sln` with zero footprint in default desktop Release builds.

---

## Prerequisites

| Component | Requirement | Notes |
| :--- | :--- | :--- |
| **Client Build / Runtime** | [.NET 10 SDK](https://dotnet.microsoft.com/download) (`10.0.103`, `Uno.Sdk` `6.7.30`) | Pinned in [`global.json`](global.json) (lockstep with `deps/lite/global.json`). |
| **Server** | **Odoo 16.0** + **PostgreSQL 15** | Runs `hackpdm` (`16.0.1.2.0`) behind a TLS reverse proxy. |

---

## Getting Started

### 1. Clone with Submodules

```bash
git clone --recurse-submodules https://github.com/moonxbears/wyrmpdm-full.git
```

### 2. Build, Run & Test from Source

```bash
# Build the default desktop solution in Release (no adapters)
dotnet build HackPDM.Full.sln -c Release

# Build cross-platform Uno Skia Desktop (Windows / Linux / macOS)
dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-desktop -c Release

# Build native Windows WinUI 3 (Windows only)
dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-windows10.0.26100.0 -p:Platform=x64 -c Release

# Run Full unit & architecture parity tests
dotnet test Src/HackPDM.Full.Tests/HackPDM.Full.Tests.csproj -c Release

# Build and test opt-in adapters
dotnet build HackPDM.Adapters.sln -c Release
dotnet test Src/Adapters/HackPDM.Adapters.AutomationBridge.Tests/HackPDM.Adapters.AutomationBridge.Tests.csproj -c Release -f net10.0-desktop
```

---

## Repository Structure

- `deps/lite/` — Read-only git submodule pointing to `moonxbears/wyrmpdm` (`wyrmpdm-lite` branch, never patched in-place).
- `Src/HackPDM.Full.Graph/` — Pure `.NET 10` dependency graph layout, rasterizer, and `IOdooReadOnlyGateway` loader.
- `Src/HackPDM.Full.Theming/` — Pure `.NET 10` Material 3 role palette & theme presets.
- `Src/HackPDM.Full.Presentation/` — Pure `.NET 10` Full presentation rules & view-models.
- `Src/HackPDM.Full/` — Uno.Sdk desktop executable head (`HackPDM`), importing `deps/lite/Src/HackPDM.UI.Kernel/HackPDM.UI.Kernel.projitems`.
- `Src/HackPDM.Full.SmokeTests/` — Full smoke test steps (`-p:EnableSmokeTests=true`).
- `Src/HackPDM.Full.Tests/` — Full unit tests & `FullParityArchitectureTests`.
- `Src/Adapters/` — Opt-in protocol & E2E automation adapters (`HackPDM.Adapters.sln`).
- `tests/e2e/` — Opaque-box Python E2E harness (`-p:EnableAutomationAdapter=true`).

---

## License

HackPDM (`Src/`, `tests/`) is licensed under the [GNU General Public License v3.0](LICENSE).
