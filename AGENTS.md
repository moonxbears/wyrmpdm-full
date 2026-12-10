# AGENTS.md — wyrmpdm-full Engineering Contract

Mandatory operating rules for AI coding agents working in `wyrmpdm-full`. Follow every rule literally; never bypass build, architecture, or test guards.

---

## 1. Repository Topology & Active Architecture

| Location | Role | Git Relation & Boundary |
|---|---|---|
| `wyrmpdm-full` (root) | Full desktop edition (`HackPDM.Full*`), domain engines, protocol adapters (`Src/Adapters/*`), Python E2E harness (`tests/e2e/`), packaging/CI | Primary repo (`moonxbears/wyrmpdm-full`) |
| `deps/lite` | Sealed Core kernel (`HackPDM.Core`), pure `HackPDM.Presentation`, shared `HackPDM.UI.Kernel`, `HackPDM.Lite` | Git submodule -> `https://github.com/moonxbears/wyrmpdm.git` (branch `wyrmpdm-lite`) |
| `deps/odoo` | Odoo 16 server addons (`hackpdm`, `hackpdm_test`) and server tests | Optional gitignored local reference (`wyrmpdm-odoo`); NOT a git submodule |

### Solutions & Build Configurations

| Solution | Scope & Configurations |
|---|---|
| `HackPDM.Full.sln` | 6 configs: `Debug`, `Release`, `Debug-Full`, `Release-Full`, `Debug-Lite`, `Release-Lite`. `Debug`/`Release`/`*-Full` build `Core`, `Presentation`, `Full.Graph`, `Full.Theming`, `Full.Presentation`, `Full`, and `HackPDM.Full.Tests` (skipping `HackPDM.Lite` & `HackPDM.Tests`). `*-Lite` builds only `Core`, `Presentation`, `Lite`, and `HackPDM.Tests`. |
| `HackPDM.Adapters.sln` | 2 configs (`Debug`, `Release`). Builds Core/Full libraries, `HackPDM.Full`, the 4 active adapters (`Common`, `Api`, `Mcp`, `AutomationBridge`), `HackPDM.Adapters.Tests`, and `HackPDM.Adapters.AutomationBridge.Tests`. |
| `deps/lite/HackPDM.Lite.sln` | Standalone Lite solution (`Core`, `Presentation`, `Lite`, `HackPDM.Tests`). |

### Topology, Submodule & Naming Rules

- **Cross-repo edits & strict upward flow:** Coordinated edits across `wyrmpdm-full`, `deps/lite`, and local `deps/odoo` are permitted when needed, while strictly preserving upward-only dependency flow (`wyrmpdm-odoo -> wyrmpdm-lite -> wyrmpdm-full`). Never push downward assumptions into lower repositories.
- **Zero Full knowledge in Lite:** `deps/lite` (`Core`, `Presentation`, `UI.Kernel`, `Lite`) MUST have zero references, types, assets, or feature tokens knowing about `HackPDM.Full*` or `Src/Adapters/*`.
- **Toolchain & config parity:** Keep `global.json` (`.NET SDK 10.0.103`, `Uno.Sdk 6.7.30`) and `.editorconfig` byte-for-byte identical between root and `deps/lite` (`global.json` parity is CI-enforced; `Directory.Build.props` sets `LangVersion=14`).
- **Submodule & push hygiene:** Never leave dangling or unpushed `deps/lite` gitlink pointers, and ensure `deps/lite` is clean before pushing `wyrmpdm-full`. Enable `.githooks/pre-push` (`git config core.hooksPath .githooks`; do NOT set `push.recurseSubmodules=on-demand`), always push `deps/lite` to `origin/wyrmpdm-lite` before `wyrmpdm-full` (on Windows, use `scripts/push-all.ps1`), and commit/push local `deps/odoo` separately when modified.

