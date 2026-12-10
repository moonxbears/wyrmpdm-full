# WyrmPDM Master Implementation Game Plan

Actionable, reconciled cross-repository implementation plan addressing every confirmed regression, security/policy gap, partial implementation, architectural boundary issue, CI/release defect, and test gap identified across the multi-repo audit of **`wyrmpdm-odoo`**, **`wyrmpdm-lite`** (`deps/lite`), and **`wyrmpdm-full`**.

> **Audit Baseline Snapshot (2026-12-09):**
> - **Build & Test Health:** All 10 build/test targets pass (`1,092 passed / 0 failed / 55 skipped` across `HackPDM.Full.Tests` [175], `HackPDM.Adapters.Tests` [60], `AutomationBridge.Tests` [110], and `deps/lite` `HackPDM.Tests` [747 passed, 55 skipped]). Zero `HackPDM.Adapters.*` or server-framework DLLs in Release desktop outputs; exact asset parity (`16` `.ttf` / `20` font files, `224` `Icons/*.svg` [86 Kernel + 138 Full, 0 overlap], `9` `StatusIcons/*.svg`, `0` Direct2D hazards).
> - **Audit Coverage:** 100% of confirmed findings across all 5 audit reports (`full-app` M1–M5/L1–L8, `legacy-parity` H1/M1–M4/L1–L4, `adapters` H1–H5/M6–M11/L12–L16/I17, `core-lite` H1–H5/M6–M14/L15–L18, and `build-e2e` H1–H3/M4–M6/L7–L8) are assigned below with all 6 cross-plan architectural reconciliations applied.
>
> **Cleanup Progress Snapshot (2026-12-10):**
> - **Completed & Verified:** `AGENTS.md` engineering contract (`§1`–`§6`); `deps/odoo` Phase 0 (`W0.1`–`W0.3`, commit `6af9709`, plus E2E/CI mirror hygiene); `deps/lite` `W2.5`, `W3.5` (locked `D1 = Option B`), `W3.9` (locked `D2 = Option A`), partial `W2.12`, plus legacy seam retirements (`AppConfig.json`, `HackPdmAllowLegacyScalarFallback`, legacy `PdmWorkflowService` compat surface, canonical resume ops in `CoreOperationCatalog`, shared `HackPDM.Presentation.Imaging.PngEncoder`); `wyrmpdm-full` removal of deferred `Rest`/`Grpc`/`GraphQl` adapters (4 active adapters remain: `Common`, `Api`, `Mcp`, `AutomationBridge`), `F2.1`–`F2.3`, `F3.1` (`D1 = Option B`), `F3.2`–`F3.6`, `A1.1`, `A1.7`, `A2.1`, `A2.2`, partial `A2.6` (`#10-L13a` & `#10-L16f`), `Order2AutomationBridgeTests` explicit assertion, `PngEncoder` deduplication, `CoreOperationCatalog` resume descriptor cleanup, neutral `Package.appxmanifest` publisher; Phase 7 `C2A`, `C3A`, `C3B`, fail-closed placeholder digest guards for `C2B`, and `C3C` items 1, 2, and 4 (plus `README.md`, `docs/AUTOMATION.md`, `docs/RELEASING.md`, and this plan reconciled).
> - **Verified Build, Test & Publish Health (2026-12-10):** `1,204 passed / 0 failed / 54 skipped` across `HackPDM.Full.Tests` (`189/189`), `HackPDM.Adapters.Tests` (`60/60`), `AutomationBridge.Tests` (`105/105`), and `deps/lite` `HackPDM.Tests` (`850 passed / 54 skipped` live/keyring/big-file); `HackPDM.Full.sln -c Release` (`0` warnings, `0` errors), `HackPDM.Adapters.sln -c Release` (`0` errors, `1` pre-existing `Uno0001` warning in `UiInspector.cs:473`), `EnableSmokeTests=true` & `EnableAutomationAdapter=true` builds (`0` errors); `linux-x64` self-contained Release publish audit (`0` forbidden adapter/server DLLs, `16` `.ttf` / `20` font files, `224` `Icons/*.svg`, `9` `StatusIcons/*.svg`); byte-for-byte `global.json` and `.editorconfig` parity verified. *(Live Odoo smoke & Python E2E remain Linux/WSL2-only and were not executed on native Windows.)*

---

## 1. Cross-Repo Execution Sequence & Phase Overview

Coordinated edits across **`wyrmpdm-odoo`**, **`deps/lite`** (`wyrmpdm-lite`), and **`wyrmpdm-full`** are permitted while strictly preserving upward-only dependency flow (`wyrmpdm-odoo` -> `wyrmpdm-lite` -> `wyrmpdm-full`), zero `HackPDM.Full*` knowledge in `deps/lite`, and push-Lite-first submodule hygiene (`scripts/push-all.ps1` / `.githooks/pre-push`; commit/push local `deps/odoo` separately) in compliance with `AGENTS.md` `§1`–`§6` (`§1` topology & submodule rules, `§2` scalability/layer boundaries, `§3` code structure/SLAP/SLOC/style, `§4` clean replacement & deletion policy, `§5` hard bans, `§6` workflow & verification DoD).

| Phase | Target Repo | Scope & Deliverables | Depends On |
|---|---|---|---|
| **Phase 0** | **`wyrmpdm-odoo`** | `W0.1` `hp.directory.logical_delete`, `W0.2` `hp.directory.restore` (fixes broken `HpDirectory.RestoreAsync`), `W0.3` `hp.directory.permanent_delete`, optional `W0.4` (>2 GiB), plus `publish-image.yml` to produce immutable `CI_IMAGE_REF` digest. | None |
| **Phase 1** | **`wyrmpdm-lite`** | `W1.1` Cleanly land 2 ahead commits (`17549cf`, `d9c269c`) + split 23 dirty files into 4 focused commits; replace `#12-M14` source-text grep tests before committing. | None |
| **Phase 2** | **`wyrmpdm-lite`** | `W2.1`–`W2.12`: Security/policy fixes (`release_notes_url`, `PdmReadClient`, `SignIn.ProfileId`, `DownloadVersions` & all 9 `RequiresPlanDigest` + `PdmPolicyGate` admin check, `PdmWorkflowService.Create(...)` factory, real plan conflicts, `OpCommit` rollback, Windows `RequestedTheme` preload, Lite CI/workflow fixes). | Phase 1 |
| **Phase 3** | **`wyrmpdm-lite`** | `W3.1`–`W3.9`: Legacy parity fixes (directory logical/permanent delete, preview & commit thumbnail parity, History download/export with deps, enriched `LookupTablesDto` + Lite/Full File Type Manager split, `Category` column, `OUTSIDE`/`MISSING` Dependents indicator, `Operators.Set`, 64-bit `long` upload offset). | Phase 0 (for `W3.1`–`W3.2`), Phase 2 |
| **Phase 4** | **`wyrmpdm-full`** | Submodule recovery & clean `deps/lite` bump to pushed `origin/wyrmpdm-lite` SHA/tag (`ci.yml:37,41` purity + `global.json` parity). | Phase 3 pushed to `origin/wyrmpdm-lite` |
| **Phase 5** | **`wyrmpdm-full`** | Desktop App & Full Libraries (`Src/HackPDM.Full*`): Theming/UI (`F1.1`–`F1.4`), Architecture/Tests (`F2.1`–`F2.3`), Boundary/SRP/Dead-code/Style (`F3.1`–`F3.6`). *(Wave A items can start in parallel with Phases 1–3; Wave B items `F1.3` & `F3.1` land after Phase 4.)* | Phase 4 (Wave B); None (Wave A) |
| **Phase 6** | **`wyrmpdm-full`** | Adapters & SDK (`Src/Adapters/*`): Security/Policy (`A1.1`–`A1.7`), Functional/Boundary (`A2.1`–`A2.6`), Comprehensive Test Suite (`A3.1`–`A3.2`). | Phase 4 (for `A1.3` & `A2.2`) |
| **Phase 7** | **`wyrmpdm-full`** | CI, Release, E2E & Docs (`C2A`, `C2B`, `C3A`, `C3B`, `C3C`): macOS runner/platform fix, immutable `CI_IMAGE_REF` pinning, `HACKPDM_CREDENTIAL_STORE=memory`, fail-closed `docker_hygiene`, `PRI257` fix, doc alignment. | Phase 0 (`CI_IMAGE_REF`), Phase 4 |
| **Phase 8** | **All 3 Repos** | End-to-End Cross-Repo Verification Gate Matrix (Stages 1–7): builds, unit/architecture tests, zero-adapter publish/asset audit, live Odoo smoke & 88-test client E2E, optional lockstep `vX.Y.Z` release. | Phases 0–7 |

---

## 2. Open Product Decisions (Locked)

Both scope choices are **locked**: **`D1 = Option B`** and **`D2 = Option A`**.

| # | Decision | Locked Choice | Alternative (Not Selected) | Affected Items |
|---|---|---|---|---|
| **D1** | **Read-Only File Types & Ignore Filters Viewer Placement** (`#9-M4` / `#7-L3`) | **Option B (Locked):** Keep `OdooFileTypeManagerView` in `HackPDM.Full`, backed by the enriched `LookupTablesDto` (`W3.5`, complete) and `IPdmReadClient.GetLookupTablesAsync` / `GetSessionStatusAsync` (`F3.1`, complete) so `OdooFileTypeManagerViewModel` eliminates all direct `OdooDefaults.Instance` / `HackDefaults.Instance` singleton coupling. | *Option A (Not Selected):* Move the pure read-only **Registered Types & Ignore Filters** viewer into `deps/lite` (`HackPDM.Presentation` + `HackPDM.UI.Kernel`) and inject Full's local vault scanner via `UiSlotKeys`. | `W3.5` (done), `F3.1` (done) |
| **D2** | **True >2 GiB File Upload Support on Odoo Server** (`#9-L4`) | **Option A (Locked):** Fix client `ContentTransfer.cs` to deserialize `upload_chunk` offset as `Result<long>` (`W3.9`, complete with `OdooRpc.Convert<long>`) while keeping Odoo's explicit 2 GiB cap (`hp_upload.py:21` `MAX_FILE_BYTES = 2**31 - 1`, aligned with Odoo 16 core `ir.attachment.file_size` `int4`). | *Option B (Not Selected / Deferred):* Execute `W0.4` in `wyrmpdm-odoo` to migrate `hp_upload.size`/`received`, `hp_version.file_size`, and `hp_entry.latest_file_size` to 64-bit `bigint` and raise `MAX_FILE_BYTES`. | `W3.9` (done), `W0.4` (not selected) |

---

## 3. Cross-Plan Architectural Reconciliations (Locked)

All six cross-cutting tensions discovered during plan verification are resolved as follows and enforced consistently throughout Sections 4–7:

1. **`AutomationBridge` Project References (`F3.2` + `A2.1`):** Move `ViewModelRules` from `HackPDM.Full.Presentation` into `Src/Adapters/HackPDM.Adapters.AutomationBridge/ViewModelRules.cs` and **remove** `AutomationBridge`'s `<ProjectReference>` to `HackPDM.Full.Presentation`. Add `<ProjectReference Include="..\..\HackPDM.Full.Graph\HackPDM.Full.Graph.csproj" />` to `HackPDM.Adapters.AutomationBridge.csproj` (aligning all 4 adapters — `Common`, `Api`, `Mcp`, `AutomationBridge` — on `HackPDM.Full.Graph`, already permitted by `AdapterParityArchitectureTests.cs:156-161` and `FullParityArchitectureTests.cs:121-126`). Call `DependencyGraphLoader.Parse(reply)` directly in `PdmAutomationCommands.Vault.cs`; move `ServerMaxDepth = 50` and `ServerMaxNodes = 2000` constants into `HackPDM.Full.Graph/DependencyGraph.cs` (re-exported by `GraphViewRules`); update `AGENTS.md` §2 (`AutomationBridge` `Allowed References`: `HackPDM.Full.Presentation` -> `HackPDM.Full.Graph`; remove `ViewModelRules` from `HackPDM.Full.Presentation`).
2. **`ui.screenshot` Allowlist vs. Client E2E Artifacts (`A1.1`):** Export `"HACKPDM_AUTOMATION_SCREENSHOT_DIR": str(self.isolated_home)` in `tests/e2e/harness/client_driver.py:_build_env` in the same PR as `A1.1`, because `test_graph_and_filemanager_async.py:113-114,356-358` (`isolated_home/screenshots/*.png`) and `test_scenarios_tier4.py:149-150` (`isolated_home/sc4_graph.png`) write under `isolated_home` (the parent of `tmp_dir` and `data_dir`).
3. **`file_manager.action` Allowlist & `RunOperationAsync` E2E Safety (`A1.2`, `A2.3`):** Include `"ShowSelectedInGraph"` (used at `test_graph_and_filemanager_async.py:78`) in `UiCommandPolicyGuard.CheckFileManagerAction`'s non-destructive allowlist alongside `Refresh`, `Select`, and `OpenFolder`. Tagging `ui.act`/`vm.invoke`/`vm.call` as `AutomationHints.Destructive` and propagating `AutomationException` out of `RunOperationAsync` are verified E2E-safe against all `no_destructive=True` and error-handling tests (`test_automation_bridge.py:171`, `test_pairwise_tier3.py:35-58,214`, `test_scenarios_tier4.py:237`, `test_pdm_workflows.py:183-196,221-229`, `_helpers.py:415-425`).
4. **Canonical `LookupTablesDto` & `EntryFilterDto` Signatures (`W3.5` + `F3.1`):** `deps/lite/Src/HackPDM.Core/Contracts/PdmDtos.cs:84-93` already maps `EntryFilterDto.Name` from `name_proto` and `FileTypeDto.Name` from `description`. Use the exact canonical signatures (no redundant `NameProto` or `FileTypeDto.Description`):
   - `EntryFilterDto(int Id, string Name, string? Regex, bool Ignored, string? Description = null)`
   - `LookupTablesDto(EntryFilters, FileTypes, Properties, Categories, bool? RestrictTypes = null, bool? RestrictProperties = null, bool IsComplete = true)` (nullable `bool?` preserves unknown vs. `false` semantics from `OdooLookupCache`).