| Naming Surface | Prefix / Namespace | Examples |
|---|---|---|
| Assemblies, solutions, UI, release assets, client env vars | `HackPDM*` / `HACKPDM_*` | `HackPDM.Full.sln`, `HackPDM.exe`, `HackPDM-` / `HackPDM-Lite-`, `HACKPDM_AUTOMATION`, `HACKPDM_CREDENTIAL_STORE` |
| Adapter SDK, MCP URIs, error docs, GitHub slugs | `WyrmPDM.Sdk` / `wyrmpdm.*` / `WYRMPDM_*` | `HackPDM.Adapters.Api` (`RootNamespace=WyrmPDM.Sdk`), `WyrmPdmClient`, `wyrmpdm://`, `WYRMPDM_MCP_TOKEN`, `wyrmpdm.dev`, `moonxbears/wyrmpdm*` |

---

## 2. Scalability, Decoupling & Module Boundaries

### Scalability, Decoupling & Uniform Execution Contracts

- **Build for scalability & decoupling (HIGH IMPORTANCE):** Decoupled, extensible architecture is a core design mandate. Program against narrow port and lifecycle interfaces, favor composition and pluggable registration (`IFeatureModule`, `UiSlotKeys`, `CoreOperationCatalog`, `IPdmPolicyGate`), isolate pure stateless rules and immutable snapshot DTOs, and inject all collaborators explicitly. Adding a new PDM workflow, UI feature, or transport adapter MUST add a self-contained unit rather than expanding monolithic switch statements or central god-classes.
- **Uniform phase-execution interfaces for peer processes:** Related processes at the same domain level (e.g., `Commit`, `Download`, `Checkout`, `Uncheckout`, `Delete` PDM operations) MUST implement a shared, interfaced execution cycle (`PreExecute -> Execute -> PostExecute`, aligned with two-phase `Plan -> Execute` and common locking, policy, audit, and rollback hooks) rather than bespoke one-off pipelines.

### Layer & Ownership Matrix

| Layer | Projects / Units | Owns | Allowed Direct Dependencies |
|---|---|---|---|
| **0: Sealed Kernel** | `deps/lite/Src/HackPDM.Core` | Primitives, settings/logging, OS keychains, pure-C# SolidWorks OLE/CFBF parser (`SolidWorks/`), internal `OdooRpc`/`OdooTransport`/`Ops/*`, sealed ports (`IPdmWorkflowService`, `IPdmReadClient`, `IOdooReadOnlyGateway`, `IPdmSessionContext`, `IPdmPolicyGate`, `IPdmOperationLock`, `IPdmEventStream`, `CoreOperationCatalog`) | None. Internal namespace DAG: `Primitives -> Configuration/Contracts -> Application/Credentials/SolidWorks -> Odoo -> Pdm -> Ops (internal) -> Services -> Queries` |
| **1: Domain Engines** | `Src/HackPDM.Full.Theming`, `Src/HackPDM.Full.Graph` | Pure `net10.0` UI-free/HTTP-free engines: palettes/theme presets (`Full.Theming`); `IDependencyGraphService`, Sugiyama layout, filtering, link rasterization (`Full.Graph`) | `Full.Theming -> Core`; `Full.Graph -> Core, Full.Theming` (`Full.Graph` consumes `IPdmReadClient.ReadOnlyGateway` only) |
| **2: Presentation** | `deps/lite/Src/HackPDM.Presentation`, `Src/HackPDM.Full.Presentation` | Pure `net10.0` UI-free rules, contracts, and state (`EditionContracts.cs`, `UiSlotContracts.cs`, `*Rules`, `FileManagerState`, `FullUiSettings.cs`) | `Presentation -> Core`; `Full.Presentation -> Core, Presentation, Full.Graph, Full.Theming` |
| **3a: Desktop UI** | `deps/lite/Src/HackPDM.UI.Kernel` (`.projitems`), `Src/HackPDM.Full`, `deps/lite/Src/HackPDM.Lite` | Uno/WinUI heads composed via `HackAppHost` (sealing the 7 `ISealedPdmServices` ports + `IOdooReadOnlyGateway` via `SealedPdmTypes`) and ordered `IFeatureModule` modules (`KernelModule` 0 -> `FullEditionModule` 100 -> `GraphFeatureModule` & `FileTypeManagerModule` 200 -> opt-in `FullSmokeTestModule` 300 -> opt-in `AutomationBridgeModule` 500) | `Lite -> Core, Presentation` + `UI.Kernel`; `Full -> Core, Presentation, Full.Graph, Full.Theming, Full.Presentation` + `UI.Kernel` + opt-in `AutomationBridge` |
| **3b: Adapters** | `Src/Adapters/HackPDM.Adapters.{Common,Api,Mcp,AutomationBridge}` | `Common` host/policy/catalog/job registry; headless transports (`Api`/`WyrmPDM.Sdk`, `Mcp`); opt-in UI-coupled `AutomationBridge` | `Common -> Core, Full.Graph`; headless transports -> `Core, Full.Graph, Common`; `AutomationBridge -> Core, Presentation, Full.Graph` (+ Uno UI APIs) |

### Enforced Dependency & Parity Guards

- **Explicit non-transitive refs:** `Directory.Build.targets` sets `DisableTransitiveProjectReferences=true` on all pure `net10.0` non-Uno, non-test libraries. Declare every direct `<ProjectReference>` explicitly.
- **Banned symbols (`RS0030` error):** Enforced via `Microsoft.CodeAnalysis.BannedApiAnalyzers` (`.editorconfig` `dotnet_diagnostic.RS0030.severity = error`):
  - `BannedSymbols.Full.txt` (Full/Adapters) forbids `HttpClient`, `HttpMessageInvoker`, `SocketsHttpHandler`, `HttpClientHandler`, `WebClient`, `WebRequest`, `TcpClient`, `OdooRpc`, and `OdooTransport` outside `HackPDM.Core`.
  - `BannedSymbols.FullLibs.txt` (attached to `HackPDM.Full.{Theming,Graph,Presentation}`) additionally forbids `N:HackPDM.Core.Ops` and `N:System.Net.Http`.
  - `deps/lite/BannedSymbols.txt` enforces the equivalent HTTP/network bans in Lite.
- **Architecture parity tests** (`deps/lite/Src/HackPDM.Tests/Architecture/KernelArchitectureTests.cs`, `Src/HackPDM.Full.Tests/Architecture/FullParityArchitectureTests.cs`, `Src/HackPDM.Adapters.Tests/Architecture/AdapterParityArchitectureTests.cs`) enforce:
  - Zero implementations of `IPdmWorkflowService`, `IPdmReadClient`, or `IOdooReadOnlyGateway` outside `HackPDM.Core`.
  - Zero references to `HackPDM.Core.Ops`, `OdooRpc`, or `OdooTransport` outside `HackPDM.Core`.
  - Zero UI SDKs (`Microsoft.UI.*`, `Uno.*`, `Microsoft.WinUI`) in Core, Layer 1, Layer 2, or headless adapters (`Common`, `Api`, `Mcp`).
  - Zero web/transport SDKs (`Microsoft.AspNetCore`, `Grpc.*`, `HotChocolate`, `ModelContextProtocol`) in `Adapters.Common` or `Adapters.Api`.
  - `CompositeOperationCatalog` mutation names MUST remain an exact subset (1:1 parity) of `CoreOperationCatalog` mutations; Full extensions may register read-only `OperationKind.Query` operations only.
  - Every adapter host MUST enforce `PdmExecutionPolicy` and `PdmPolicyCommandGuard` uniformly — including `RequirePlanConfirmationToken`/`ExpectedPlanDigest`, `DeniedOperations`, and conditional destructive flags (`OverwriteLocalModified`, `RevertLocalChanges`, `ForceOtherMachine`, `FileConflictResolution.Overwrite`, `DeleteUnmodifiedLocalFiles`).

### Leakage Closures & SRP Rules