5. **Unified Core Factory, `RequiresPlanDigest` Policy Scope, & Startup `RequestedTheme` (`W2.4`, `W2.5`, `W2.12`, `F1.3`, `A1.3`, `A2.2`):**
   - Standardize on one Ops-free factory: `PdmWorkflowService.Create(IOperationReporter? reporter = null, ILocalFileWatcher? localFiles = null, IPdmOperationLock? operationLock = null, IPdmSessionContext? sessionContext = null, PdmEventStream? eventStream = null)` (not `CreateHeadless`).
   - Add `PdmOperationCapabilities.RequiresPlanDigest` to all 9 mutating `Execute*` descriptors + `expectedPlanDigest` parameter on `pdm.execute_download_versions`; `PolicyGuardedWorkflowService` and `McpToolExecutor` enter Core's `AsyncLocal` narrowed-policy scope when invoking `IPdmWorkflowService` (and share `PdmPolicyCommandGuard.ValidatePlanDigest`).
   - Reuse existing `internal static AppUiConfig LoadUiConfig()` at `deps/lite/Src/HackPDM.UI.Kernel/Storage/AppSettingsStore.cs:40` in `App.xaml.cs` (no new `TryLoadSync()`), paired with `_osIsDarkCaptured` first-call guard in `FullThemeService.ApplyStartupResources`.
6. **Credential Store Alias Purge & `OpCommit` Cancellation Rollback (`C3A`, `W2.11`):**
   - Change `HACKPDM_CREDENTIAL_STORE: file` -> `memory` in both `odoo-integration.yml` files and `tests/e2e/README.md`, and remove the undocumented `"file"` fallback alias at `deps/lite/Src/HackPDM.Core/Credentials/CrossPlatformCredentialManager.cs:50` in `wyrmpdm-lite` (`AGENTS.md` §2, §4 & §5).
   - Wrap `PreResolveDirectoriesAsync` (`OpCommit.cs:123`) so **both** `OperationCanceledException` and non-cancellation exceptions invoke `commit.ServerClear(CancellationToken.None)` whenever `commit.id > 0`.

---

## 4. Phase 0 — `wyrmpdm-odoo` Prerequisite Work Items

> **Phase 0 Status Update:** `W0.1` (`hp.directory.logical_delete`), `W0.2` (`hp.directory.restore`), and `W0.3` (`hp.directory.permanent_delete`) are **implemented** in `deps/odoo/addons/hackpdm/models/hp_directory.py` (commit `6af9709`) with RBAC tests in `deps/odoo/tests/e2e/security/test_rbac_acls.py`. `W0.4` is not selected under locked `D2 = Option A`. `W0.5` (immutable GHCR `CI_IMAGE_REF` publish & pin) remains pending.

- [x] **W0.1 — `hp.directory.logical_delete(self, dir_ids)`** *(Completed in `deps/odoo` commit `6af9709`; addresses `#9-H1`; prerequisite for `W3.1`)*
  - **Repo:** `wyrmpdm-odoo`
  - **Files & Symbols:** `addons/hackpdm/models/hp_directory.py` (`hp_directory.logical_delete`), `tests/test_functions.py`, `tests/test_safeguards.py`, `tests/e2e/security/test_rbac_acls.py`
  - **Fix Design:** Add `@api.model def logical_delete(self, dir_ids)` callable by `group_pdm_user`+ (explicit user/entry-write RBAC guard so `group_pdm_viewer` receives `AccessError`): validate positive integer IDs; reject vault root (`parent_id == False`) with `UserError`/`ValidationError`; collect all non-deleted subtree directories and entries via recursive CTE; for non-admins, verify no subtree entry is checked out to another user (reusing `hp_guard.check_checkout_holder`); inside one transaction `.sudo().write({"deleted": True})` on entries and directories (preserving existing audit logging conventions); return deterministic `{"deleted_dir_ids": [...], "deleted_entry_ids": [...]}`.
  - **Verification:** Odoo unit tests (empty dir, nested subtree, blocked when entry held by another user, root dir rejected, viewer `AccessError`) + `tests/e2e/security/test_rbac_acls.py`.

- [x] **W0.2 — `hp.directory.restore(self, dir_ids, recursive=True)`** *(Completed in `deps/odoo` commit `6af9709`; fixes broken `HpDirectory.RestoreAsync` RPC at `HpDirectory.cs:138-151`)*
  - **Repo:** `wyrmpdm-odoo`
  - **Files & Symbols:** `addons/hackpdm/models/hp_directory.py` (`hp_directory.restore`), `tests/test_functions.py`, `tests/test_safeguards.py`, `tests/e2e/security/test_rbac_acls.py`
  - **Fix Design:** Add `@api.model def restore(self, dir_ids, recursive=True)` matching `HpDirectory.RestoreAsync` exact signature and return contract; callable by `group_pdm_user`+ (`viewer` receives `AccessError`); validate positive integer IDs; verify each target directory's parent is active (reusing `_validate_parent_id`, allowing parents also being restored in the same call); restore target dirs (and deleted descendants when `recursive=True`) via `.sudo().write({"deleted": False})`; return `{"restored_dir_ids": [...]}`.
  - **Verification:** Odoo unit tests (single/recursive restore, deleted-parent rejection, viewer denied) + security E2E.

- [x] **W0.3 — `hp.directory.permanent_delete(self, dir_ids)`** *(Completed in `deps/odoo` commit `6af9709`; addresses `#9-M1`; prerequisite for `W3.2`)*
  - **Repo:** `wyrmpdm-odoo`
  - **Files & Symbols:** `addons/hackpdm/models/hp_directory.py` (`hp_directory.permanent_delete`), `tests/test_functions.py`, `tests/test_safeguards.py`, `tests/e2e/security/test_rbac_acls.py`
  - **Fix Design:** Add `@api.model def permanent_delete(self, dir_ids)` gated by `hp_guard.require_admin(self.env, "permanent_delete")` (non-admin user & viewer receive `AccessError`); validate positive integer IDs; reject vault root (`parent_id == False`); collect all subtree directory IDs (ordered deepest-first so parent/child FK unlink succeeds) and all subtree `hp.entry` IDs (both active and deleted); call `self.env["hp.entry"].permanent_delete(entry_ids)` when non-empty; unlink subtree `hp.directory` rows deepest-first; log audit record matching `hp_entry.permanent_delete`; return `{"deleted_dir_ids": [...], "deleted_entry_ids": [...]}`.
  - **Verification:** Odoo unit tests (non-admin/viewer `AccessError`, root rejected, empty & populated subtrees purged with versions/attachments/properties, zero FK violations) + security E2E.

- [ ] **W0.4 (Deferred / Not Selected — Locked `D2 = Option A`) — >2 GiB Upload Support** *(Server half of `#9-L4`)*
  - **Repo:** `wyrmpdm-odoo`
  - **Files & Symbols:** `addons/hackpdm/models/hp_upload.py` (`MAX_FILE_BYTES`, `size`, `received`), `hp_version.py` (`file_size`), `hp_entry.py` (`latest_file_size`), migration script.
  - **Fix Design:** Only if D2 selects Option B: migrate size/offset columns to 64-bit `bigint` and raise `MAX_FILE_BYTES` while accounting for Odoo 16 core `ir.attachment.file_size` (`int4`).

- [ ] **W0.5 — Publish Immutable `wyrmpdm-odoo` CI OCI Image** *(Prerequisite for `C2B` / `#13-H3`)*
  - **Repo:** `wyrmpdm-odoo`
  - **Action:** Push `main` (and tag `16.0-<X.Y.Z>`), run `.github/workflows/publish-image.yml`, and capture `CI_IMAGE_REF=ghcr.io/moonxbears/wyrmpdm-odoo:16.0-<X.Y.Z>-ci@sha256:<64-hex-digest>` printed at `publish-image.yml:85` (must be the `ci` target image containing `/opt/hackpdm/seed_smoke_data.py`, **not** `PROD_IMAGE_REF`).

---

## 5. Phases 1–3 — `wyrmpdm-lite` Work Items

### Phase 1: `deps/lite` Dirty-Tree & Ahead-Commit Triage (`#12-H5`, `#12-M14`, `#13-H1`)

- [ ] **W1.1 — Land 2 ahead commits + split 23 dirty files into 4 clean commits & replace source-grep tests**
  - **Repo:** `wyrmpdm-lite` (`moonxbears/wyrmpdm`, branch `wyrmpdm-lite`)
  - **Current State:** `deps/lite` is 2 commits ahead of `origin/wyrmpdm-lite` (`17549cf` Order 1 parity, `d9c269c` updater Unix folder) plus 20 modified tracked files and 3 untracked test files.
  - **Fix Design:**
    1. Replace `#12-M14` brittle `File.ReadAllText` tests **before** committing:
       - `Src/HackPDM.Tests/Client/ServerFolderConfigTests.cs:164-219`: Replace `File.ReadAllText` checks on `ProfileManagerViewModel.cs` with real unit tests instantiating `ProfileManagerViewModel` (with fake `ILoginSession`/`IProfileStore`) asserting `ResetSessionState(clearVersionMismatch: true)` executes on profile/server change and clears stale version mismatch + active profile PWA sync.
       - `Src/HackPDM.Tests/Client/SettingsNavigationTests.cs:54-89`: Replace `File.ReadAllText` checks on `ApplicationSettingsView.xaml.cs`/`HomeView.xaml.cs` with real `SettingsNavigationService` + initial-section state-machine tests (extracting pure `SettingsSectionNavigationRules` if needed for headless testing).
    2. Split the 23 dirty files into 4 focused commits in `wyrmpdm-lite`:
       - **Commit A (build/startup):** `Directory.Build.props` (`UnoDisableGenerateAssemblyInfoWorkaround`), `HackPDM.Lite.sln` (`x64` AnyCPU + `SharedMSBuildProjectFiles`), `Src/HackPDM.UI.Kernel/Platforms/Desktop/Program.cs`.
       - **Commit B (dynamic server root + active profile PWA sync):** `OdooDefaults.cs`, `PwaPaths.cs`, `QueryTree.cs`, `HackSettingsViewModel.cs`, `ProfileManagerViewModel.cs` + behavioral `ServerFolderConfigTests.cs`.
       - **Commit C (`FolderTreeView` sizing/UX):** `FolderTreeView.xaml/.cs`, `RowSizing.cs`, `TreeData.cs`, `HackFileManagerView.Tree.cs/.xaml.cs`, `HackFileManagerViewModel.cs`, `HackControls.xaml`.
       - **Commit D (settings navigation & layout):** `KernelModule.cs`, `ApplicationSettingsView.xaml/.cs`, `HomeView.xaml.cs` + behavioral `ApplicationSettingsViewLayoutTests.cs` & `SettingsNavigationTests.cs`.

### Phase 2: Security, Policy, Core Workflow & Lite CI Fixes