- **Pure Presentation & `*Rules`:** Zero filesystem/disk I/O (`System.IO.File`/`Directory`) and zero ambient static reads (`OdooDefaults.Instance`, `HackDefaults.Instance`, `AppSettingsStore.FilePath`) inside `HackPDM.Presentation`, `HackPDM.Full.Presentation`, or any `*Rules` class. Pass all snapshots and dependencies explicitly.
- **Core ports only (no concretes, no Ops, no static mutation):** ViewModels, Views, and Adapters MUST inject and call Core port interfaces (`IPdmWorkflowService`, `IPdmReadClient`, `IPdmSessionContext`, `IOdooReadOnlyGateway`) — never concrete `PdmWorkflowService`, never `HackPDM.Core.Ops.*`, and never mutating global static state (`OdooDefaults.Instance`, `HackDefaults.Instance`, `PdmConstants.TemporaryPath`).
- **No ambient service locator:** Do not call `HackAppHost.Services` inside Views, controls, or ViewModels; inject collaborators via constructors, `IFeatureModule`, or factories.
- **No WinUI types in ViewModels:** Keep `Microsoft.UI.Xaml.*` and brush/control types (e.g., `SolidColorBrush`) inside Views/converters, never inside ViewModels.
- **Forbid god-objects:** Never expand monolithic Views, ViewModels, or orchestrators. Split distinct responsibilities (command dispatch, projection/filtering, layout/rendering, transport framing, persistence) into focused, composable single-responsibility types.

### Active Product & Shipping Invariants

- **Zero-adapter default desktop publish:** `Src/HackPDM.Full/HackPDM.Full.csproj` MUST NEVER add unconditional adapter or server-framework references. `AutomationBridge` is strictly opt-in via `-p:EnableAutomationAdapter=true` (`AUTOMATION_ADAPTER`) and exposes only its 20 Core-port and UI categories (never raw Odoo RPC commands). Default Release publishes MUST contain zero `HackPDM.Adapters.*`, `Microsoft.AspNetCore.*`, `Grpc.*`, `HotChocolate.*`, or `ModelContextProtocol*` DLLs.
- **Pure-C# CAD parsing:** Parse SolidWorks files exclusively via managed C# OLE/CFBF stream readers in `deps/lite/Src/HackPDM.Core/SolidWorks/`. Maintain zero COM/Interop or vendor CAD SDK dependencies.
- **Fail-closed OS keychains:** Store credentials exclusively in OS keychains (`Win32 Credential Manager`, macOS `Security` Keychain, Linux `libsecret`) with session-only in-memory fallback (`HACKPDM_CREDENTIAL_STORE=memory`). Never write credential files to disk.
- **PDM safety semantics:** Enforce strict `user + node` checkout ownership; protect `LocalModified` files from overwrite by default unless explicitly opted in (and permitted by `AllowDestructive`); serialize mutations via `IPdmOperationLock`; honor two-phase plan/execute digests (`ExpectedPlanDigest`).
- **Direct2D-safe SVGs & exact lockstep asset counts** (enforced by `Src/HackPDM.Full.Tests/Client/FullIconAssetsTests.cs`, `ci.yml`, `desktop-release.yml`, `windows-release.yml`; update all four in lockstep for any intentional asset change):

| Asset Set | Location | Exact Count | Constraints |
|---|---|---|---|
| Bundled Fonts | `Src/HackPDM.Full/Assets/Fonts/` | `16` `.ttf` (`20` files with 4 `.ttf.manifest`) | `HackPDM.Lite` has zero bundled `Fonts/` or `Icons/` |
| Kernel Icons | `deps/lite/Src/HackPDM.UI.Kernel/Assets/Icons/` | `86` `.svg` | `viewBox="0 0 24 24"`, Direct2D-safe, zero overlap with Full Icons |
| Full Icons | `Src/HackPDM.Full/Assets/Icons/` | `138` `.svg` (`224` combined) | `viewBox="0 0 24 24"`, Direct2D-safe: forbid `transform-box`, `bx:`, `<image`, `<filter`, `<text` |
| Status Icons | `deps/lite/Src/HackPDM.UI.Kernel/Assets/StatusIcons/` | `9` `.svg` (`cm,co,dt,ft,if,lm,lo,nv,ro`) | `viewBox="0 0 16 16"`, Direct2D-safe + forbid `fill-opacity` |

- **Lockstep release & packaging contracts:**
  - Keep `vX.Y.Z` tags identical on `wyrmpdm-full` and `deps/lite` HEAD (`HackPdmVersion` in `Directory.Build.props`) and preserve per-edition `<AssemblyMetadata>` (`HackPdmEdition`, `HackPdmGitHubRepo`, `HackPdmAssetPrefix`).
  - Preserve `installer/HackPDM.iss` (`AppId={{A996291B-F998-4B0D-BF43-24A28399F485}`, `PrivilegesRequired=lowest`, `OutputBaseFilename=HackPDM-{#AppVersion}-win-x64-setup`, `HackPDM.exe`), `packaging/linux/hackpdm.desktop` (`Exec=HackPDM`, binary `HackPDM`), manual `.tar.gz` update behavior on Linux/macOS, and Schema-1 `hp.settings.client_releases_json` merge-upsert semantics in `.github/scripts/publish_client_release.py`.

---

## 3. Code Structure, Typing, Naming, SLAP & Style

### Structural Discipline, Readability & Fail-Fast Boundaries

- **Single Level of Abstraction (SLAP):** Every function, workflow orchestrator, protocol dispatcher, and ViewModel method MUST stay at one consistent abstraction level. Extract low-level mechanics — byte framing, NDJSON/JSON parsing, path/filesystem I/O, checksums, RPC query assembly, lock/digest checks, and adapter/MCP/UI result shaping — into dedicated lower-level helpers or services.
- **Visual execution tracks (top-down layout):** Organize code into linear, easy-to-follow visual tracks. Keep sequential phase steps (`PreExecute -> Execute -> PostExecute`, or `Plan` and `Execute` counterparts) and tightly coupled helper tracks physically adjacent in top-down reading order so readers follow execution linearly without jumping across distant regions.
- **Avoid deep nesting:** Keep control flow flat. Prefer early-return guard clauses, fail-fast throws, switch expressions, and extracted helpers over deeply nested `if`/`else`/`try` pyramids.
- **Avoid long functions and classes:** Constrain method and class length strictly. Split oversized methods, ViewModels, Views, and orchestrators whenever a unit grows beyond one focused responsibility or mixes lifecycle phases.
- **SLOC discipline & Lite codebase budget:** Do not drown the project in boilerplate, ceremony, or redundant wrappers; keep `deps/lite` code file lines (`*.cs`, `*.xaml`) under ~70k total where possible by favoring concise, deduplicated abstractions and deleting superseded code. Strictly forbid SLOC line-cramming (never pack multi-statement blocks/catches onto single lines or strip XML docs to game line counts).
- **Fail-fast boundary validation:** Validate inputs at every public API, command handler, and rule entry point; throw immediately (`ArgumentNullException`, `ArgumentException`, `ArgumentOutOfRangeException` for null, empty, out-of-range, or non-finite `double`/`float` values). Never silently clamp, swallow, or coerce invalid inputs.

### Strong Typing, Generics & Performant Types

- **Avoid `object` wrappers and untyped bags:** Do not use `object`, `dynamic`, `Dictionary<string, object>`, or generic `object`-backed wrapper types as shortcuts for polymorphism, registries, event payloads, or state containers.
- **Default to generics and low-allocation types:** Use strongly typed generic APIs (`<T>` with explicit constraints) and performant, allocation-conscious types (e.g., `readonly struct`, `record struct`, `Span<T>` / `ReadOnlySpan<T>`, `ValueTask<T>`, or specialized collections) to maintain compile-time safety and prevent boxing, unboxing, and avoidable heap allocations.
- **Contain unavoidable type erasure:** When heterogeneous storage, plugin/extension registries, serialization, or external interop genuinely requires internal type erasure, isolate it behind a strongly typed generic facade (e.g., typed keys/tokens and generic `Register<T>` / `Resolve<T>` methods) so runtime casting (`as`, `(T)`) never leaks into consumer code.
- **Eliminate wrappers during refactors:** When modifying legacy code that relies on `object` boxing or runtime downcasting, replace it with strongly typed generic equivalents unless blocked by an external API contract (which must be noted briefly in place).

### Canonical Vocabulary & Predictable Naming

- **No synonym drift across related processes:** Mandate one canonical vocabulary per domain concept across DTOs, Core ports, catalogs, UI commands, and adapters — never mix synonyms (e.g., `Fetch`/`Load`/`Pull` or `Remove`/`Purge`/`Delete`) for the same domain operation.
- **Predictable naming schemes:** Keep naming families uniform and immediately recognizable across layers:

| Layer / Surface | Canonical Naming Family |
|---|---|
| Core workflow ports | `Plan<Op>Async`, `Execute<Op>Async` |
| Workflow requests, commands & DTOs | `Plan<Op>Request`, `Execute<Op>Command`, `<Op>PlanDto`, `<Op>OutcomeDto` |
| Core internal ops & catalog IDs | `Op<Domain>`, `pdm.<op>` |
| Presentation, ViewModels & modules | `<Feature>Rules`, `<Feature>ViewModel`, `<Feature>Module` |

### Manual `.editorconfig` & `.gitattributes` Compliance

CI does NOT run `dotnet format` or `EnforceCodeStyleInBuild` — apply manually on every edit:

| Area | Mandatory Rule |
|---|---|
| Whitespace & EOL | `*.cs`: **tabs** (width `4`), **CRLF**, **no trailing newline** (`insert_final_newline = false`). `*.sh`, `*.desktop`, and `.githooks/*`: **LF mandatory** (`.gitattributes`). |
| Types & `this.` | Explicit types everywhere (**no `var`**). Qualify all instance fields, properties, methods, and events with **`this.`**. |
| Braces | **Allman** (newline before `{`) on `types,methods` ONLY; **K&R** (same-line `{`) on control blocks; `else`/`catch`/`finally` on same line as `}`; braces required when multiline. |
| Spacing | **No space** after control-flow keywords (`if(`, `foreach(`, `while(`); **spaces inside** non-empty parens/brackets (`Foo( a, b )`, `if( x )`, `arr[ i ]`); no spaces inside empty `()`/`[]`. |
| Structure & Naming | File-scoped namespaces; `System` usings first outside namespace with blank-line separated groups; `_camelCase` private/internal instance fields, `s_camelCase` static private/internal fields, `IPascalCase`, `PascalCase`, `camelCase`. |
| Modern C# & Docs | Prefer `System.Threading.Lock`, primary constructors, and expression-bodied properties/accessors/indexers (block bodies for methods, ctors, operators). **Forbid SLOC line-cramming**: never pack multi-statement blocks/catches onto single lines or strip XML docs to shrink LOC. |

```csharp
public int ResolveIndex( string[] items, int target )
{
	ArgumentNullException.ThrowIfNull( items );
	if( target < 0 || target >= items.Length ) {
		this._logger.LogWarning( "Index out of range." );
		throw new ArgumentOutOfRangeException( nameof( target ) );
	}

	string key = items[ target ];
	int slot = this.FindSlot( key );
	if( slot >= 0 ) {
		this._logger.LogDebug( "Resolved slot." );
	} else {
		this._logger.LogWarning( "Slot missing." );
	}

	return slot;
}
```

---

## 4. Redesigns, Legacy Replacement & Deletion Policy

- **Replace cleanly; avoid shims:** Prefer clean replacement over backwards-compatibility shims, dual code paths, or adapter-side workarounds unless explicitly requested by the user.
- **Atomic deletion in the same change:** When replacing or refactoring a component, delete all superseded source files, dead helpers, duplicate utilities, unused `<PackageReference>`/`<ProjectReference>` entries, unused config/MSBuild keys, and stale documentation in the same change.
- **Zero dead or test-only production code:** Never add or retain unused production methods, constructors, flags, or `#if` branches solely to support tests.
- **Zero reflection/stringly-typed guard escapes:** Never use `GetConstructors()`, `Type.GetType()`, or string member/type lookups to evade `BannedSymbols.Full.txt`/`BannedSymbols.FullLibs.txt`, `DisableTransitiveProjectReferences`, or `PEReader` parity tests. Expose clean typed factories or port contracts on the owning layer instead.

---

## 5. Non-Negotiable Hard Bans

1. **Hardcoding & Magic Workarounds**
   - Never commit personal/developer strings, local machine paths, unrelated host container names, or placeholder all-zero image digests as runtime fallbacks.
   - Never bypass E2E container/port guards, mask broken invariants with silent fallbacks, duplicate uncatalogued `OperationDescriptor` fallback tables across adapters (register them in `CoreOperationCatalog`), or use reflection to bypass architecture checks.