- [ ] **W2.1 — Validate `release_notes_url` scheme (`#12-H1`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Presentation/Login/UpdateRules.cs:136-143`, `Src/HackPDM.Core/Services/ShellLauncher.cs:12-23`, `Src/HackPDM.UI.Kernel/Settings/AboutUpdatesViewModel.cs:148-149,228-229`
  - **Fix Design:** Add `UpdateRules.TryNormalizeHttpUrl(string? raw, out string? safeUrl)` allowing strictly `UriKind.Absolute` with `Scheme is "https" or "http"` (rejecting `file://`, UNC `\\`, `cmd:`, `ms-msdt:`, local executables). Enforce in **both** `UpdateRules.ParseReleaseInfo` (drop non-HTTP `release_notes_url`) and `ShellLauncher.OpenUrl` (fail closed, log warning, return `false`).
  - **Tests:** `ClientUpdateTests` & `Order1PresentationRulesTests` covering `https://`, `http://`, `file:///C:/Windows/System32/calc.exe`, `\\evil\share\run.exe`, `javascript:alert(1)`, `cmd.exe`.

- [ ] **W2.2 — Fix `PdmReadClient.SearchEntriesAsync` & `PdmReadClient` query gaps (`#12-H2`, `#12-M11`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Queries/PdmReadClient.cs:137-167,290-323,336-404,477-554,683-691`, `Src/HackPDM.Core/Queries/QuerySearch.cs:106-160,350-430`, `Src/HackPDM.Core/Queries/QueryEntryDetails.cs`
  - **Fix Design:**
    - `SearchEntriesAsync`: (1) Resolve `query.PropertyName` against `OdooDefaults.Instance.Lookups.HpProperties` (case-insensitive) to populate `SearchPropertiesRow.ID` (return `PdmErrorCode.InvalidInput` if unknown); (2) Parse `query.PropertyOperator` via operator map instead of hardcoding `Operators.ILike` (reject unknown operator with `InvalidInput`); (3) Wire `PathPattern` (`directory_complete_name ilike`), `Extension` (`type_id.file_ext =ilike`), `FileTypeId` (`type_id =`), `CategoryId` (`cat_id =`), and `LatestOnly`/`AllVersions`; (4) Fix `IncludeDeleted`: when `true`, omit `("deleted", "=", false)` (active + deleted union) instead of mapping to `DeletedRemotely` (`deleted = true` only); (5) Fix pagination via `offset + limit` (or Odoo `offset`/`limit` RPC kwargs + `search_count`) so `Offset >= Limit` works and `TotalCount`/`HasMore` are exact; (6) Populate real `LatestVersionId`, `Revision`, `FileSize`, `FileTypeName`, `CheckoutUserName`, `Deleted` in `SearchResultItemDto`.
    - `GetDirectoryTreeAsync` (`#12-M11`): Honor `query.IncludeEntryCounts` via `hp.entry.read_group(..., ['dir_id'], ['dir_id'])` (respecting `IncludeDeleted`) instead of hardcoding `EntryCount: 0`.
    - `GetEntryDetailsBatchAsync` (`#12-M11`): Propagate auth/network `PdmResult` failures instead of swallowing `.Value ?? []` into `Success`, and batch RPC reads by `entry_id in [...]` instead of 4×N sequential calls.
    - `GetEntryParentsAsync` / `GetEntryChildrenAsync` / `GetEntryHistoryAsync` (`#12-M11`): Populate `VersionRelationDto.EntryId` from the *related* `HpVersion.entry_id.id` (not `query.EntryId`), plus real `FileTypeName`, `Checksum`, and `VersionHistoryDto` fields (`AttachmentId`, `Checksum`, `FullName`, `DirectoryCompleteName`, `HasPreview`).
    - `RefreshEntryStatusAsync`: Apply `query.DirectoryCompleteName` in local path fallback.
    - `GetResumableDownloadAsync`: Log warning on corrupt resume file (matching `OpDownloadResume.Load`) and populate `CompletedVersionIds` when tracked.
  - **Tests:** `RpcAndWorkflowProductionTests` / `Order1ParityRegressionTests` with `MockOdooServer` covering all 14 `EntrySearchQuery` filters, `Offset >= Limit`, `IncludeDeleted` union, `IncludeEntryCounts`, batch failure propagation, and relation `EntryId` correctness.

- [ ] **W2.3 — Honor `SignInCommand.ProfileId` in `PdmWorkflowService.SignInAsync` (`#12-H3`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Services/PdmWorkflowService.cs:104-168`, `Src/HackPDM.Core/Services/ProfileStore.cs:250`
  - **Fix Design:** When `!string.IsNullOrWhiteSpace(command.ProfileId)`, load via `ProfileStore.SwitchToSavedProfile(command.ProfileId)` before authenticating; if not found, fail explicitly with `PdmErrorCode.NotFound`. Allow explicit `OdooUrl`/`Database`/`Username` overrides alongside `ProfileId`.
  - **Tests:** `RpcAndWorkflowProductionTests` (valid `ProfileId` switches active connection; unknown `ProfileId` returns `NotFound`).

- [ ] **W2.4 — Unify `PlanVersionDownloadAsync`/`ExecuteDownloadVersionsAsync`, `TempFolder` resume/progress/pause, all 9 `RequiresPlanDigest`, & `PdmPolicyGate` admin check (`#12-H4`, `#12-L15`; prerequisite for `A1.3` / `#10-H3`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Contracts/OperationCatalog.cs:190-386`, `Src/HackPDM.Core/Services/PdmWorkflowService.cs:952-1149,1321-1332,1603-1615,1684-1710`, `Src/HackPDM.Core/Ops/OpDownload.cs:192-196`, `Src/HackPDM.Core/Services/PdmSessionAndEvents.cs:65-98`, `Src/HackPDM.Core/Application/SessionAndPolicyContracts.cs`
  - **Fix Design:**
    1. **Dependency expansion parity (`#12-H4`):** Expand dependencies in `ExecuteDownloadVersionsAsync` via `OdooDependencyQueries.GetVersionListAsync(positiveIds)` identically to `PlanVersionDownloadAsync` (or add `bool IncludeDependencies = true` to both request/command DTOs and `PdmPlanDigest`).
    2. **`TempFolder` resume, progress & pause (`#12-H4`):** Honor `DownloadTargetKind target` in `OpDownload.RunVersionsDetailedAsync` (routing `TempFolder` to `PdmConstants.TemporaryPath/versions/{vid}` instead of `_ = target;`) and route `ExecuteDownloadVersionsAsync`'s `TempFolder` branch through `OpDownload.RunVersionsDetailedAsync`.
    3. **`OperationCatalog` & narrowed `RequirePlanConfirmationToken` (`#12-L15` + `#10-H3`):**
       - Add `"expectedPlanDigest"` parameter to `pdm.execute_download_versions` (`OperationCatalog.cs:354-357`).
       - Add `PdmOperationCapabilities.RequiresPlanDigest` to **all 9** two-phase `Execute*` operations (`execute_get_latest`, `execute_checkout`, `execute_uncheckout`, `execute_commit`, `execute_logical_delete`, `execute_restore_deleted`, `execute_permanent_delete`, `execute_download_versions`, `execute_local_delete`).
       - Expose an `AsyncLocal<PdmExecutionPolicy?>` ambient policy scope read by `PdmWorkflowService.VerifyPlanDigestAsync` so per-call narrowed policies from adapters (`PolicyGuardedWorkflowService`, `McpToolExecutor`) are enforced inside Core as well.
    4. **`PdmPolicyGate.Authorize` (`#12-L15`):** Check `operation.Capabilities.HasFlag(PdmOperationCapabilities.RequiresAdmin) && !session.Current.IsPdmAdmin` -> return `PdmErrorCode.Forbidden`.
  - **Tests:** `Order1ParityRegressionTests` & `CoreRefactorContractsTests` covering `DownloadVersions` digest roundtrip (`WorkingFolder` + `TempFolder` + resume/pause/progress), all 9 `RequiresPlanDigest` descriptors, ambient narrowed policy digest enforcement, and `PdmPolicyGate` admin rejection.

- [x] **W2.5 — Public Ops-free `PdmWorkflowService.Create(...)` factory (`#10-H5` prerequisite)** *(Completed & verified in `deps/lite`)*
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Services/PdmWorkflowService.cs:25-35`
  - **Fix Design:** Add canonical public factory `public static PdmWorkflowService Create(IOperationReporter? reporter = null, ILocalFileWatcher? localFiles = null, IPdmOperationLock? operationLock = null, IPdmSessionContext? sessionContext = null, PdmEventStream? eventStream = null)` internally passing `OpDownloadResume.Default`, keeping the internal 6-param constructor for `HackPDM.Tests` custom `OpDownloadResume` injection. Zero `HackPDM.Core.Ops` types in the public signature (unblocks deleting `PdmAdapterHostBuilder` reflection escape in `A2.2`).
  - **Tests:** `CoreRefactorContractsTests` verifying public `Create(...)` signature has zero `HackPDM.Core.Ops` types and builds a functional `IPdmWorkflowService`.

- [ ] **W2.6 — Real conflict/block computation in `PlanGetLatestAsync`, `PlanCheckoutAsync`, & `PlanLogicalDeleteAsync` (`#12-M6`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Services/PdmWorkflowService.cs:181-229,296-325,649-658,1515-1516`, `Src/HackPDM.UI.Kernel/FileManager/HackFileManagerViewModel.Commands.cs:493-501`
  - **Fix Design:**
    - `PlanGetLatestAsync`: Inspect local files for resolved target + dependency versions via `VersionFileService.ClassifyLocalSlot` to populate real `ModifiedLocalPaths` and `BlockedPaths`, include them in `PlanDigest`, and remove the partial manual `SelectedEntries` scan workaround at `HackFileManagerViewModel.Commands.cs:493-501`.
    - `PlanCheckoutAsync`: When `checkout == true`, compute real `LocalModifiedPaths` across resolved entries + dependencies (instead of hardcoding `[]` at `:1516`) and surface entries checked out to another user in conflicts/errors.
    - `PlanLogicalDeleteAsync`: Make async; fetch target `HpEntry` records from Odoo; populate `BlockedEntryIds` for non-existent, already-deleted, or checked-out-by-another-user entries (unless PDM admin); compute digest from eligible + blocked IDs.
  - **Tests:** `Order1ParityRegressionTests` with modified local dependency files and checked-out-by-other/already-deleted entries.

- [ ] **W2.7 — Fix `ResolveCommitCandidatesAsync` `recursive` on `LocalPaths` & `PlanCommitAsync` progress (`#12-M7`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Services/PdmWorkflowService.cs:530,1792-1795`
  - **Fix Design:** Pass `recursive` (not hardcoded `false`) at `:1794` when enumerating directories in `LocalPaths`, and wire `progress` in `PlanCommitAsync` via `CreateReporter` instead of `_ = progress;`.
  - **Tests:** `Order1ParityRegressionTests` (nested directory via `LocalPaths` with `recursive: true` vs `false`, plus progress event assertion).

- [ ] **W2.8 — Honor `IncludeDependencies = false` during `ExecuteCheckoutAsync` `DownloadLatestFirst` (`#12-M8`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Services/PdmWorkflowService.cs:365-373`, `Src/HackPDM.Core/Ops/OpDownload.cs:115-140`
  - **Fix Design:** Add `bool includeDependencies = true` to `OpDownload.RunLatestDetailedAsync` (skipping recursive dependency expansion when `false`) and forward `command.IncludeDependencies` from `ExecuteCheckoutAsync`.
  - **Tests:** `Order1ParityRegressionTests` (`ExecuteCheckoutAsync(DownloadLatestFirst: true, IncludeDependencies: false)` downloads only the seed entry).

- [ ] **W2.9 — Re-plan `CheckoutDecisionFlow.ResolveCheckoutAsync` when user declines dependencies (`#12-M9`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Presentation/FileManager/CheckoutDecisionFlow.cs:17-31`
  - **Fix Design:** Mirror `ResolveUnCheckoutAsync` (`:47-59`): when user declines dependency checkout, re-invoke `planCheckoutAsync` with `includeDependencies: false` so `ExpectedPlanDigest` matches `IncludeDependencies = false`.
  - **Tests:** `Order1PresentationRulesTests` asserting declined-dependency path returns the `includeDependencies: false` digest.

- [ ] **W2.10 — Fix `VersionFileService.ClassifyLocalSlot` unreadable local file classification (`#12-M10`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Pdm/VersionFileService.cs:492-493`, `Src/HackPDM.Core/Ops/OpDownload.cs:362-368`
  - **Fix Design:** When `strictLatest == true` and `Checksums.OfFile(localPath)` returns `null`, return `FilterSlotKind.UnreadableLocal` (not `Ready`) so `OpDownload` skips with `VersionSkipReason.UnreadableLocal`.
  - **Tests:** `Order1ParityRegressionTests` (locked/unreadable local file skipped with `UnreadableLocal`, never overwritten).

- [ ] **W2.11 — Roll back staged Odoo commit on exceptions AND cancellation (`#12-M12` + Reconciliation #6)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Ops/OpCommit.cs:123-159`
  - **Fix Design:** Wrap `PreResolveDirectoriesAsync` (`:123`) and `ServerCommit` so **both** `OperationCanceledException` and non-cancellation exceptions invoke best-effort `await commit.ServerClear(CancellationToken.None)` (with warning log on failure) whenever `commit.id > 0` before returning/rethrowing.
  - **Tests:** `Order1ParityRegressionTests` (failure and cancellation mid-`PreResolveDirectoriesAsync` both invoke `ServerClear`).

- [ ] **W2.12 — Dynamic `Ctrl+1..N` nav tooltips, Windows `RequestedTheme` preload, Lite CI/credential alias & hygiene (`#12-M13`, `#7-M4`, `#12-L16`–`#12-L18`, `#13-H2`, `#13-H3`, `#13-M4`, `#13-L8`)** *(Partially complete in current cleanup: credential `"file"` alias purge, `macos-15-intel` + `Platform`, fail-closed placeholder `ODOO_IMAGE_REF`, `<DefaultLanguage>en-US</DefaultLanguage>`, and dead-code/hygiene cleanups for `_roots`, `QueryEntryDetails`, `SwFileReader`, `UiLockRulesTests`, and `StatusWindowReporter` are done; dynamic `Ctrl+1..N` tooltips, Windows `RequestedTheme` preload, `Fill="#F0AD32"`, `OpDownload` ternary, and remaining silent catches remain pending)*
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:**
    - `Src/HackPDM.UI.Kernel/Hosting/KernelModule.cs:60-68` + `Src/HackPDM.UI.Kernel/Shell/HomeView.xaml.cs`: Remove hardcoded `(Ctrl+3)`/`(Ctrl+4)` from `NavPageRegistration.Tooltip`; compute shortcut suffix dynamically in `HomeView` from ordered 1-based page index (`ShellNavigationRules`).
    - `Src/HackPDM.UI.Kernel/App.xaml.cs:42,58-63,168-171,202-211` (`#7-M4` + Reconciliation #5): On `#if WINDOWS`, call existing `AppSettingsStore.LoadUiConfig()` (`AppSettingsStore.cs:40`) in `HackApp` ctor before `theme.ApplyStartupResources(Resources, RequestedTheme, startupConfig)` and `SyncRequestedTheme(theme.IsDarkActive)` so Windows locks the user's true saved Light/Dark polarity.
    - `Src/HackPDM.Core/Credentials/CrossPlatformCredentialManager.cs:50` + `.github/workflows/odoo-integration.yml:137` (Reconciliation #6): Update `HACKPDM_CREDENTIAL_STORE: file` -> `memory` in `odoo-integration.yml:137` and delete the undocumented `"file"` alias in `CrossPlatformCredentialManager.cs:50`.
    - `.github/workflows/desktop-release.yml:24-31,64-68` (`#13-H2`): Replace retired `macos-13` (use `macos-15-intel` or cross-publish on `macos-14`) and parameterize `-p:Platform=${{ matrix.platform }}` (`ARM64` for `osx-arm64`, `x64` for `linux-x64`/`osx-x64`).
    - `.github/odoo-image.env:1` + `.github/workflows/odoo-integration.yml:67-72` (`#13-H3`): Pin `ODOO_IMAGE_REF` to Phase 0 `CI_IMAGE_REF` (`16.0-<ver>-ci@sha256:<digest>`) and fail closed on all-zero placeholder digests.
    - `Src/HackPDM.Lite/HackPDM.Lite.csproj`: Add `<DefaultLanguage>en-US</DefaultLanguage>` (`PRI257` parity with Full).
    - `Src/HackPDM.UI.Kernel/FileManager/HackFileManagerView.xaml:304` (`#12-L16`): Replace hardcoded `Fill="#F0AD32"` with a theme token brush (`HackWarningBrush` / `SystemControlForegroundAccentBrush`).
    - Dead code & hygiene (`#12-L16`–`#12-L18`): Fix identical ternary in `OpDownload.cs:250-252`; delete unused `_roots` in `HackPDM.Lite/Defaults/SystemThemeController.cs:26,54`; remove unused `operationLock` param in `QueryEntryDetails.cs:27`; remove unused `deep` param on `SwFileReader.GetDependencies` (`SwFileReader.cs:29`, or align `ISwDocumentReader`); replace Full-only window names `"OdooFileTypeManagerView"`/`"PipWindow"` in `HackPDM.Tests/Client/UiLockRulesTests.cs:27,29` with neutral names; add `HackLogger.Warn`/`Debug` in silent catches at `EntryFileService.cs:179`, `StatusWindowReporter.cs:91`, `OdooSettingsViewModel.cs:157,219`, `Login/HackUpdater.cs:187`.
  - **Tests:** `ShellNavigationRulesTests` (4-page Lite vs 5-page Full dynamic shortcuts), `AppSettingsStore` preload test, `UiLockRulesTests`.

### Phase 3: Legacy Parity Fixes in Lite/Kernel

- [ ] **W3.1 — Logical Delete Directory marking `hp.directory.deleted = true`, including empty dirs (`#9-H1`)** *(Depends on `W0.1`)*
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Odoo/Models/HpDirectory.cs` (`LogicalDeleteAsync`), `Src/HackPDM.Core/Contracts/PdmDtos.cs:436-455` (`PlanLogicalDeleteRequest`, `ExecuteLogicalDeleteCommand`, `DeletePlanDto`, `DeleteOutcomeDto`), `Src/HackPDM.Core/Contracts/OperationCatalog.cs:275-294`, `Src/HackPDM.Core/Ops/OpDelete.cs` (`LogicalDeleteDirectoriesDetailedAsync`), `Src/HackPDM.Core/Services/PdmWorkflowService.cs:649-718`, `Src/HackPDM.UI.Kernel/FileManager/HackFileManagerViewModel.Commands.cs:393-401`
  - **Fix Design:** Add optional `DirectoryId`/`DirectoryIds` and `DeletedDirectoryIds` to logical-delete DTOs and catalog; call `HpDirectory.LogicalDeleteAsync` (refusing vault root with `ValidationFailed` and honoring `DeleteUnmodifiedLocalFiles` for contained entries); route `LogicalDeleteDirectoryAsync` through `PlanLogicalDeleteAsync`/`ExecuteLogicalDeleteAsync` with `DirectoryId` directly so empty remote directories can be soft-deleted and restored via `W0.2`.
  - **Tests:** `Order1ParityRegressionTests` (empty dir soft-delete, populated dir soft-delete + `DeleteUnmodifiedLocalFiles`, root dir rejected, restore roundtrip).

- [ ] **W3.2 — Permanent Delete Directory in Tree context menu + workflow (`#9-M1`)** *(Depends on `W0.3`)*
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Odoo/Models/HpDirectory.cs` (`PermanentDeleteAsync`), `Src/HackPDM.Core/Contracts/PdmDtos.cs:483-495`, `Src/HackPDM.Core/Contracts/OperationCatalog.cs:321-337`, `Src/HackPDM.Core/Ops/OpDelete.cs` (`PermanentDeleteDirectoriesDetailedAsync`), `Src/HackPDM.Core/Services/PdmWorkflowService.cs:858-945`, `Src/HackPDM.UI.Kernel/FileManager/HackFileManagerView.xaml:502-505`, `HackFileManagerViewModel.Commands.cs`
  - **Fix Design:** Add optional `DirectoryId`/`DirectoryIds`/`TargetDirectoryIds` to permanent-delete DTOs and catalog; enforce admin + reject vault root + require `ConfirmPermanentDeletion`; add admin-gated `"Permanent"` item under Tree `Delete` submenu wired to `PermanentDeleteDirectoryCommand` with strong two-step confirmation prompt.
  - **Tests:** `Order1ParityRegressionTests` (admin succeeds on empty & populated dirs, non-admin `Forbidden`, root rejected, missing `ConfirmPermanentDeletion` rejected).

- [ ] **W3.3 — Preview & Commit Thumbnail Parity (`#9-M2`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/SolidWorks/SwFileReader.cs:45-52` + `ISwDocumentReader`, `Src/HackPDM.Core/Ops/OpCommitStaging.cs:328-341` (`PreviewOf`), `Src/HackPDM.Core/Queries/QueryEntryDetails.cs:165-170` (`GetLocalPreviewImageAsync`), `Src/HackPDM.UI.Kernel/FileManager/HackFileManagerViewModel.Inspector.cs:102-138`, `Src/HackPDM.UI.Kernel/Infrastructure/PreviewImageLoader.cs:58-70`
  - **Fix Design:**
    1. In `SwFileReader`, check `"PreviewPNG"` first, then fall back to pre-2015 `"Preview"` OLE stream (extracting BMP/DIB payload, prepending 14-byte `BITMAPFILEHEADER` for raw DIB, validating via `PreviewImageValidator.HasSupportedImageHeader`).
    2. In `OpCommitStaging.PreviewOf` and `QueryEntryDetails.GetLocalPreviewImageAsync`, extract previews for SolidWorks files (PNG + pre-2015 BMP) **and** native image files matching `PreviewImageValidator.SupportedExtensions` (`.png`, `.jpg`, `.jpeg`, `.bmp`, `.gif`, `.webp`) when `fileLength <= PreviewImageValidator.MaxBytes` and header validates.
    3. In `HackFileManagerViewModel.Inspector.cs`, for `FileStatus.Lo`, `Cm`, or `Lm` (with existing local file), prefer **local preview first** (falling back to remote `LatestId` preview if null) so checked-out (`Cm`) files never display stale thumbnails.
    4. In `PreviewImageLoader.cs:58-70` (`#else` non-Windows), decode supported image extensions via `BitmapImageLoader.TryDecodeBgra` instead of returning `null`.
  - **Tests:** `SwFileReaderTests` (synthetic pre-2015 `"Preview"` BMP/DIB OLE stream), `Order1ParityRegressionTests` (commit `.png`/`.jpg` stages `preview_image`; >4 MiB skipped cleanly), Inspector unit test asserting `Cm`/`Lm` prefers local preview over remote.

- [ ] **W3.4 — History `Download With Dependencies` Context Menu + Arbitrary Export Folder (`#9-M3`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.UI.Kernel/FileManager/HackFileManagerView.xaml:1012-1029` (`HistoryContextFlyout`), `Src/HackPDM.Core/Contracts/PdmDtos.cs:9-13,496-512`, `Src/HackPDM.Core/Ops/OpDownload.cs`, `Src/HackPDM.UI.Kernel/FileManager/HackFileManagerViewModel.Commands.cs:825-854`
  - **Fix Design:** Add `"Download With Dependencies..."` and `"Export With Dependencies to Folder..."` items to `HistoryContextFlyout`; add `DownloadTargetKind.CustomFolder` + `string? CustomTargetDirectory = null` (validating non-empty directory and downloading version + recursive dependency tree preserving relative vault paths without mutating the active working vault); wire `DownloadHistoryWithDependenciesAsync` and `ExportHistoryWithDependenciesAsync` via folder picker dialog. *(Coordinates with `W2.4`.)*
  - **Tests:** `Order1ParityRegressionTests` exporting a version + dependency chain to a temp folder and verifying active vault is untouched.

- [x] **W3.5 — Enrich `LookupTablesDto` & `EntryFilterDto` (`#9-M4`, `#7-L3` prerequisite; Locked `D1 = Option B` + Reconciliation #4)** *(Completed & verified in `deps/lite`)*
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Contracts/PdmDtos.cs:84-93`, `Src/HackPDM.Core/Queries/PdmReadClient.cs:101-110`
  - **Fix Design:**
    1. Apply canonical Reconciliation #4 DTO extensions:
       - `EntryFilterDto(int Id, string Name, string? Regex, bool Ignored, string? Description = null)`
       - `LookupTablesDto(EntryFilters, FileTypes, Properties, Categories, bool? RestrictTypes = null, bool? RestrictProperties = null, bool IsComplete = true)`
    2. Populate all new fields in `PdmReadClient.GetLookupTablesAsync` from `OdooLookupCache`.
    3. Under **Locked D1 = Option B**: `OdooFileTypeManagerView` stays in `HackPDM.Full` (`F3.1`), backed strictly by enriched `IPdmReadClient.GetLookupTablesAsync` and `GetSessionStatusAsync` with zero `OdooDefaults.Instance`/`HackDefaults.Instance` singleton coupling.
  - **Tests:** `CoreRefactorContractsTests` verifying `LookupTablesDto` JSON source-gen roundtrip and `PdmReadClient.GetLookupTablesAsync` populating `Description`/`RestrictTypes`/`RestrictProperties`/`IsComplete`.

- [ ] **W3.6 — Expose `Category` column in `HackFileManagerView.xaml` (`#9-L1`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.UI.Kernel/FileManager/HackFileManagerView.xaml:640-654,760-776`, `HackFileManagerView.EntryList.cs`
  - **Fix Design:** Wire already-populated `EntryRow.Category` (`QueryEntryList.cs:157,190`, `EntryRowKeys` at `RowModels.cs:168`) as a column in both flat and grouped list templates with matching header sorting and persisted column width/order.
  - **Tests:** EntryList column-key mapping unit test asserting every `EntryRowKeys` column has a matching header/binding.

- [ ] **W3.7 — Flag `OUTSIDE` PWA / `MISSING` local references in Dependents (`Children`) tab (`#9-L2`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Services/RowModels.cs:222-226` (`ChildrenRow`), `Src/HackPDM.Core/Queries/QueryEntryDetails.cs:234-260` (`ReadLocalChildren`), `Src/HackPDM.UI.Kernel/Controls/EntryDetailTabs.cs`
  - **Fix Design:** In `ReadLocalChildren`, check `PwaPaths.IsInsideDirectory(resolvedPath, PwaPaths.Vault)` and `File.Exists(resolvedPath)`; add `bool IsOutsideVault` / `bool IsMissing` (with `[OUTSIDE]` / `[MISSING]` badge/tooltip in `EntryDetailTabs.cs`) so users spot invalid references before commit.
  - **Tests:** Unit tests on `QueryEntryDetails.ReadLocalChildren` with in-vault, out-of-vault (`OUTSIDE`), and missing local SolidWorks references.

- [ ] **W3.8 — Add `"Is Set"` (`IS NOT NULL`) search property operator (`#9-L3`)**
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Primitives/PdmEnums.cs` (`Operators.Set`), `Src/HackPDM.Core/Odoo/OdooDomain.cs`, `Src/HackPDM.Core/Queries/QuerySearch.cs:120-126,395-415`, `Src/HackPDM.Presentation/Search/SearchRules.cs:25-27`, `Src/HackPDM.UI.Kernel/Search/SearchOdooViewModel.cs`
  - **Fix Design:** Add `Operators.Set` (`"Is Set"`): no value required in `SearchRules.ValidatePropertyFilter`; emit `(targetField, "!=", false)` for `text`/`number`/`date` (and match any existing `hp.version.property` row for `yesno` since boolean `false` is a valid set value); disable value input in `SearchOdooView` when `Unset` or `Set` is selected.
  - **Tests:** `SearchRulesTests` & `QuerySearch` domain-builder tests for `Operators.Set` across `text`, `number`, `date`, `yesno`.

- [x] **W3.9 — 64-bit `long` upload chunk offset in `ContentTransfer.cs` (`#9-L4` client half; Locked `D2 = Option A`)** *(Completed & verified in `deps/lite`, including `OdooRpc.Convert<long>` `Int64` support)*
  - **Repo:** `wyrmpdm-lite`
  - **Files & Symbols:** `Src/HackPDM.Core/Pdm/ContentTransfer.cs:281-297`
  - **Fix Design:** Change `Result<int> reply = await OdooRpc.ExecuteAsync<int>(...)` to `Result<long> reply = await OdooRpc.ExecuteAsync<long>(...)`.
  - **Tests:** `RpcAndWorkflowProductionTests` mocking `upload_chunk` returning an offset `> int.MaxValue` and asserting `long` parsing without overflow.

---

## 6. Phase 4 — `deps/lite` Submodule Recovery & Bump (`wyrmpdm-full`)

- [ ] **S4.1 — Advance `deps/lite` cleanly after Phase 1–3 push (`#13-H1` / `#12-H5`)**
  - **Repo:** `wyrmpdm-full`
  - **Procedure:**
    1. Ensure all Phase 1–3 changes (including the 2 ahead commits and 23 dirty files) are committed, tested, and pushed to `origin/wyrmpdm-lite` in `moonxbears/wyrmpdm`.
    2. Ensure `deps/lite` is clean with zero dangling or unpushed gitlink pointers (push `deps/lite` to `origin/wyrmpdm-lite` before `wyrmpdm-full`, e.g., via `scripts/push-all.ps1` / `.githooks/pre-push`), or advance cleanly via:
       ```bash
       git -C deps/lite fetch origin wyrmpdm-lite --tags
       git -C deps/lite checkout <pushed-lite-sha-or-vX.Y.Z>
       git add deps/lite
       ```
    3. Verify `git -C deps/lite status --porcelain` is empty, `git -C deps/lite merge-base --is-ancestor "$(git -C deps/lite rev-parse HEAD)" origin/wyrmpdm-lite` exits `0`, and `diff -u deps/lite/global.json global.json` is empty (required by `.github/workflows/ci.yml:34-43`).
    4. Commit staged `wyrmpdm-full` workspace cleanups (`Rest`/`Grpc`/`GraphQl` removals, `AGENTS.md`, `TreeBranchGeometryTests.cs`) alongside or immediately preceding Phases 5–7.

---

## 7. Phases 5–7 — `wyrmpdm-full` Work Items

### Phase 5: Desktop App & Full Libraries (`Src/HackPDM.Full*`)

> **Wave Ordering:** **Wave A** (`F1.1`, `F1.2`, `F1.4`, `F2.1`, `F2.2`, `F2.3`, `F3.2`, `F3.3`, `F3.4`, `F3.5`, `F3.6`) has zero `wyrmpdm-lite` prerequisites and can proceed in parallel with Phases 1–3. **Wave B** (`F1.3`, `F3.1`) lands after Phase 4.

#### 5.1 Theming & UI Fixes

- [ ] **F1.1 — `HackPanelStrokeBrush` honoring custom overrides & `HighContrastText` (`#7-M1`, Wave A)**
  - **Files & Symbols:** `Src/HackPDM.Full.Theming/ThemePresets.cs` (`PanelStroke`), `Src/HackPDM.Full/Themes/ThemeService.cs` (`ApplyStartupResourcesCore:306-314`, `UpdateDerivedBrushes:602-609`, `SetHighContrastText:193`, `ResetColor:231`, `ResetAll:239`, `FlushDeferredThemeChanged:708`)
  - **Fix Design:** Add `ThemePresets.PanelStroke(IReadOnlyDictionary<string, uint> scheme, AppForm form)` (delegating existing `(AppPalette, AppForm)` overload to it); compute startup `activePanelStroke`/`lightPanelStroke`/`darkPanelStroke` from effective/high-contrast display schemes; compute `UpdateDerivedBrushes` `panelStroke` from `_applied` instead of raw preset; always update panel stroke on `SetHighContrastText`, `ResetColor`, `ResetAll`, and `FlushDeferredThemeChanged`.
  - **Deletions:** Remove redundant `bool updatePanel` parameter from `ApplyUpdate` and `UpdateDerivedBrushes` in `ThemeService.cs`.
  - **Verification:** New unit test in `Src/HackPDM.Full.Tests/Core/ThemePresetsTests.cs` (`HighContrastText` + custom `Primary`/`OutlineVariant` overrides for `AccentPanels` false/true) + extend `FullSmokeExtension.ThemeChecksAsync` (`:214`).

- [ ] **F1.2 — `FullThemeService.Revert()` firing `BranchLinesChanged` (`#7-M2`, Wave A)**
  - **Files & Symbols:** `Src/HackPDM.Full/Themes/ThemeService.cs` (`Revert:242-246`)
  - **Fix Design:** Capture `bool branchLinesChanged = _settings.ShowTreeBranchLines != _savedSettings.ShowTreeBranchLines;` before restoring `_savedSettings`; after `ApplyUpdate(...)`, raise `if (branchLinesChanged) BranchLinesChanged?.Invoke();` so `BranchGuidesFolderTreeDecorator` (`:45-63`) resyncs `BranchLinesToggle.IsChecked` and redraws guides on open `FolderTreeView`s.
  - **Verification:** Extend `FullSmokeExtension.FullBehaviorsAndFileTypesStepAsync` (`:288-292`) to toggle branch lines, subscribe to `BranchLinesChanged`, call `Revert()`, and assert event fired and value restored.

- [ ] **F1.3 — Windows startup `RequestedTheme` preload coordination (`#7-M4`, Wave B — requires `W2.12`)**
  - **Files & Symbols:** `Src/HackPDM.Full/Themes/ThemeService.cs:61-63,115-147`
  - **Fix Design:** Capture raw OS polarity (`bool _osIsDarkCaptured`) **only** on the first `ApplyStartupResources` call (before `SyncRequestedTheme` mutates `Application.Current.RequestedTheme`), preventing `OnLaunched`'s second call from overwriting `SystemIsDark`. Adopt `ThemeRules.ResolveStartupDark(...)` at `:136` and remove whichever duplicate overload stays unused (`ThemeRules.cs:70-73`).
  - **Verification:** Add two-phase startup OS-polarity unit test in `Src/HackPDM.Full.Tests/Client/M3_1ThemeLogicTests.cs` + Windows smoke check starting with saved `NavyBlue` under Light OS without `HACKPDM_SMOKE_THEME`.

- [ ] **F1.4 — `AccessibilitySettingsView` live sync with external changes (`#7-L4`, Wave A)**
  - **Files & Symbols:** `Src/HackPDM.Full/Settings/AccessibilitySettingsView.xaml.cs` (`ctor:20-25`, `SyncFromSettings:27-44`)
  - **Fix Design:** Resolve `IThemeController`; subscribe `_typography.TypographyChanged` and `_theme.ThemeChanged` on `Loaded` (calling `SyncFromSettings()`) and unsubscribe both on `Unloaded`, guarded by `if (!_syncing)`.
  - **Verification:** Extend `FullSmokeExtension` to open `AccessibilitySettingsView`, mutate typography externally, and assert `HighContrastToggle.IsOn` and `ListFontSlider.Value` update live.

#### 5.2 Architecture & Test Hardening

- [x] **F2.1 — Audit built `HackPDM.Full` (`HackPDM.dll`) head + `BannedSymbols` hardening + `NetArchTest` cleanup (`#7-M3` / `#13-M6`, Wave A)** *(Completed & verified)*
  - **Files & Symbols:** `BannedSymbols.Full.txt`, new `BannedSymbols.FullLibs.txt`, `Src/HackPDM.Full.{Theming,Graph,Presentation}/*.csproj`, `Src/HackPDM.Full.Tests/Architecture/FullParityArchitectureTests.cs`, `Src/HackPDM.Full.Tests/HackPDM.Full.Tests.csproj:13`, `AGENTS.md` §2
  - **Fix Design:**
    1. Add `T:HackPDM.Core.Odoo.OdooRpc` and `T:HackPDM.Core.Odoo.OdooTransport` to `BannedSymbols.Full.txt` (verified `HackPDM.UI.Kernel` has 0 refs to either).
    2. Add `BannedSymbols.FullLibs.txt` banning `N:HackPDM.Core.Ops` and `N:System.Net.Http` on `HackPDM.Full.Theming`, `HackPDM.Full.Graph`, and `HackPDM.Full.Presentation` (cannot ban `Core.Ops` globally on `HackPDM.Full.csproj` because imported `HackPDM.UI.Kernel` uses `OpDownloadResume.Default`).
    3. Extend `FullParityArchitectureTests.cs` with `BuiltFullHeadAssembly_EnforcesZeroCorePorts_ZeroBannedTokens_AndZeroDefaultAdapters()` using `System.Reflection.Metadata.PEReader` on built `Src/HackPDM.Full/bin/**/HackPDM.dll` (failing if missing in Release build): assert **0** `HackPDM.Adapters.*`, `Microsoft.AspNetCore.*`, `ModelContextProtocol*`, `Grpc.*`, `HotChocolate.*`, or `System.Net.Http` refs; **0** Core port interface implementations; **0** `OdooRpc`/`OdooTransport`/`HttpClient` type refs; plus a scoped `Src/HackPDM.Full/**/*.cs` check asserting **0** `HackPDM.Core.Ops` refs in Full-owned source files.
    4. Remove unused `<PackageReference Include="NetArchTest.eNhancedEdition" Version="1.4.5" />` from `Src/HackPDM.Full.Tests/HackPDM.Full.Tests.csproj:13` and update `AGENTS.md` §2 table to note `PEReader`/metadata suites.
  - **Verification:** `dotnet build HackPDM.Full.sln -c Release && dotnet test Src/HackPDM.Full.Tests/HackPDM.Full.Tests.csproj -c Release --no-build`.

- [x] **F2.2 — Purge dead `DependencyGraphLoader.Parse(IReadOnlyDictionary)` & harden `JsonElement`/failure tests (`#7-M5`, Wave A)** *(Completed & verified)*
  - **Files & Symbols:** `Src/HackPDM.Full.Graph/DependencyGraph.cs:160-206,239-284`, `Src/HackPDM.Full.Tests/Operations/DependencyGraphLoaderTests.cs:6-96`
  - **Fix Design:** Delete `Parse(IReadOnlyDictionary<string, object?>)` and its 6 private helpers (`DictText`, `DictInt`, `DictLong`, `DictBool`, `AsObjInt`, `DictIds`, plus unused `using System.Globalization;`); migrate all rich/malformed/5 GB parsing tests in `DependencyGraphLoaderTests.cs` to production `Parse(JsonElement)`; add negative `DependencyGraphService.LoadAsync` tests (`UpstreamError`, `Cancelled`, null ctor guards, `ToOdooDirection` for `Children`/`Parents`/`Both`).
  - **Verification:** `dotnet test Src/HackPDM.Full.Tests/HackPDM.Full.Tests.csproj -c Release` (`DependencyGraphLoaderTests`).

- [x] **F2.3 — Missing unit tests, replace brittle `File.ReadAllText` test, & fix `FullSmokeExtension` (`#7-L5`, Wave A)** *(Completed & verified)*
  - **Files & Symbols:** `Src/HackPDM.Full.Presentation/Graph/GraphViewRules.cs`, `Src/HackPDM.Full/Graph/DependencyGraphViewModel.cs:816-825`, `Src/HackPDM.Full.Tests/Client/M3_2GraphLogicTests.cs:175-199`, new `Src/HackPDM.Full.Tests/Client/GraphActionAndSessionTests.cs`, `Src/HackPDM.Full.SmokeTests/FullSmokeExtension.cs:294-308`
  - **Fix Design:**
    1. Add `GraphActionAndSessionTests.cs` testing `GraphActionRules.CanShowInGraph` (empty, local/null/<=0 IDs, mixed) and `GraphSessionState` / `FileManagerState.GetGraphState()` (`TakePendingGraphRoots`, `MarkStale` preserving roots/direction/folder, `Reset` clearing all).
    2. Extract `GraphViewRules.TryApplyLimitChange(...)` called from `DependencyGraphViewModel.HandleLimitChanged:816-825`; delete brittle `File.ReadAllText`/`IndexOf` test (`M3_2GraphLogicTests.cs:175-199`) and unit-test re-entrant suppressed limit writes directly.
    3. Replace tautological `FilteredTypes.Count >= 0` in `FullSmokeExtension.cs:301` with `fileTypesPage.IsLoaded && fileTypesPage.ViewModel.CountSummaryText.Length > 0`, and invoke `RefreshCommand` + `ScanVaultCommand` asserting `UnknownScanStatusText` transitions off initial prompt text.
  - **Verification:** `HackPDM.Full.Tests` + `-p:EnableSmokeTests=true` build & smoke run.

#### 5.3 Lite↔Full Boundary, SRP, Dead-Code & Style Cleanup

- [x] **F3.1 — `OdooFileTypeManagerViewModel` enriched DTO adoption & stale-scan handling (`#7-L3` / `#9-M4`, Wave B — requires `W3.5`; Locked `D1 = Option B` + Reconciliation #4)** *(Completed & verified)*
  - **Files & Symbols:** `Src/HackPDM.Full/Settings/OdooFileTypeManagerViewModel.cs`, `Src/HackPDM.Full/Modules/FileTypeManagerModule.cs`, `Src/HackPDM.Full.Presentation/Settings/OdooFileTypeRules.cs`, `Src/HackPDM.Full.Tests/Client/M3_2OdooFileTypeLogicTests.cs`
  - **Fix Design:**
    - Under **Locked D1 = Option B**: Keep `OdooFileTypeManagerView` in Full, refactor `OdooFileTypeManagerViewModel` to use `IPdmReadClient.GetLookupTablesAsync` and `GetSessionStatusAsync` exclusively (eliminating all direct `OdooDefaults.Instance` / `HackDefaults.Instance` reads at `:95,136,167,184,243,301`).
    - On successful `RefreshAsync` while `_hasScannedVault == true`, either re-run the local scan automatically against refreshed DTOs or mark `_hasScannedVault` stale with an explicit status banner (`"Server rules were refreshed — click Scan Vault again to re-evaluate unknown extensions."`).
  - **Deletions:** Remove obsolete `OdooSessionEpoch`, `CaptureEpoch`, `IsSameSession`, `IsStillValid`, `EvaluateRefresh`, `IsCompleteLookupCache`, `BuildRows(OdooLookupCache)`, and `ScanLocalUnknownExtensions(string?, OdooLookupCache?, ...)` from `OdooFileTypeRules.cs`.
  - **Verification:** Update `M3_2OdooFileTypeLogicTests.cs` for canonical `LookupTablesDto` + stale-scan invalidation.

- [x] **F3.2 — Move `ViewModelRules` into `AutomationBridge` & align adapter graph reference (`#7-L7`, Wave A + Reconciliation #1)** *(Completed & verified)*
  - **Files & Symbols:** Move `Src/HackPDM.Full.Presentation/Automation/ViewModelRules.cs` -> `Src/Adapters/HackPDM.Adapters.AutomationBridge/ViewModelRules.cs` (namespace `HackPDM.Adapters.AutomationBridge`); update `ViewModelAutomation.cs:13` and `ViewModelDiscoveryPolicyTests.cs`; in `HackPDM.Adapters.AutomationBridge.csproj`, **remove** `<ProjectReference>` to `HackPDM.Full.Presentation` and **add** `<ProjectReference Include="..\..\HackPDM.Full.Graph\HackPDM.Full.Graph.csproj" />`; update `AGENTS.md` §2 table.
  - **Deletions:** `Src/HackPDM.Full.Presentation/Automation/ViewModelRules.cs` (and empty `Automation/` folder).
  - **Verification:** `HackPDM.Full.sln`, `HackPDM.Adapters.sln`, `AutomationBridge.Tests` (`ViewModelDiscoveryPolicyTests`), `AdapterParityArchitectureTests`.

- [x] **F3.3 — Remove silent `catch` blocks (`#7-L1`, Wave A)** *(Completed & verified)*
  - **Files & Symbols:** `Src/HackPDM.Full/Controls/TreeBranchGuides.cs:457` (narrow to `catch (ArgumentException)` or log unexpected via `HackLogger.Warn`), `Src/HackPDM.Full/Controls/SmoothScroll.cs:152,161` (log fallback via `HackLogger.Warn`, rate-limited/log-once).

- [x] **F3.4 — Purge dead / test-only production code (`#7-L2`, Wave A — `AGENTS.md` §4, §5 & §6)** *(Completed & verified)*
  - **Exact Deletions:**
    1. `Src/HackPDM.Full.Graph/DependencyGraph.cs:160-206,239-284` (`Parse(IReadOnlyDictionary)` + 6 helpers — via `F2.2`).
    2. `Src/HackPDM.Full/Controls/TreeBranchGuides.cs:235-255` (`SaveShowLines`, `SetAllExpanded`).
    3. `Src/HackPDM.Full/Graph/DependencyGraphViewModel.cs:353` (`SetCurrentForm(GraphForm)`).
    4. `Src/HackPDM.Full.Presentation/Configuration/FullUiSettings.cs:109-118,126-127` (`TextScaleFor`, `ListFontDeltaFor`, `RowScaleFor`, `TextScale`, `ListFontDelta`) + update `Src/HackPDM.Full.Tests/Core/FullUiSettingsTests.cs:226-227,256-258`.
    5. `Src/HackPDM.Full/Windowing/PipPreviewHost.cs:16,67,100` (write-only `_lastSnapshot`).
    6. `Src/HackPDM.Full.Presentation/Settings/OdooFileTypeRules.cs:77-79` (`IsStillValid` + `OdooLookupCache` overloads in `F3.1`).
    7. `Src/HackPDM.Full.Presentation/Themes/ThemeRules.cs:70-73` (unused `ResolveStartupDark` overload in `F1.3`).

- [x] **F3.5 — Guard `LinkRaster` against `scale <= 0` / non-finite (`#7-L6`, Wave A)** *(Completed & verified)*
  - **Files & Symbols:** `Src/HackPDM.Full.Graph/LinkRaster.cs:60-68,229-230`
  - **Fix Design:** Validate `!double.IsFinite(request.Scale) || request.Scale <= 0` -> throw `ArgumentOutOfRangeException` (`AGENTS.md` §3).
  - **Verification:** Add negative unit tests in `Src/HackPDM.Full.Tests/Core/LinkRasterTests.cs` for `0`, `-1`, `double.NaN`, `double.PositiveInfinity`.

- [x] **F3.6 — `.editorconfig` explicit-type (`var`) cleanup (`#7-L8`, Wave A)** *(Completed & verified)*
  - **Files & Lines:** `GraphFilter.cs:112,192`; `DependencyGraphViewModel.cs:559,629,649,658,684,820`; `FileTypeManagerModule.cs:37,38,41`; `NodeGraphView.cs:530,572,828`; `ThemeService.cs:310,315,345,360,374,388,414,452,476,715`; `OdooFileTypeManagerViewModel.cs:101,186,315,319,323`.
  - **Fix Design:** Replace remaining `var` declarations with explicit types per `.editorconfig:95-97`.

---

### Phase 6: Adapters & SDK (`Src/Adapters/*`)

#### 6.1 Security & Policy Fixes

- [x] **A1.1 — `ui.screenshot` policy gate & safe `save_path` containment (`#10-H1` + Reconciliation #2)** *(Completed & verified)*
  - **Repo:** `wyrmpdm-full`
  - **Files & Symbols:** `Src/Adapters/HackPDM.Adapters.AutomationBridge/UiAutomationCommands.cs:246,319-324,340-368`, `AutomationOptions.cs` (`ScreenshotDirectoryVariable = "HACKPDM_AUTOMATION_SCREENSHOT_DIR"`), `tests/e2e/harness/client_driver.py:_build_env`
  - **Fix Design:**
    - Keep in-memory base64 `ui.screenshot` (no `save_path`) allowed under `UiRead`.
    - When `save_path` is provided: (1) If `Policy.ReadOnly`, throw `AutomationException.Disabled`; (2) Require `.png` extension, canonicalize via `Path.GetFullPath`, reject NUL/invalid chars, and enforce containment under an allowlisted root (`Path.GetTempPath()`, `PdmConstants.TemporaryPath`, `AppDataPaths.Data`, or `HACKPDM_AUTOMATION_SCREENSHOT_DIR`) via leaf helper `IsPathUnderAllowedRoot` (trailing separator + symlink/reparse check via `FileSystemInfo.ResolveLinkTarget`), rejecting escapes with `AutomationException.Invalid`; (3) When `!Policy.AllowDestructive`, open with `FileMode.CreateNew` (failing with `AutomationException.Disabled` if target exists).
    - **E2E Sync (Reconciliation #2):** Export `"HACKPDM_AUTOMATION_SCREENSHOT_DIR": str(self.isolated_home)` in `tests/e2e/harness/client_driver.py:_build_env` in the same change.
  - **Verification:** `AutomationBridge.Tests` (`UiAutomationPolicyTests`) + E2E screenshot tests (`test_graph_and_filemanager_async.py:114,358`, `test_scenarios_tier4.py:150`).

- [ ] **A1.2 — Fail-closed `AllowDestructive` & `Policy.Denied` gating on `file_manager.action`, `ui.act`, `vm.invoke`, `vm.call` (`#10-H2` + Reconciliation #3)**
  - **Repo:** `wyrmpdm-full`
  - **Files & Symbols:** `UiAutomationCommands.Workflows.cs:131-146`, `UiAutomationCommands.cs:277-299,428-448`, `AutomationPolicy` (expose `internal bool IsDenied(string name)`), new leaf `UiCommandPolicyGuard.cs`
  - **Fix Design:**
    - Tag `ui.act`, `vm.invoke`, and `vm.call` with `AutomationHints.Destructive` (`session.login`/`logout` call `InvokeVmCommandInScopeAsync` internally, bypassing registry, so `no_destructive=True` E2E login keeps working). Also check `Policy.IsDenied` inside `vm.invoke`/`vm.call` for VM commands mapping to denied `pdm.*` operations even when `AllowDestructive == true`.
    - In `file_manager.action`, enforce `UiCommandPolicyGuard.CheckFileManagerAction(policy, actionName)` before `RunInUiScopeAsync`: explicit non-destructive allowlist (`Refresh`, `Select`, `OpenFolder`, **`ShowSelectedInGraph`** — Reconciliation #3); map PDM-equivalent actions (`Delete`->`pdm.delete`, `PermanentDelete`->`pdm.permanent_delete`, `DeleteLocal`->`pdm.delete`, `UndoCheckout`->`pdm.undo_checkout`, `Commit`->`pdm.commit`, `Checkout`->`pdm.checkout`, `GetLatest`->`pdm.get_latest`, `DownloadVersions`->`pdm.download_versions`, `Restore`->`pdm.restore`); fail closed with `AutomationException.Disabled` when `!policy.AllowDestructive` and action is not allowlisted, or when `policy.IsDenied(mappedPdmCommand)`.
  - **Verification:** `UiAutomationPolicyTests` in `AutomationBridge.Tests`.

- [ ] **A1.3 — Enforce `RequirePlanConfirmationToken` per-call narrowing across ALL 9 `Execute*` operations (`#10-H3`; requires `W2.4` + Reconciliation #5)**
  - **Repo:** `wyrmpdm-full` (after `W2.4` in `wyrmpdm-lite`)
  - **Files & Symbols:** `Src/Adapters/HackPDM.Adapters.Common/PdmPolicyCommandGuard.cs` (add shared `ValidatePlanDigest`), `Src/Adapters/HackPDM.Adapters.Api/PolicyGuardedWorkflowService.cs:227-255`, `Src/Adapters/HackPDM.Adapters.Mcp/McpToolExecutor.cs:299-313`, `Src/HackPDM.Adapters.Tests/Api/WyrmPdmClientAndPolicyTests.cs:26-55`, `Src/HackPDM.Adapters.Tests/Mcp/McpAdapterTests.cs:134-196`
  - **Fix Design:** Centralize `PdmPolicyCommandGuard.ValidatePlanDigest(effective, descriptor, expectedPlanDigest)` checking `effective.RequirePlanConfirmationToken && (descriptor.Capabilities.HasFlag(RequiresPlanDigest) || (descriptor.Name.StartsWith("pdm.execute_", OrdinalIgnoreCase) && descriptor.Name != "pdm.execute_resume_download"))`; invoke Core's `AsyncLocal` narrowed-policy scope from `W2.4` when forwarding to `IPdmWorkflowService`; update existing tests to supply `ExpectedPlanDigest` under `HeadlessSafeDefault`.
  - **Verification:** `[Theory]` across all 9 `Execute*` ops in both `WyrmPdmClientAndPolicyTests` (`DesktopDefault` + `WithNarrowedPolicy(RequirePlanConfirmationToken: true)`) and `McpAdapterTests`, asserting `PreconditionFailed` with zero inner workflow calls.

- [ ] **A1.4 — Policy-guarded SDK Read Client (`IWyrmReadClient` / `PolicyGuardedReadClient`) (`#10-M8`)**
  - **Repo:** `wyrmpdm-full`
  - **Files & Symbols:** `Src/Adapters/HackPDM.Adapters.Api/IWyrmPdmClient.cs:102-110`, new `Src/Adapters/HackPDM.Adapters.Api/PolicyGuardedReadClient.cs`, `Src/Adapters/HackPDM.Adapters.Api/WyrmPdmClient.cs:181-243`
  - **Fix Design:** Add `IWyrmReadClient` (NOT implementing `IPdmReadClient` or exposing raw `IOdooReadOnlyGateway`, preserving `AGENTS.md` §2 & `AdapterParityArchitectureTests.cs:65-83,229-243`); change `IWyrmPdmClient.Vault` to `IWyrmReadClient`; wrap `IPdmReadClient _inner` in `PolicyGuardedReadClient` with `WithNarrowedPolicy(PdmExecutionPolicy)` authorizing every method through `_policyGate.Authorize(...)` using canonical `CoreOperationCatalog` descriptors (`pdm.probe_server`, `pdm.session_status`, `pdm.lookup_tables`, `pdm.directory_tree`, `pdm.find_directories`, `pdm.list_entries`, `pdm.entry_details`, `pdm.search_entries`, `pdm.get_preview`, `pdm.get_resumable_download`) + explicit read-only fallback descriptors (`pdm.is_pdm_admin`, `pdm.directory_entry_ids`, `pdm.refresh_entry`, `pdm.versions_batch`, `pdm.searchable_properties`, `pdm.read_version_content`).
  - **Verification:** `AdapterParityArchitectureTests` + new `WyrmPdmClientAndPolicyTests` verifying `PolicyDenied` on `DeniedOperations` and `Unauthenticated` on `RequiresAuth` reads.

- [ ] **A1.5 — MCP HTTP security hardening (`#10-M9`)**
  - **Repo:** `wyrmpdm-full`
  - **Files & Symbols:** `Src/Adapters/HackPDM.Adapters.Mcp/McpHttpSecurityValidator.cs:28-53`, `McpServerLaunchOptions.cs:83-85,147-148,171-179`, `Program.cs:60-79`
  - **Fix Design:** (1) Fail closed in `McpHttpSecurityValidator.ValidateRequest`: null/whitespace `ExpectedBearerToken` always returns `401 Unauthorized`; (2) In `--http` mode, require explicit `WYRMPDM_MCP_TOKEN` or `--token` (fail fast with `ArgumentException` instead of silently generating an unprinted token); (3) Enforce loopback-only `--bind` (`127.0.0.1`, `::1`, `localhost` via `IPAddress.IsLoopback`), rejecting `0.0.0.0`, `*`, and non-loopback hosts with `ArgumentException`.
  - **Verification:** `McpAdapterTests` unit + Kestrel loopback HTTP integration tests (`401`, `403`, `WWW-Authenticate`, `200`, non-loopback `--bind` throw, missing `--http` token throw).

- [ ] **A1.6 — Bounded streaming NDJSON line reader & per-connection concurrency cap (`#10-M11`)**
  - **Repo:** `wyrmpdm-full`
  - **Files & Symbols:** `Src/Adapters/HackPDM.Adapters.AutomationBridge/AutomationBridgeServer.cs:23-24,200-288`
  - **Fix Design:** Replace `StreamReader.ReadLineAsync` with leaf helper `BoundedUtf8LineReader` enforcing true `MaxLineBytes` UTF-8 bytes before buffering (sending `-32600` `"message too large"` and draining/closing cleanly on overflow); add `SemaphoreSlim` `_concurrencyGate` (`MaxConcurrentRequestsPerConnection = 16`, disposed in `finally`) returning immediate busy error when saturated.
  - **Verification:** `AutomationBridgeHardeningTests` (configurable internal `maxLineBytes` overflow test + >16 concurrent slow requests cap test).

- [x] **A1.7 — Constant-time SHA-256 token comparison in `AutomationBridgeServer` (`#10-L12`)** *(Completed & verified)*
  - **Repo:** `wyrmpdm-full`
  - **Files & Symbols:** `Src/Adapters/HackPDM.Adapters.AutomationBridge/AutomationBridgeServer.cs:299-300`
  - **Fix Design:** Hash both supplied and expected tokens with `SHA256.HashData(Encoding.UTF8.GetBytes(...))` before `CryptographicOperations.FixedTimeEquals` (matching `McpHttpSecurityValidator.cs:106-108`) to avoid leaking token length.
  - **Verification:** `AutomationBridgeHardeningTests` (wrong-length, empty, and mismatched tokens).

#### 6.2 Functional & Boundary Fixes

- [x] **A2.1 — Fix `graph.load` in `AutomationBridge` to parse real Odoo `[[parent, child]]` array edges (`#10-H4` + Reconciliation #1)** *(Completed & verified)*
  - **Repo:** `wyrmpdm-full`
  - **Files & Symbols:** `Src/HackPDM.Full.Graph/DependencyGraph.cs` (host `ServerMaxDepth = 50`, `ServerMaxNodes = 2000`, re-exported by `GraphViewRules`), `Src/Adapters/HackPDM.Adapters.AutomationBridge/HackPDM.Adapters.AutomationBridge.csproj` (reference `HackPDM.Full.Graph` per Reconciliation #1), `Src/Adapters/HackPDM.Adapters.AutomationBridge/PdmAutomationCommands.Vault.cs:428-451,544-609`
  - **Fix Design:** Call `DependencyGraphLoader.Parse(reply)` directly from `PdmAutomationCommands.Vault.cs`; preserve fallback `Roots = parsed.Roots.Count > 0 ? parsed.Roots : entryIds`; return `{ parsed.Roots, parsed.Nodes, parsed.Edges, parsed.Truncated, ServerMaxDepth, ServerMaxNodes }`.
  - **Deletions:** Delete duplicated `ParseDependencyGraphJson` and its 4 private JSON helpers (`PdmAutomationCommands.Vault.cs:544-609`).
  - **Verification:** `CoreAutomationCommandsTests.GraphLoad_ParsesOdooTupleEdgesNodesRootsAndTruncation` with realistic Odoo `[[1,2],[2,3]]` payload.

- [x] **A2.2 — Remove `PdmAdapterHostBuilder` reflection escape (`#10-H5`; requires `W2.5` + Reconciliation #5)** *(Completed & verified)*
  - **Repo:** `wyrmpdm-full`
  - **Files & Symbols:** `Src/Adapters/HackPDM.Adapters.Common/PdmAdapterHostBuilder.cs:1-2,312,335-356`
  - **Fix Design:** Replace reflection invocation in `CreateDefaultWorkflowService` with direct call to `PdmWorkflowService.Create(localFiles: localFiles, operationLock: operationLock, sessionContext: session, eventStream: eventStream)`; delete unused `using System.Reflection;` and `using System.Runtime.ExceptionServices;`.
  - **Verification:** `AdapterParityArchitectureTests` + `PdmAdapterHostBuilderTests`.

- [ ] **A2.3 — Propagate `AutomationException` cleanly out of `RunOperationAsync` (`#10-M6` + Reconciliation #3)**
  - **Repo:** `wyrmpdm-full`
  - **Files & Symbols:** `Src/Adapters/HackPDM.Adapters.AutomationBridge/PdmAutomationCommands.cs:90-122`
  - **Fix Design:** Add `catch (AutomationException ae) { error = ae.Message; throw; }` alongside `catch (PdmOperationInProgressException)` so Core `PdmResult` errors surface as `AutomationResult.Ok == false` with exact `AutomationErrorCodes` from `MapPdmError`, while `finally` still emits `operation.completed` with `completedWithoutErrors: false`.
  - **Verification:** `CoreAutomationCommandsTests.RunOperationAsync_PropagatesPdmErrorsAsAutomationFailure` across `pdm.get_latest`, `pdm.checkout`, `pdm.delete`, `pdm.permanent_delete`.

- [ ] **A2.4 — Fix `entries.directory_entry_ids` with `include_deleted: true` (`#10-M7`)**
  - **Repo:** `wyrmpdm-full`
  - **Files & Symbols:** `Src/Adapters/HackPDM.Adapters.AutomationBridge/PdmAutomationCommands.Vault.cs:257-275`
  - **Fix Design:** Always fetch active IDs via `GetDirectoryEntryIdsAsync`; when `includeDeleted == true`, also fetch deleted IDs via `PlanRestoreDeletedAsync(new PlanRestoreRequest(DirectoryId: dirId, Recursive: recursive), token)` and return the deduplicated, deterministically ordered union.
  - **Verification:** `CoreAutomationCommandsTests.DirectoryEntryIds_IncludeDeletedTrue_ReturnsUnionOfActiveAndDeleted`.

- [ ] **A2.5 — Fix `ui.act` post-settle re-describe & atomic `ui.wait_for` (`#10-M10`)**
  - **Repo:** `wyrmpdm-full`
  - **Files & Symbols:** `Src/Adapters/HackPDM.Adapters.AutomationBridge/UiAutomationCommands.cs:283-299,306-317`
  - **Fix Design:** In `ui.act`, after `Task.Delay(settle, token)` when `settle > 0`, re-run `UiInspector.Describe(fe, fe.XamlRoot?.Content)` on the UI thread (marking `"detached": true` if unloaded) before emitting `ui.acted` and returning. In `ui.wait_for`, capture `UiInspector.Describe(hits[0], ...)` atomically inside the `WaitUntilAsync` predicate to eliminate the TOCTOU race.
  - **Verification:** Unit tests in `AutomationBridge.Tests`.

- [ ] **A2.6 — Low-severity adapter cleanups (`#10-L13` through `#10-L16`)** *(Partially complete: `#10-L13a` and `#10-L16f` completed & verified; `#10-L13b`–`#10-L16g` pending)*
  - **`#10-L13a` Dead enum:** Delete unused `OperationJobStatus.Pending` (`Src/Adapters/HackPDM.Adapters.Common/OperationJobRegistry.cs:11-19`).
  - **`#10-L13b` Progress eviction cursor:** Store `(long Seq, PdmProgressEvent Event)` with monotonic `_nextSeq++` in `OperationJobRegistry.cs:87,131-145,204-230` so `StreamProgressAsync(afterIndex)` never shifts on ring-buffer eviction.
  - **`#10-L14a` Unobserved `NotifyProgressAsync`:** Observe/swallow expected cancellation/disconnect faults in `McpToolExecutor.cs:479`.
  - **`#10-L14b` MCP arg case-insensitivity:** Set `PropertyNameCaseInsensitive = true` in `McpJsonContext.cs:52-61`.
  - **`#10-L14c` `integer[]` `Int64` validation:** Check `element.TryGetInt32(out int intItem) && intItem > 0` in `McpToolExecutor.cs:372,395` (`InvalidInput` on overflow).
  - **`#10-L15a` MCP resource policy filtering:** Filter `ListResources`/`ListResourceTemplates` in `McpResourceHandler.cs:30-114` using `AdapterCallContextFactory.NarrowPolicy` + `McpToolCatalogAdapter.IsToolVisible`.
  - **`#10-L15b` Strict `?direction=` parsing:** Throw `McpProtocolException(..., InvalidParams)` on invalid `?direction=` values (`McpResourceHandler.cs:237-254`).
  - **`#10-L16a` `operations.cancel` / `toggle_pause` accuracy:** Return `false` (or throw `UiUnavailable`) when `IOperationReporter` is null or lacks `TogglePause` (`UiAutomationCommands.cs:454-480`).
  - **`#10-L16b` `search.entries` unknown `property_id`:** Validate against `GetSearchablePropertiesAsync` and throw `AutomationArgs.Invalid` when unknown (`PdmAutomationCommands.Vault.cs:713-754`).
  - **`#10-L16c` `files.open` / `open_folder` auth & containment:** Require `IsAuthenticated` when `entry_id` is supplied; enforce `PwaPaths.IsInside` (or `TempRootPath`) for local `path` (`PdmAutomationCommands.Vault.cs:279-311`).
  - **`#10-L16d` `AutomationAwareDialogService` task & window correlation:** Observe faults on abandoned `uiTask` and correlate dialog window by `dialogId`/caption instead of blindly closing newest `MessageBox` (`AutomationAwareDialogService.cs:110-123,231-249`).
  - **`#10-L16e` `events.poll`/`wait` `Int64` sequence:** Add `AutomationArgs.Long(string, long)` and parse `after` via `TryGetInt64` (`AutomationRegistry.cs:312,327`).
  - **`#10-L16f` `PdmAdapterHost.DisposeAsync` empty catch:** Log warning via `HackLogger.Warn("AdapterHost", ...)` (`PdmAdapterHostBuilder.cs:107-114`).
  - **`#10-L16g` MCP CLI unknown flags & password env:** Reject unknown flags with `ArgumentException` and support `WYRMPDM_ODOO_PASSWORD` env var (`McpServerLaunchOptions.cs:68,72-145`).

#### 6.3 Adapter Test Plan (`#10-I17`)

- [ ] **A3.1 — `Src/HackPDM.Adapters.Tests` additions**
  - `Api/WyrmPdmClientAndPolicyTests.cs`: `[Theory]` across all 9 `Execute*` ops under narrowed `RequirePlanConfirmationToken = true`; `PolicyGuardedReadClient` `DeniedOperations` & `Unauthenticated` tests.
  - `Common/OperationJobRegistryTests.cs`: Monotonic eviction cursor test (`> maxProgressHistory` events).
  - `Mcp/McpAdapterTests.cs`: Real mid-flight `CancellationTokenSource` cancellation test; full **32-tool** dispatch smoke test through `InMemoryMcpHarness`; 9-op plan-digest `[Theory]`; real Kestrel loopback `UseMcpHttpSecurity` integration test (`401`/`403`/`WWW-Authenticate`/`200`); launch-option & validation tests (`--http` missing token, non-loopback `--bind`, unknown CLI flag, PascalCase args, `int64` overflow, denied resource filtering, invalid `?direction=`).

- [ ] **A3.2 — `Src/Adapters/HackPDM.Adapters.AutomationBridge.Tests` additions** *(Partially complete: `GraphLoad_ParsesOdooTupleEdgesNodesRootsAndTruncation`, `ui.screenshot` policy tests, and `Order2AutomationBridgeTests.cs:158` explicit `Assert.True` are done; remaining tests await `A1.2`/`A1.6`/`A2.3`–`A2.6`)*
  - `CoreAutomationCommandsTests.cs`: `GraphLoad_ParsesOdooTupleEdgesNodesRootsAndTruncation`; `RunOperationAsync_PropagatesPdmErrorsAsAutomationFailure`; `DirectoryEntryIds_IncludeDeletedTrue_ReturnsUnionOfActiveAndDeleted`; `SearchEntries_UnknownPropertyId_ReturnsInvalidArguments`; `FilesOpen_RequiresLoginForEntryId_AndEnforcesVaultContainment`; `EventsPollAndWait_AcceptInt64Sequence`.
  - New `UiAutomationPolicyTests.cs`: `UiScreenshot_SavePath_EnforcesReadOnly_NoDestructive_AndPathContainment`; `UiAndVmDispatch_AllowDestructiveFalse_AndDenied_FailClosed`; `OperationsCancelAndTogglePause_ReturnFalseWhenReporterUnavailable`; `DialogService_Respond_CorrelatesByDialogId_AndObservesUiTaskFaults`.
  - `AutomationBridgeHardeningTests.cs`: `OversizedLine_EnforcesTrueUtf8MaxLineBytes_BeforeBuffering`; `PerConnectionConcurrencyCap_RejectsExcessConcurrentRequests`; `Handshake_RejectsDifferentLengthTokens_ConstantTime`.
  - `Order2AutomationBridgeTests.cs:158`: Replace silent `if (typeof(DependencyObject).IsInterface)` guard with explicit `Assert.True(typeof(DependencyObject).IsInterface)` on `net10.0-desktop`.

---

### Phase 7: CI, Release, E2E & Documentation Fixes (`wyrmpdm-full`)

- [x] **C2A — Replace retired `macos-13` runner & fix `osx-arm64` platform flag (`#13-H2`)** *(Completed across `wyrmpdm-full`, `deps/lite`, and `docs/RELEASING.md`)*
  - **Files:** `.github/workflows/desktop-release.yml:24-31,80-85`, `docs/RELEASING.md:87` *(Lite mirror in `W2.12`)*
  - **Fix Design:** Replace `macos-13` with `macos-15-intel` (or cross-publish `osx-x64` on `macos-14`); add matrix `platform` (`x64` for `linux-x64`/`osx-x64`, `ARM64` for `osx-arm64`) and pass `-p:Platform=${{ matrix.platform }}` at `:83`; update `docs/RELEASING.md:87`.
  - **Verification:** `workflow_dispatch` on `desktop-release.yml` verifying all 3 RIDs pass tests, publish, zero-adapter/asset audit, and upload `.tar.gz` + `.sha256`.

- [ ] **C2B — Pin `.github/odoo-image.env` to real immutable GHCR `ci` digest (`#13-H3`)** *(Partially complete: fail-closed placeholder digest guards landed in `odoo-integration.yml` and `tests/e2e/harness/config.py`; pinning real immutable `CI_IMAGE_REF` awaits `W0.5`)*
  - **Files:** `.github/odoo-image.env:1`, `.github/workflows/odoo-integration.yml:73-77`, `tests/e2e/harness/config.py:18,45-47` *(Lite mirror in `W2.12`)*
  - **Fix Design:** Set `ODOO_IMAGE_REF` to Phase 0 `CI_IMAGE_REF` (`ghcr.io/moonxbears/wyrmpdm-odoo:16.0-<ver>-ci@sha256:<64-hex-digest>`); replace the silent `-ci` fallback on all-zero placeholder digest with an explicit error (`exit 1` / `ValueError`), keeping `HACKPDM_E2E_ODOO_IMAGE` env override for local dev.
  - **Verification:** `docker manifest inspect "$ODOO_IMAGE_REF"` succeeds; `odoo-integration.yml` pulls by immutable digest and runs `seed_smoke_data.py`.

- [x] **C3A — Replace obsolete `HACKPDM_CREDENTIAL_STORE=file` with `memory` (`#13-M4` + Reconciliation #6)** *(Completed across `wyrmpdm-full`, `deps/lite`, `tests/e2e/`, and `docs/AUTOMATION.md`)*
  - **Files:** `.github/workflows/odoo-integration.yml:143`, `tests/e2e/README.md:96,137` *(Lite mirror in `W2.12`)*
  - **Fix Design:** Change `HACKPDM_CREDENTIAL_STORE` from `file` to `memory` (matching `CrossPlatformCredentialManager.cs:23` and `tests/e2e/harness/client_driver.py:685`).
  - **Verification:** Zero matches for `HACKPDM_CREDENTIAL_STORE.*file` across `.github/workflows/*.yml` and `tests/e2e/README.md`.

- [x] **C3B — Fail-closed `self_check.docker_hygiene` & document Linux-only client E2E (`#13-M5`)** *(Completed in `wyrmpdm-full` and `deps/odoo` mirror)*
  - **Files:** `tests/e2e/run_e2e.py:96-114,357-366`, `tests/e2e/README.md:14-19`
  - **Fix Design:**
    1. In `_docker_lines` (`run_e2e.py:96-98`), check `proc.returncode != 0` and raise `RuntimeError(...)` so `self_check.docker_hygiene` fails closed when Docker daemon is unreachable instead of returning a false-positive `PASSED`.
    2. In `_run_uds_protocol_self_check` (`run_e2e.py:108-114`), fail with a clear `RuntimeError` when `not hasattr(socket, "AF_UNIX")` (Windows host) and use `tempfile.gettempdir()` instead of hardcoded `/tmp` on POSIX.
    3. Update `tests/e2e/README.md:14-19` to clearly state that the client E2E harness requires **Linux (or WSL2 with Xvfb/X11)** (`AF_UNIX`, `xvfb-run`/`DISPLAY`, `wmctrl`, `xprop`, POSIX process groups). *(Windows Named Pipe UI E2E is intentionally deferred — Windows Named Pipe security/protocol is covered by the 110-test `AutomationBridge.Tests` suite, while CI E2E runs on `ubuntu-latest`.)*
  - **Verification:** With Docker stopped, `python tests/e2e/run_e2e.py --suite self-check` reports `self_check.docker_hygiene` as `FAILED`; on Linux/WSL2 with Docker + Xvfb, all 6 `self-check` steps pass.

- [ ] **C3C — Docs, `PRI257` warning, & `BannedSymbols` link consistency (`#13-L7`, `#13-L8`)** *(Partially complete: items 1, 2 [0 warnings verified], and 4 are done; item 3 removing dead `$(LiteRepoRoot)\BannedSymbols.txt` fallback in `HackPDM.Full.csproj:115-116` remains pending)*
  - **Files:**
    1. `README.md:86`: Change `` `deps/odoo/` — Read-only reference submodule `` -> `` `deps/odoo/` — Optional local gitignored checkout of `moonxbears/wyrmpdm-odoo` (not a git submodule) `` (matches `.gitmodules`, `.gitignore:418`, `AGENTS.md` §1). *(Done)*
    2. `Src/HackPDM.Full/HackPDM.Full.csproj:13-34`: Add `<DefaultLanguage>en-US</DefaultLanguage>` to eliminate `PRI257` warning on solution-level Windows Release build (`Package.appxmanifest:29` `<Resource Language="x-generate"/>`). *(Done)*
    3. `Src/HackPDM.Full/HackPDM.Full.csproj:115-116`: Standardize `<AdditionalFiles Include="..\..\BannedSymbols.Full.txt" Link="BannedSymbols.Full.txt" />` (removing dead fallback to `$(LiteRepoRoot)\BannedSymbols.txt`). *(Pending)*
    4. `tests/e2e/client/test_scenarios_tier4.py:1`: Replace stale `(TEST_INFRA.md § 3.4)` docstring with `(tests/e2e/README.md)`. *(Done)*
  - **Verification:** `dotnet build HackPDM.Full.sln -c Release` finishes with **0 Warning(s), 0 Error(s)**.

---

## 8. Phase 8 — Cross-Repo Verification Gate Matrix

Every stage must pass 100% green before advancing to the next stage:

| Stage | Repo | Exact Commands | Required Pass Criteria |
|---|---|---|---|
| **Stage 1: Server** | `wyrmpdm-odoo` | `python3 -m compileall -q addons/hackpdm deploy tests`<br>`python3 -m unittest discover -s tests -p "test_*.py" -v`<br>Docker CI (`ci.yml`): Odoo `--test-enable --test-tags /hackpdm` + `python3 tests/e2e/run_e2e.py --suite security`<br>`publish-image.yml` (`16.0-<ver>`) | 0 syntax errors, all unit & Odoo `TestSafeguards`/`TestServerFunctions` tests pass, 63/63+ security E2E pass, `CI_IMAGE_REF` immutable `@sha256:...` digest published to GHCR. |
| **Stage 2: Kernel & Lite** | `wyrmpdm-lite` (`wyrmpdm-lite` branch) | `dotnet build HackPDM.Lite.sln -c Release`<br>`dotnet test Src/HackPDM.Tests/HackPDM.Tests.csproj -c Release --no-build --filter "FullyQualifiedName!~Integration"`<br>`dotnet build Src/HackPDM.Lite/HackPDM.Lite.csproj -f net10.0-desktop -c Release`<br>Windows: `dotnet build Src/HackPDM.Lite/HackPDM.Lite.csproj -f net10.0-windows10.0.26100.0 -p:Platform=x64 -c Release`<br>Publish allowlist audit (`ci.yml` / `desktop-release.yml`) + push to `origin/wyrmpdm-lite` | 0 errors, 0 warnings, all Lite unit & `KernelArchitectureTests` pass, strict `HackPDM.(Lite\|Core\|Presentation)` allowlist, 0 server DLLs, 0 fonts, 86 Icons, 9 StatusIcons; `ci.yml` & `odoo-integration.yml` green. |
| **Stage 3: Submodule Bump** | `wyrmpdm-full` | `git -C deps/lite fetch origin wyrmpdm-lite --tags && git -C deps/lite checkout <stage2-sha-or-tag>`<br>`git -C deps/lite status --porcelain`<br>`git -C deps/lite merge-base --is-ancestor "$(git -C deps/lite rev-parse HEAD)" origin/wyrmpdm-lite`<br>`diff -u deps/lite/global.json global.json` | Empty porcelain status, exit `0` ancestor check, byte-identical `global.json`. |
| **Stage 4: Full & Adapters Build/Test** | `wyrmpdm-full` | `dotnet build HackPDM.Full.sln -c Release`<br>`dotnet test Src/HackPDM.Full.Tests/HackPDM.Full.Tests.csproj -c Release --no-build`<br>`dotnet build HackPDM.Adapters.sln -c Release`<br>`dotnet test Src/HackPDM.Adapters.Tests/HackPDM.Adapters.Tests.csproj -c Release --no-build`<br>`dotnet test Src/Adapters/HackPDM.Adapters.AutomationBridge.Tests/HackPDM.Adapters.AutomationBridge.Tests.csproj -c Release -f net10.0-desktop --no-build`<br>`dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-desktop -c Release`<br>`dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-windows10.0.26100.0 -p:Platform=x64 -c Release`<br>`dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-desktop -c Debug -p:EnableAutomationAdapter=true`<br>`dotnet build Src/HackPDM.Full/HackPDM.Full.csproj -f net10.0-desktop -c Debug -p:EnableSmokeTests=true` | 0 errors, **0 warnings** (after `PRI257` fix), 0 failed / 0 skipped across all Full, Adapter, and AutomationBridge suites (including upgraded `FullParityArchitectureTests` auditing `HackPDM.Full.dll`). |
| **Stage 5: Zero-Adapter Publish & Asset Audit** | `wyrmpdm-full` | `dotnet publish Src/HackPDM.Full/HackPDM.Full.csproj -c Release -f net10.0-desktop -p:Platform=x64 -r linux-x64 --self-contained true -o publish/HackPDM`<br>+ `windows-release.yml` (`win-x64`) & `desktop-release.yml` (`linux-x64`, `osx-arm64`, `osx-x64`) | `0` `HackPDM.Adapters.*`, `0` server-framework DLLs (`Microsoft.AspNetCore.*`, `Grpc.*`, `HotChocolate.*`, `ModelContextProtocol*`), `16` `*.ttf` (`20` files in `Assets/Fonts`), `224` `Icons/*.svg` (`86` Kernel + `138` Full, 0 overlap), `9` `StatusIcons/*.svg`, `0` Direct2D hazards. |
| **Stage 6: Live Odoo Smoke & Client E2E** | `wyrmpdm-full` (Linux/WSL2 or `odoo-integration.yml`) | `python3 tests/e2e/run_e2e.py --suite self-check`<br>In-process `SMOKE_TESTS` under Xvfb (`HACKPDM_CREDENTIAL_STORE=memory`)<br>`xvfb-run -a -s "-screen 0 1600x1000x24" python3 tests/e2e/run_e2e.py --suite client --tier all` | 6/6 `self-check` pass, `smoke-report.json` exit `0`, **88/88** client E2E tests pass, 0 failures/errors, 0 stray `e2e_*` containers/networks. |
| **Stage 7: Lockstep Release** *(when cutting `vX.Y.Z`)* | `wyrmpdm-lite` -> `wyrmpdm-full` -> Odoo | Tag `vX.Y.Z` on `wyrmpdm-lite` -> bump `deps/lite` to exact `vX.Y.Z` commit -> tag `vX.Y.Z` on `wyrmpdm-full` -> `windows-release.yml` + `desktop-release.yml` + `rollout-odoo` (`publish_client_release.py`) | Lockstep tag parity check passes, all 4 platform packages + `.sha256` published, Odoo `hp.settings.client_releases_json` updated cleanly. |

---

## 9. Audit Coverage Traceability Index (Zero Dropped Findings)

| Audit Source | Findings Covered | Mapped Plan Items |
|---|---|---|
| **`full-app` (`#7`)** | M1–M5, L1–L8 | `F1.1` (`M1`), `F1.2` (`M2`), `F2.1` (`M3`), `W2.12`+`F1.3` (`M4`), `F2.2` (`M5`), `F3.3` (`L1`), `F3.4` (`L2`), `W3.5`+`F3.1` (`L3`), `F1.4` (`L4`), `F2.3` (`L5`), `F3.5` (`L6`), `F3.2` (`L7`), `F3.6` (`L8`) |
| **`legacy-parity` (`#9`)** | H1, M1–M4, L1–L4 | `W0.1`+`W3.1` (`H1`), `W0.3`+`W3.2` (`M1`), `W3.3` (`M2`), `W3.4` (`M3`), `W3.5`+`F3.1` (`M4`), `W3.6` (`L1`), `W3.7` (`L2`), `W3.8` (`L3`), `W3.9`+opt `W0.4` (`L4`) |
| **`adapters` (`#10`)** | H1–H5, M6–M11, L12–L16, I17 | `A1.1` (`H1`), `A1.2` (`H2`), `W2.4`+`A1.3` (`H3`), `A2.1` (`H4`), `W2.5`+`A2.2` (`H5`), `A2.3` (`M6`), `A2.4` (`M7`), `A1.4` (`M8`), `A1.5` (`M9`), `A2.5` (`M10`), `A1.6` (`M11`), `A1.7` (`L12`), `A2.6` (`L13`–`L16`), `A3.1`–`A3.2` (`I17`) |
| **`core-lite` (`#12`)** | H1–H5, M6–M14, L15–L18 | `W2.1` (`H1`), `W2.2` (`H2`, `M11`), `W2.3` (`H3`), `W2.4` (`H4`, `L15`), `W1.1`+`S4.1` (`H5`), `W2.6` (`M6`), `W2.7` (`M7`), `W2.8` (`M8`), `W2.9` (`M9`), `W2.10` (`M10`), `W2.11` (`M12`), `W2.12` (`M13`, `L16`–`L18`), `W1.1` (`M14`), plus bonus `W0.2` (`hp.directory.restore`) |
| **`build-e2e` (`#13`)** | H1–H3, M4–M6, L7–L8 | `W1.1`+`S4.1` (`H1`), `W2.12`+`C2A` (`H2`), `W0.5`+`W2.12`+`C2B` (`H3`), `W2.12`+`C3A` (`M4`), `C3B` (`M5`), `F2.1` (`M6`), `C3C` (`L7`, `L8`) |