2. **Fake or Tautological Tests**
   - Never write mock-return-only tests that merely assert a stub's canned output.
   - Never treat silent skips (missing adapter DLLs in `FullParityArchitectureTests` or missing `ODOO_URL` in `HackPDM.Tests`) as passing coverage — report exact skip counts.
   - Never write brittle `File.ReadAllText`/`IndexOf` source-grep tests where behavioral tests or `PEReader` IL metadata checks belong.
   - Never synchronize tests with wall-clock `Task.Delay` sleeps (use deterministic signals/fakes), and never mutate shared statics (`OdooDefaults.Instance`, `HackDefaults.Instance`, `PdmConstants.TemporaryPath`, process env vars) outside `[Collection(..., DisableParallelization = true)]`.
   - Use hand-rolled test doubles only — **never add Moq, NSubstitute, or FakeItEasy**.
3. **Partial Implementations**
   - Never leave `TODO`/`NotImplementedException` stubs, placeholder handlers, or half-wired `IFeatureModule`/`UiSlotKeys` registrations and report work complete.
   - Never leave cross-adapter parity gaps (implementing a command or policy guard in one adapter host while omitting sibling hosts).
4. **Orphaned Legacy Code & Boilerplate Bloat**
   - Never leave commented-out code blocks, parallel `_old`/`_v2` classes, copy-pasted duplicate helpers/encoders, unused NuGet packages, or orphaned files after a refactor.
   - Never drown the codebase in boilerplate, ceremony, or redundant wrappers that bloat SLOC (keep `deps/lite` code lines under ~70k where possible), and never game line counts via single-line cramming or stripping XML docs.
5. **Unverified Completion**
   - Never claim a task is done without executing real build, analyzer, format, and test commands for every affected solution/project.
   - Always report exact pass/fail/skip counts and explicitly state any suites not executed in the current environment.
6. **Coupled Monoliths, Ad-Hoc Peer Pipelines & Naming Drift**
   - Never bolt new workflows, UI features, or adapters into monolithic switches, god-classes, or bespoke one-off peer pipelines; extend through narrow interfaces, pluggable registration, and uniform phase-execution contracts.
   - Never introduce synonym drift across related operations or bury control flow in deeply nested pyramids or oversized functions/classes.

---

## 6. Mandatory Agent Workflow, Verification Commands & Definition of Done

### 5-Step Execution Loop

1. **Inspect:** Read target files, `.csproj` references, architecture/parity tests, and `.editorconfig` conventions before editing.
2. **Plan:** Outline the exact change, affected layer boundaries, decoupled extension points/phase interfaces, and an explicit removal/migration list for all superseded code, packages, and docs.
3. **Implement:** Write decoupled, flat, compact, boilerplate-free, strongly typed code with top-down visual tracks, canonical naming, Core port interfaces, SLAP, fail-fast validation, and `.editorconfig` formatting.
4. **Delete & Reconcile:** Atomically remove all superseded files, dead helpers, duplicate utilities, unused packages/refs, and stale docs.
5. **Verify:** Run real build, format, test, and (when applicable) publish/E2E verification commands and confirm end-to-end behavior from actual output.

### Canonical Verification Commands

```powershell
# 1. Full build & Full/Parity/Asset tests
dotnet build HackPDM.Full.sln -c Release
dotnet test Src/HackPDM.Full.Tests/HackPDM.Full.Tests.csproj -c Release --no-build

# 2. Adapters build & tests (MUST build HackPDM.Adapters.sln BEFORE HackPDM.Adapters.Tests:
#    AdapterParityArchitectureTests scans built Src/Adapters/**/bin/**/HackPDM.Adapters.*.dll)
dotnet build HackPDM.Adapters.sln -c Release
dotnet test Src/HackPDM.Adapters.Tests/HackPDM.Adapters.Tests.csproj -c Release --no-build
dotnet test Src/Adapters/HackPDM.Adapters.AutomationBridge.Tests/HackPDM.Adapters.AutomationBridge.Tests.csproj -c Release -f net10.0-desktop --no-build

# 3. Lite/Core offline tests (live Odoo/keyring/big-file tests auto-skip unless ODOO_URL,
#    HACKPDM_TEST_KEYRING=1, or HACKPDM_BIG_FILE_MB are set; use -c Release-Lite on Full.sln to build Lite head)
dotnet test deps/lite/Src/HackPDM.Tests/HackPDM.Tests.csproj -c Release

# 4. Scoped format verification (manual — CI does not run dotnet format; pass the owning .sln
#    because dotnet format silently exits 0 for files not included in the target solution)
dotnet format HackPDM.Full.sln --verify-no-changes --include <full-or-lite-changed-files>
dotnet format HackPDM.Adapters.sln --verify-no-changes --include <adapter-changed-files>
```

**Zero-adapter & asset-count publish audit** (required for `.csproj`, MSBuild, `Assets/`, or packaging edits):

```powershell
# Desktop Skia (linux-x64 / osx-arm64 / osx-x64)
dotnet publish Src/HackPDM.Full/HackPDM.Full.csproj -c Release -f net10.0-desktop -p:Platform=x64 -r <RID> --self-contained true -o publish/HackPDM

# Windows WinUI 3 unpackaged (win-x64)
dotnet publish Src/HackPDM.Full/HackPDM.Full.csproj -c Release -f net10.0-windows10.0.26100.0 -p:Platform=x64 -p:RuntimeIdentifier=win-x64 -p:SelfContained=true -p:WindowsPackageType=None -o publish/HackPDM
```

Confirm `publish/HackPDM` has zero `HackPDM.Adapters.*`, `Microsoft.AspNetCore.*`, `Grpc.*`, `HotChocolate.*`, or `ModelContextProtocol*` DLLs and exact asset counts (`16` TTFs, `224` Icons, `9` StatusIcons).

**Live Odoo Smoke & Python E2E (Linux/WSL2 + Docker + X11/Xvfb ONLY — never native Windows):**

```bash
# In-process smoke build (run with HACKPDM_SMOKE_TEST=1 against seeded Odoo)
dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-desktop -p:Platform=x64 -p:EnableSmokeTests=true -c Debug

# Opaque-box E2E build & run (managed containers MUST use prefix e2e_; host ports 8069 & 5432 are FORBIDDEN; default loopback 28069)
dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-desktop -p:Platform=x64 -p:EnableAutomationAdapter=true -c Debug
python3 tests/e2e/run_e2e.py --suite client --tier all
```

### Definition of Done

- [ ] All edits obey layer/port boundaries (`RS0030` clean, zero `HackPDM.Full*` in `deps/lite`, zero concrete/static/disk/WinUI leakage) and extend via decoupled interfaces, pluggable registration, and uniform phase-execution contracts for peer processes.
- [ ] Every modified unit upholds SLAP, top-down visual tracks, flat control flow (no deep nesting), compact functions/classes, SLOC discipline (no boilerplate bloat; keep `deps/lite` under ~70k code lines where possible without line-cramming), strong typing and low-allocation generics (no untyped `object`/`dynamic` bags or leaked consumer casts), canonical naming (no synonym drift), fail-fast boundary validation, and `.editorconfig` rules (scoped `dotnet format --verify-no-changes` passes; `*.sh`/`*.desktop`/`.githooks/*` remain LF).
- [ ] All superseded code, dead helpers, duplicate utilities, unused packages/refs, and stale docs are deleted atomically; zero `TODO` stubs or commented-out code remain.
- [ ] All affected builds and test suites pass (`HackPDM.Full.sln`, `HackPDM.Full.Tests`, `HackPDM.Adapters.sln` -> `HackPDM.Adapters.Tests` + `AutomationBridge.Tests`, `HackPDM.Tests`), with exact pass/fail/skip counts reported.
- [ ] Zero-adapter publish & lockstep asset counts (`16` TTFs, `224` Icons, `9` StatusIcons) hold; `deps/lite` is clean with no dangling/unpushed submodule pointer (and local `deps/odoo` is committed/pushed separately when modified).
