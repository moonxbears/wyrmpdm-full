# Legacy Parity & Multi-Repo Restructuring Plan

Consolidated restructuring roadmap derived from the code-level comparison and implementation audit of **Legacy HackPDM** and **WyrmPDM**, adapted for the split multi-repository architecture and active Phase 5 adapter work.

---

## 1. Multi-Repo Topology & Phase 5 Sequencing

### Active Sibling Repositories

| Repository | Tag / State | Role & Primary Scope |
|---|---|---|
| **`wyrmpdm-odoo`** | `16.0-1.2.0` | Odoo 16 `hackpdm` addon (`addons/hackpdm/`), PostgreSQL/filestore models, RBAC/guards, production deploy & backup scripts (`deploy/`), security E2E (`tests/e2e/`). |
| **`wyrmpdm-lite`** | `v1.2.0` | Sealed kernel (`Src/HackPDM.Core/`, `Src/HackPDM.Presentation/`, `Src/HackPDM.UI.Kernel/`), Lite desktop head (`Src/HackPDM.Lite/`), core/architecture/integration tests (`Src/HackPDM.Tests/`). Consumed by `wyrmpdm-full` via read-only `deps/lite` submodule. |
| **`wyrmpdm-full`** | `v1.2.0` | Full desktop edition (`Src/HackPDM.Full/`, `HackPDM.Full.Graph/`, `HackPDM.Full.Theming/`, `HackPDM.Full.Presentation/`), `HackPDM.Adapters.sln` (`Src/Adapters/Common`, `Api`/`WyrmPdmClient`, `AutomationBridge`, `GraphQl`, `Grpc`, `Mcp`, `Rest`), `Src/HackPDM.Adapters.Tests/` (`AdapterParityArchitectureTests`), client E2E (`tests/e2e/`). |

### Key Adjustments for the 3-Repo Split & Phase 5
1. **Per-Edition Release Metadata (`P0-4` Adjustment):** Keep per-edition `HackPdmGitHubRepo` values (`moonxbears/wyrmpdm-full` in `wyrmpdm-full/Src/HackPDM.Full/HackPDM.Full.csproj` and `moonxbears/wyrmpdm-lite` in `wyrmpdm-lite/Src/HackPDM.Lite/HackPDM.Lite.csproj`) rather than collapsing them to a single monorepo slug. Focus `P0-4` on fixing any remaining pre-split `Src/HackPDM/` references in workflows/installers and aligning `wyrmpdm-odoo/deploy/publish_client_release.py` and release docs per edition.
2. **Core Contract Fixes Before Locking `WyrmPdmClient`:** Because Phase 5 (`Src/Adapters/HackPDM.Adapters.Common/`, `HackPDM.Adapters.Api/` / `WyrmPdmClient`, `HackPDM.Adapters.Tests/` / `AdapterParityArchitectureTests`, plus `GraphQl`/`Grpc`/`Mcp`/`Rest`) wraps `IPdmWorkflowService`, land **`P0-3`**, **`P0-7`**, **`P0-8`**, and **`P1-4`'s `search.entries` fix** in `wyrmpdm-lite` (`HackPDM.Core`) *before* freezing `WyrmPdmClient` and parity architecture assertions—otherwise the adapter API and parity tests bake in unverified `ExpectedPlanDigest`s, ignored DTO parameters, and masked `0`-failure counts.
3. **Repo Hygiene (`P1-16`):** Keep deleted pre-split directories (`Src/HackPDM.*` `.csproj.user` stubs, `tools/WyrmpdmSync*` leftovers) out of the split repos and reconcile stale docs in each repo independently.

---

## 2. Repo Ownership & Execution Sequence

| Order | Target Repo | Roadmap Items |
|---|---|---|
| **Order 1 (Parallel)** | **`wyrmpdm-odoo`** (`16.0-1.2.0`) | `P0-1` (`hp.directory.restore` RPC + ACLs), `P0-6` (`_search_latest_release`, `_link_or_copy` `FileExistsError` race, `read_contents` `FileNotFoundError`), `P1-3` (`restrict_properties=false` `prop_name`), `P1-4` (`_search_latest_version` indexing), `P1-5` (release immutability + `ondelete="restrict"`), `P1-7` (server `type_regex`), `P1-13` (`hp.pdm.commit` `FOR UPDATE`), `P1-15` (`_check_recursion`, deleted-parent dep check, `hp.admin.only`), `P2-10` (backup quiesce + compose hardening). |
| **Order 1 (Parallel)** | **`wyrmpdm-lite`** (`v1.2.0`) | `P0-1` (`RestoreSelectedCommand`, `QueryTree` `ShowInactive`), `P0-2` (dependency-aware CAD open to temp), `P0-3` (all 9 `ExpectedPlanDigest` checks + DTO options), `P0-4` (Lite CI/installer path verification), `P0-7` (`OpDownloadResume` + `strictLatest` error handling), `P0-8` (structured outcome counts + `ReleaseCheckoutsAsync` fallback), `P1-1` (`OdooDefaults.RefreshLookupsAsync`), `P1-2` (`SwReferenceResolver` Tier-4 guard), `P1-3` (`double?` `number_value`), `P1-4` (search operators + `LocalOnly` filters), `P1-5` (`RelDate`), `P1-6` (`ProfileStore.Apply` + fail-closed session-only keyring fallback + `BuildUrl`), `P1-7` (`If` status + admin `restrict_types` + `type_regex`), `P1-8` (unified temp path + safe move), `P1-9` (`WindowHelper` typography timing), `P1-10` (Skia grouped columns), `P1-11` (monotonic status pill counts), `P1-12` (`CodePagesEncodingProvider`), `P1-13` (atomic dir staging + `Comment`), plus `P2-1`–`P2-8` & `P2-10` client items. |
| **Order 2 (After `deps/lite` Bump)** | **`wyrmpdm-full`** (`v1.2.0`) | Bump `deps/lite` submodule, then land: `P0-4` (Full CI/`installer/HackPDM.iss` paths, keeping `moonxbears/wyrmpdm-full`), ~~`P0-5`~~ *(done in `b0b8beb`, `d76b451`; docs in `P1-16`)*, `P1-1` (`OdooFileTypeManagerViewModel` `RegEx` preservation), ~~`P1-4` (`search.entries`)~~ *(done in `b0b8beb`)*, `P1-16` (Full & Adapter docs), plus `P2-5` (Graph limits), `P2-6` (Full theming/tabs), and `P2-9` (`AutomationOptions` / `UiInspector`). |

---

## 3. Approved "Needs Restructuring" Workstreams

Completing **P0 + P1** plus the **3 pulled-in P2 parity items** brings all 11 `"Needs Restructuring"` areas to parity with or substantially better than Legacy HackPDM.

### P0 — High-Impact Bugs, Data/Workflow Safety & Broken Expectations (8 Items)

- [x] **P0-1: Single-File Restore, Reachable Deleted Directories & `hp.directory` Cascade Symmetry** *(Repos: `wyrmpdm-lite`, `wyrmpdm-odoo`)*
  - **Scope:** `ActionRules.cs`, `HackFileManagerViewModel.Commands.cs`, `HackFileManagerView.xaml`, `QueryTree.cs`, `OpDelete.cs`, `addons/hackpdm/models/hp_directory.py`, `addons/hackpdm/security/ir.model.access.csv`.
  - **Root Cause:** `EntryContextFlyout` has no single-file Restore (`RestoreSelectedCommand` absent); `QueryTree.LoadAsync` hardcodes `getSubdirectoriesAsync(false)` ignoring `ShowInactive` (leaving deleted folders invisible or `DirectoryId == 0`); `hp_directory.write` cascades `deleted=True` downward without restoring subdirectories on `deleted=False`; `group_pdm_user` lacks write ACL on `hp.directory`.
  - **Design:** Add `CanRestoreSelected` + `RestoreSelectedCommand` + `"Restore"` flyout item for `Dt` rows; pass `ShowInactive` into `QueryTree.LoadAsync` and trigger `FileManagerRefresh.All` on toggle; add `hp.directory.restore(recursive=True)` RPC on Odoo validating non-deleted ancestors and cascading `deleted=False` safely.

- [x] **P0-2: Dependency-Aware CAD Open (`Ro`/`Nv`/`LatestRemote` & `OpenHistoryFromTempAsync`)** *(Repo: `wyrmpdm-lite`)*
  - **Scope:** `EntryFileService.cs` (`OpenEntriesAsync`, `OpenLatestRemoteAsync`, `DownloadVersionAsync`, `TempDirectoryFor`), `OdooDependencyQueries.cs`, `HackFileManagerViewModel.Commands.cs` (`RunHistoryActionAsync`).
  - **Root Cause:** Remote/temp CAD opens download only the single root file flat into `TemporaryPath` without resolving child components or preserving relative vault subfolders, breaking SolidWorks assembly/drawing references.
  - **Design:** When opening SolidWorks documents (`.sldprt`/`.sldasm`/`.slddrw`), resolve transitive dependencies via `OdooDependencyQueries` (or `PlanVersionDownloadAsync`), download all dependency versions into a shared versioned temp root preserving vault relative subpaths (`TempDirectoryFor`), and launch `ShellLauncher.OpenFile` on the root file.

- [x] **P0-3: Enforce `ExpectedPlanDigest` Across All 9 `Execute*` Methods & Wire Ignored DTO Options** *(Repos: `wyrmpdm-lite` first, then `wyrmpdm-full` `WyrmPdmClient`)*
  - **Scope:** `PdmDtos.cs`, `PdmWorkflowService.cs`, `OpDownload.cs`, `OpCommit.cs`, `CheckoutDecisionFlow.cs`, `Src/Adapters/HackPDM.Adapters.Api/` (`WyrmPdmClient.cs`, `PolicyGuardedWorkflowService.cs`).
  - **Root Cause:** Only `ExecuteGetLatestAsync` and `ExecutePermanentDeleteAsync` validate `ExpectedPlanDigest`; the remaining 7 mutating `Execute*` commands ignore it. `ExecuteGetLatestCommand.OverwriteLocalModified`, `ExecuteCommitCommand.DirectoryId`/`Recursive`/`Comment`, and `ExecuteDownloadVersionsCommand.ConflictResolution` (`WorkingFolder` mode) are also silently ignored.
  - **Design:** Centralize `ExpectedPlanDigest` verification in a shared `VerifyPlanDigestAsync` helper across all 9 `Execute*` methods; wire `OverwriteLocalModified` (with explicit confirmation), `DirectoryId`/`Recursive`/`Comment`, and `WorkingFolder` `ConflictResolution` end-to-end (or reject unsupported combinations explicitly with `PdmErrorCode.InvalidInput`) before locking `WyrmPdmClient` contracts.

- [x] **P0-4: Fix CI/CD Workflows & Installer Paths While Preserving Per-Edition Repos** *(Repos: `wyrmpdm-full`, `wyrmpdm-lite`, `wyrmpdm-odoo`)*
  - **Scope:** `.github/workflows/` (`windows-release.yml`, `desktop-release.yml`, `odoo-integration.yml`, `rollout-update.yml`), `installer/HackPDM.iss`, `Src/HackPDM.Full/HackPDM.Full.csproj`, `Src/HackPDM.Lite/HackPDM.Lite.csproj`, `ClientUpdate.cs`, `wyrmpdm-odoo/deploy/publish_client_release.py`.
  - **Root Cause:** Legacy monorepo paths (`Src/HackPDM/HackPDM.csproj`, `..\Src\HackPDM\Assets\hackpdm-icon.ico`) in workflows/installers break builds/packaging; `ClientUpdate` falls back to `"lite"` when assembly edition metadata is absent.
  - **Design:** Keep per-edition `HackPdmGitHubRepo` (`moonxbears/wyrmpdm-full` and `moonxbears/wyrmpdm-lite`); verify and update all workflow/installer paths per repo; align `publish_client_release.py` and release docs per edition; add `ClientUpdateTests.cs` coverage for `HackPdmEdition` assembly attributes.

- [x] **P0-5: Reconcile `AutomationBridge` `odoo.*` E2E Parity & `settings.set` Policy** *(Repo: `wyrmpdm-full` — Completed in `b0b8beb`, `d76b451`)*
  - **Scope:** `Src/Adapters/HackPDM.Adapters.AutomationBridge/` (`PdmAutomationCommands.cs`, `PdmAutomationCommands.Vault.cs`, `AutomationRegistry.cs`), `Src/Adapters/HackPDM.Adapters.Common/` (`PdmPolicyCommandGuard.cs`, `CompositeOperationCatalog.cs`), `tests/e2e/`.
  - **Root Cause:** Removal of all 12 `odoo.*` commands left 20 categories instead of documented 21 (87 commands) and broke `test_automation_bridge.py` / `test_scenarios_tier4.py`; `settings.set` uses `AutomationHints.Idempotent` without `Destructive` (check `DestructiveFlagPolicyParityRegressionTests.cs` alignment).
  - **Design:** Decide whether to restore safe read-only `odoo.models`/`odoo.search_read` commands or update `tests/e2e/` and automation docs to match the 20-category surface (`dirs.*`, `entries.*`, `pdm.*`, `session.lookups`); enforce `Destructive` or a safe key allowlist on `settings.set` consistently across `AutomationBridge` and `PdmPolicyCommandGuard`.
  - **Status:** Marked `settings.set` with `AutomationHints.Destructive`, gated `pdm.undo_checkout` (`revert_local_changes: true`) on `AllowDestructive`, added adapter regression tests (`b0b8beb`), restored KitBot E2E fixtures, and updated retired `odoo.*` E2E tests to the 20-category surface (`d76b451`). Automation documentation reconciliation remains tracked under `P1-16`.

- [x] **P0-6: Fix Missing `hp_entry._search_latest_release` & Concurrent `_link_or_copy` Filestore Race** *(Repo: `wyrmpdm-odoo`)*
  - **Scope:** `addons/hackpdm/models/hp_entry.py`, `hp_upload.py`, `hp_version.py`.
  - **Root Cause:** `hp.entry.latest_release_id` specifies `search="_search_latest_release"` which is undefined (`AttributeError`); `hp_upload._link_or_copy` catches `OSError` including `FileExistsError` and falls back to `shutil.copyfile`, overwriting a live content-addressed filestore file in place during concurrent identical-SHA-1 commits; `hp_version.read_contents` leaks raw `FileNotFoundError`.
  - **Design:** Implement `_search_latest_release` (or remove `search=` if unsupported) on `hp.entry`; catch `FileExistsError` explicitly in `_link_or_copy` to verify/treat as already deduplicated (using atomic temp+rename only if copying); catch `FileNotFoundError` in `read_contents` to raise a clean `UserError`.

- [x] **P0-7: Fix Uncaught `strictLatest` Conflict-Check RPC Error & `OpDownloadResume` Bugs** *(Repo: `wyrmpdm-lite`)*
  - **Scope:** `VersionFileService.cs`, `OpDownload.cs`, `PdmWorkflowService.cs` (`ExecuteResumeDownloadAsync`, `ResumeDownloadAsync`), `HackFileManagerViewModel.Commands.cs`.
  - **Root Cause:** `FilterVersionsForDownloadAsync` skips `catch` when `strictLatest == true` while `OpDownload.RunLatestAsync` calls it outside `try`; `ExecuteResumeDownloadAsync` routes `DownloadResumeKind.DownloadVersions` to `RunLatestAsync`; `RunLatestAsync` ignores `PendingEntryIds`; `DownloadAllAsync` puts intentionally skipped `LocalModified` IDs into `failed` (corrupting `download-resume.json`); resuming `GetLatest` pulls stale `RemainingVersionIds`.
  - **Design:** Handle RPC errors gracefully inside `RunLatestAsync`/`FilterVersionsForDownloadAsync`; unify `ExecuteResumeDownloadAsync`/`ResumeDownloadAsync` dispatch by `OperationKind`; honor `PendingEntryIds` on resume; re-resolve `latest_version_id` on `GetLatest` resume; separate `Skipped` (`LocalModified`) from `Failed` in `DownloadAllAsync` and `DownloadCheckpointTracker.SaveFailedOnly`.

- [x] **P0-8: Return Real Per-Item Failure Counts & Add `ReleaseCheckoutsAsync` Fallback** *(Repo: `wyrmpdm-lite`)*
  - **Scope:** `PdmWorkflowService.cs`, `OpCheckout.cs`, `VersionFileService.cs` (`ReleaseCheckoutsAsync`, `HandlePostUnCheckoutLocalFileAsync`).
  - **Root Cause:** Six `Execute*` methods mask failures with hardcoded `0`s or ignored `bool` returns; `ReleaseCheckoutsAsync` lacks per-entry fallback on 500-item batches and releases the server checkout before reverting local files (over-reporting `RevertedFileCount = ReleasedCount` when download fails).
  - **Design:** Return structured per-item outcome counts and `PdmItemError` lists from `OpCheckout`, `OpDownload`, `OpCommit`, `OpDelete`, and `VersionFileService`; add per-entry fallback to `ReleaseCheckoutsAsync`; track reverted files accurately (revert before releasing or surface partial state explicitly).

---

### P1 — Contract Consistency, Parity & Architecture Alignment (16 Items)

- [x] **P1-1: `OdooLookupCache` Live Refresh & Preserve `RegEx` in `FileTypeManager`** *(Repos: `wyrmpdm-lite`, `wyrmpdm-full`)*
  - Add `OdooDefaults.RefreshLookupsAsync(CancellationToken)` to atomically swap `OdooDefaults.Instance.Lookups` (including `hp.settings`), invoke it from `PdmReadClient.GetLookupTablesAsync(ForceReload: true)` and `F5` refresh, and preserve `TypeRegex` on `FileTypeDto` / `OdooFileTypeRules.BuildRows` in `wyrmpdm-full/Src/HackPDM.Full/Settings/OdooFileTypeManagerViewModel.cs`.
- [x] **P1-2: Guard `SwReferenceResolver` Tier-4 Cross-Folder Matching & Stale `_byName`** *(Repo: `wyrmpdm-lite`)*
  - Tag references with `ResolutionTier` and require `SharedParentFolders >= 1` (or explicit confirmation / `AmbiguousReference` failure) before persisting a Tier-4 match in `OpCommitStaging`; invalidate `_byName` between operations or after local file writes.
- [x] **P1-3: Fix `restrict_properties = false` Stripped `prop_name` & `HpVersionProperty` Precision** *(Repos: `wyrmpdm-odoo`, `wyrmpdm-lite`)*
  - Auto-find-or-create `hp.property` inside `hp_pdm_commit` when `restrict_properties` is `False` (instead of `_own_fields_only` dropping `prop_name`), validate value vs. `hp.property.prop_type`, and upgrade `HpVersionProperty.number_value` from `float?` to `double?`.
- [x] **P1-4: Fix Search Operators, `search.entries`, `LocalOnly` Filters & `_search_latest_version`** *(Repos: `wyrmpdm-lite`, `wyrmpdm-full`, `wyrmpdm-odoo`)*
  - Filter `SearchOdooViewModel` operators per field type (drop `ChildOf`/`ParentOf`, split lists for `In`/`NotIn`, fix `Unset` duplicate `"="` / empty handling); ~~fix `search.entries` in `PdmAutomationCommands.Vault.cs` to use `OperatorNames.ToOdoo(singleProp.Comparer)`~~ *(done in `b0b8beb`)*; apply `EntryStatusResolver.IsFilteredName` (`~` rules), `deleted=false`, and `PdmOperationLock` in `LocalOnly`; replace unbounded `limit: null` + full `hp_version` scan in `_search_latest_version` with a stored/indexed `latest_version_id` or `JOIN` subquery.
- [x] **P1-5: Release Immutability Protections & Client `RelDate` / Review UI** *(Repos: `wyrmpdm-odoo`, `wyrmpdm-lite`)*
  - Block `permanent_delete`, `hp.version.unlink`, `preview_image` edits, and non-admin soft-delete/rename/move on released versions/entries; switch `hp_release.release_version_id` to `ondelete="restrict"`; populate `HistoryRow.RelDate` in `QueryEntryDetails.cs`. *(Implemented scope: `HistoryRow.RelDate` populated; release/review management remains in Odoo Web.)*
- [x] **P1-6: Fix `ProfileStore.Apply` Credential Bleed, Fail-Closed Keyring Fallback & `BuildUrl`** *(Repo: `wyrmpdm-lite`)*
  - Clear `OdooPass` in `ProfileStore.Apply` when JSON omits `Password` and validate `PWAPathAbsolute` via `HackSettingsRules`; remove static-key `credentials.dat` fallback in `CrossPlatformCredentialManager` and fail closed to in-memory session-only passwords with a visible UI warning when the OS keyring is locked/unavailable (`#9: Option A`); apply `port` and `useHttps` in `OdooEndpoint.BuildUrl` even when `://` is present.
- [x] **P1-7: Align `If` Status, Admin `restrict_types` Bypass & Multi-Part `type_regex`** *(Repos: `wyrmpdm-lite`, `wyrmpdm-odoo`)*
  - Emit `FileStatus.If` whenever `ignored` is true in `EntryStatusResolver.ResolveLocal`; honor server admin bypass of `restrict_types` in `OpCommit` / `OpCommitStaging`; evaluate `hp_type.type_regex` on both client (`ExtToType`) and server (`hp_entry._check_restricted_type`) so multi-part extensions (e.g., `.prt.25`) work consistently.
- [x] **P1-8: Unify Historical Version Temp Paths & Safe Temp-to-Vault Move** *(Repo: `wyrmpdm-lite`)*
  - Standardize temporary version downloads across `PdmWorkflowService` and `EntryFileService` onto `{TemporaryPath}/versions/{versionId}/{relativeVaultSubpath}/{name}`; change `EntryFileService.ExecuteMoveAsync` to copy + conflict-check (`HasConflictingLocalCopy`) instead of destructive `File.Move(..., overwrite: true)`. *(Implemented scope: unified temp path + safe temp-to-vault move; `"Export Copy To..."` omitted.)*
- [x] **P1-9: Fix `FullTypographyService.Attach` Empty-Frame Race (`TryCreateWindowAndPageAsync`)** *(Repo: `wyrmpdm-lite`)*
  - Run `ApplyToElement(page)` immediately after `frame.Content = page` in `WindowHelper.TryCreateWindowAndPageAsync` (or hook `Frame.Navigated`) so secondary windows like `OdooFileTypeManagerView` receive initial typography scaling.
- [x] **P1-10: Sync Skia Grouped List Headers, Order & Widths (`GroupedSortHeaderGrid`)** *(Repo: `wyrmpdm-lite`)*
  - Drive `GroupedSortHeaderGrid` headers, `col.Order`, and `GroupedEntryColumnWidths` dynamically from `ColumnsSettings.Columns` inside `ApplyColumnSettings` so Skia grouped views match Windows `TableView.GroupDescriptions` and flat `OdooEntryList`.
- [x] **P1-11: Track Monotonic Cumulative Counters in `StatusDialogView`** *(Repo: `wyrmpdm-lite`)*
  - Track cumulative severity counters in `TransferProgressModel` / `StatusDialogViewModel` (showing `displayed of total` in `ShowHoverPopup`) instead of deriving totals from `ObservableRingBuffer.Count` capped at `HistoryLength`.
- [x] **P1-12: Register `CodePagesEncodingProvider.Instance` & Normalize OLE Dates** *(Repo: `wyrmpdm-lite`)*
  - Register `CodePagesEncodingProvider.Instance` once so codepage `1252` does not fall back to `Latin1`; normalize `FromOADate`/`FromFileTimeUtc` `DateTimeKind` and log dropped invalid dates.
- [x] **P1-13: Stage `hp.directory` Creations Atomically & Wire `Comment` / `FOR UPDATE`** *(Repos: `wyrmpdm-lite`, `wyrmpdm-odoo`)*
  - Stage new `hp.directory` rows in `hp.record.staged` instead of eager `PreResolveDirectoriesAsync` RPCs; lock `hp.pdm.commit` with `FOR UPDATE` at start of `start_commit`; forward `ExecuteCommitCommand.Comment` to `HpPDMCommit.name`.
- [x] **P1-14: Close Out the 12 Mixed-Tradeoff Decisions** *(Decisions locked — see Section 4 Worksheet; implementation tracked across Order 1 & Order 2 repos)*
- [x] **P1-15: `hp.directory` Cycle Constraint, `hp_pdm_commit` Deleted-Parent Guard & `hp.admin.only` Parity** *(Repo: `wyrmpdm-odoo`)*
  - Add `@api.constrains("parent_id")` `_check_recursion()` and `seen` cycle guard on `hp.directory`; add `_has_deleted_directory()` in `hp_pdm_commit._resolve_dependency_entry`; validate `type_id.file_ext` matches `name` in `_check_restricted_type`; require `attachment_id` or `file_contents` in `hp.version.create`; inherit `hp.admin.only` on `hp.settings` and `hp.entry.name.filter`.
- [x] **P1-16: Per-Repo Documentation Reconciliation & Dead Code Cleanup** *(All 3 repos)*
  - Reconcile docs (`README.md`, `docs/AUTOMATION.md`, `docs/RELEASING.md`, `ENGINEER_QUICKSTART`, `API`) in each split repo to reflect the `Lite`/`Full`/`Odoo`/`Adapters` topology, `HackAppHost`/`KernelModule`, `IPdmWorkflowService`, and `SwFileReader`; remove unused `FileStatus.Ds`, `OdooDefaults.SwApi`, and `PdmConstants.SwKeyName`.

### Pulled-In P2 Parity Items (Recommended Alongside P0/P1)
- [x] **P2-4 (Core Parity):** Fail staging when `swMeta.Error != null` unless explicitly overridden, and align `SkipBrokenDependencies` semantics with `OperationCatalog.cs` (omit broken links vs. skip broken parent assembly). *(Repo: `wyrmpdm-lite`)*
- [x] **P2-5 (Preview & Graph Parity):** Prefer `GetLocalPreviewImageAsync` for `Cm`/`Lm` files; extend non-CAD local fallback beyond `Lo`; gate `UploadPreviewImageCommand` upfront; cap `DependencyGraphView` `Depth` `NumberBox.Maximum="50"` and update `"0 means no limit."` / `FormatStatusText` to reflect server `MAX_DEPTH=50` / `MAX_NODES=2000`. *(Repos: `wyrmpdm-lite`, `wyrmpdm-full`)*
- [x] **P2-6 (Explorer Parity Subset):** Restore `Ctrl+O` (`OpenSelectedCommand`) in `HackFileManagerView_KeyDown` and wire `SortMemberPath` + sorting handlers (or set `CanSort: false`) in `EntryDetailTabs.cs`. *(Repo: `wyrmpdm-lite`)*

---

## 4. 12 Mixed Tradeoffs — Decision Worksheet (Decided)

Summary of the 12 areas where Legacy and WyrmPDM take valid opposing approaches, with final decisions locked on 2026-12-09.

| # | Area | Chosen Option | Adopted Design | Primary Repo(s) | Status |
|---:|---|---|---|---|---|
| **#6** | Checkout on `hp.version` vs. `hp_entry` | **Option C (Hybrid)** | Keep checkout on `hp.version`; make `latest_version_id` & `latest_release_id` `store=True` + indexed + implement `_search_latest_release` | `wyrmpdm-odoo` | Decided |
| **#7** | Node-Agnostic vs. Node-Locked `Cm` | **Option A (Strict PDM)** | Enforce `user + node` lock; show `"Checked out by you on OTHER-PC"` and require explicit `"Force Undo Checkout (Other Machine)"` | `wyrmpdm-lite` | Decided |
| **#8** | Get Latest Preserving `LocalModified` | **Option C (Hybrid)** | Protect `LocalModified` by default; wire opt-in `OverwriteLocalModified` behind explicit Force Get Latest / confirmation | `wyrmpdm-lite` | Decided |
| **#9** | Keychain Fallback & `BuildUrl` | **Option A (Fail-Closed)** | Remove `credentials.dat` static-key fallback; warn visibly and keep password in-memory session-only on unavailable keyring; fix `BuildUrl` | `wyrmpdm-lite` | Decided |
| **#10** | Decoupled Delete + Hard Purge | **Option C (Hybrid)** | Keep decoupled delete + hard purge, remove dead `FileStatus.Ds`, add opt-in `"Also delete unmodified local files"` checkbox (unchecked by default) | `wyrmpdm-lite`, `odoo` | Decided |
| **#11** | `sandboxed` Dependency Rule | **Option A (Legacy Principle)** | Enforce `not parent.sandboxed && child.sandboxed` rejection server-side in `hp_pdm_commit` + upfront in `DependencyScanner` (toggleable via `hp.settings`, default on) | `wyrmpdm-odoo`, `lite` | Decided |
| **#24** | `Where Used` / `Dependents` Scope | **Option C (Hybrid)** | Default latest-only; add `"All versions"` toggle aligned with `hp_dependency_graph._parents_of` + lazy `Lo`/`Cm` disk scan | `wyrmpdm-lite`, `odoo` | Decided |
| **#26** | `Changes` Tab, `Category`, Admin Gate | **Option B (Polished WyrmPDM)** | Keep folder-scoped `Changes` & opt-in `Category`; fix labels/scope (`"Commit Folder + Refs"` / exclude `Dt`); cache `IsCurrentUserPdmAdmin` at login | `wyrmpdm-lite` | Decided |
| **#29** | Profiles (`.json` vs. Switcher) | **Option C (Hybrid)** | Keep portable `.json` import/export + lightweight in-app Saved/MRU Profiles list in `settings.json` (metadata + keychain target only) | `wyrmpdm-lite` | Decided |
| **#30** | Search Scope & Deleted Filter | **Option C (Hybrid)** | Keep `latest_version_id` + `DeletedRemotely` defaults; add opt-in `"All versions"` & `"Present locally"` toggles | `wyrmpdm-lite`, `odoo` | Decided |
| **#31** | File Type Manager (Read-Only vs. CRUD) | **Option A (Governance + Scanner)** | Keep CRUD in Odoo Web, fix `RegEx` display (`P1-1`), and add read-only `"Scan Vault for Unknown Extensions"` diagnostic button | `wyrmpdm-full`, `odoo` | Decided |
| **#32** | Automation Stripping & Unix Updates | **Option A (Zero-Bloat + Honest Docs)** | Keep `wyrmpdm-lite` adapter-free & default `wyrmpdm-full` zero-adapter (separate automation build flag); align `docs/AUTOMATION.md` & manual `.tar.gz` Unix copy | `wyrmpdm-full`, `lite` | Decided |

### Detailed Tradeoff Decisions

1. **`#6` — Checkout on `hp.version` vs. `hp_entry`** *(Repo: `wyrmpdm-odoo`)*
   - **Legacy Viewpoint:** Store `checkout_*` on `hp_entry` for fast single-table queries without `GROUP BY`.
   - **WyrmPDM Viewpoint:** Store `checkout_*` on `hp.version` (mirrored via `related=`) to preserve per-version audit history.
   - **Recommended Synthesis:** Keep `hp.version` checkout storage, make `latest_version_id` (and `latest_release_id`) `store=True` + indexed on `hp.entry`, and implement `_search_latest_release` to eliminate `GROUP BY` / full `hp_version` scans.
   - [x] **Decision (Option C):** Keep checkout on `hp.version`, make `latest_version_id` and `latest_release_id` `store=True` + indexed on `hp.entry`, and implement `_search_latest_release`.

2. **`#7` — Node-Agnostic `Cm` vs. Workstation-Locked `Cm`** *(Repo: `wyrmpdm-lite`)*
   - **Legacy Viewpoint:** Require `checkout_user AND checkout_node` to prevent clobbering or stranding local edits across machines.
   - **WyrmPDM Viewpoint:** Scope locks to user ID only so engineers aren't stranded across laptops/VMs.
   - **Alternative Synthesis Considered:** Allow cross-machine commit/undo with `checkout_node` display and confirmation prompt.
   - [x] **Decision (Option A — Strict PDM):** Enforce `user + node` workstation lock; show distinct status (`"Checked out by you on OTHER-PC"`) and block cross-machine commit/undo unless the user runs an explicit `"Force Undo Checkout (Other Machine)"` action before re-checking out locally.

3. **`#8` — Get Latest Preserving `LocalModified` vs. Overwrite Prompt** *(Repo: `wyrmpdm-lite`)*
   - **Legacy Viewpoint:** Prompt *"Overwrite and continue?"* so users can discard local edits easily.
   - **WyrmPDM Viewpoint:** Check SHA-1 against vault history and never overwrite unrecorded `LocalModified` files automatically.
   - **Recommended Synthesis:** Keep safe preservation by default and wire `ExecuteGetLatestCommand.OverwriteLocalModified` behind an explicit opt-in `"Force Get Latest (Overwrite Local Changes)"` action/prompt.
   - [x] **Decision (Option C):** Keep safe preservation by default, wire `ExecuteGetLatestCommand.OverwriteLocalModified`, and expose an explicit `"Force Get Latest (Overwrite Local Changes)"` / confirmation flow.

4. **`#9` — OS Keychain Fallback & `OdooEndpoint.BuildUrl`** *(Repo: `wyrmpdm-lite`)*
   - **Legacy Viewpoint:** Always persist local profiles so startup never fails on keyring prompts.
   - **WyrmPDM Viewpoint:** Use OS keychains, falling back silently to `credentials.dat` (currently static AES-CBC) if unavailable, and pass `://` URLs verbatim.
   - **Alternative Synthesis Considered:** Upgrade `credentials.dat` to machine/user-derived `AesGcm`.
   - [x] **Decision (Option A — Fail-Closed / Session-Only):** Keep OS keychains primary, remove the `credentials.dat` static-key fallback completely, warn visibly and retain the password in memory for the session only when the OS keyring is locked/unavailable, and fix `OdooEndpoint.BuildUrl` to honor `port`/`useHttps` even when `://` is present.

5. **`#10` — Decoupled Soft Delete + Hard Purge vs. Coupled Delete + `destroyed` Tombstones** *(Repos: `wyrmpdm-lite`, `wyrmpdm-odoo`)*
   - **Legacy Viewpoint:** Remove both remote and local copies on delete (no disk ghosts) and keep `destroyed` (`ds`) audit tombstones.
   - **WyrmPDM Viewpoint:** Keep local files untouched on remote delete and hard-unlink + `cleanup_filestore` on `permanent_delete`.
   - **Recommended Synthesis:** Keep decoupled delete + hard purge, delete dead `FileStatus.Ds`, add an opt-in `"Also delete unmodified local files"` checkbox (unchecked by default, never touching `Lm`/`Cm` without explicit override) on Logical Delete, and ship `P0-1` restore fixes.
   - [x] **Decision (Option C):** Keep decoupled soft delete + hard purge, remove dead `FileStatus.Ds`, add an opt-in `"Also delete unmodified local files"` checkbox (unchecked by default) in Logical Delete, and ship `P0-1` restore fixes.

6. **`#11` — `sandboxed` Directory Dependency Isolation Rule** *(Repos: `wyrmpdm-odoo`, `wyrmpdm-lite`)*
   - **Legacy Viewpoint:** Reject commits where a non-sandboxed parent assembly references a `sandboxed` child part.
   - **WyrmPDM Viewpoint:** Preserve `hp.directory.sandboxed` in the schema without enforcing commit rejection.
   - **Recommended Synthesis:** Enforce `not parent.sandboxed and child.sandboxed` server-side in `hp_pdm_commit` (and pre-check in `DependencyScanner`, optionally toggleable via `hp.settings`, enabled by default).
   - [x] **Decision (Option A):** Enforce `not parent.sandboxed and child.sandboxed` rejection server-side in `hp_pdm_commit` and upfront in `DependencyScanner` (toggleable via `hp.settings`, enabled by default).

7. **`#24` — Latest-Only `Where Used` / `Dependents` vs. All-Version & Live Disk `Lo`/`Cm` Scan** *(Repos: `wyrmpdm-lite`, `wyrmpdm-odoo`)*
   - **Legacy Viewpoint:** Show `Where Used` across all versions and inspect local disk CAD refs for uncommitted `Lo`/`Cm` assemblies.
   - **WyrmPDM Viewpoint:** Query `latest_version_id` only from Odoo for fast inspector tabs (though `hp_dependency_graph._parents_of` searches all child versions).
   - **Recommended Synthesis:** Default to `latest_version_id`, add an `"All versions"` toggle aligned with `hp_dependency_graph._parents_of`, and lazily scan local `Lo`/`Cm` files with `SwFileReader` in `Dependents`.
   - [x] **Decision (Option C):** Default `Where Used` to `latest_version_id`, add an `"All versions"` toggle aligned with `hp_dependency_graph._parents_of`, and lazily scan local `Lo`/`Cm` CAD files with `SwFileReader` in `Dependents`.

8. **`#26` — Folder-Scoped `Changes` Tab, Hidden `Category` & Click-Time Admin Check** *(Repo: `wyrmpdm-lite`)*
   - **Legacy Viewpoint:** Show `Category` in main grid and disable admin actions upfront.
   - **WyrmPDM Viewpoint:** Scope `Changes` to the selected folder, hide `Category` from default columns (keep for grouping), and check admin on click.
   - **Recommended Synthesis:** Keep folder-scoped `Changes` and opt-in `Category`, fix misleading labels/scope (`"Commit Folder + Refs"` / exclude `Dt` from `"Download Folder"`), and cache `IsCurrentUserPdmAdmin` at login for `PermanentDeleteSelectedCommand.CanExecute`.
   - [x] **Decision (Option B):** Keep folder-scoped `Changes` and opt-in `Category`, fix labels/scope (`"Commit Folder + Refs"` / exclude `Dt` from `"Download Folder"`), and cache `IsCurrentUserPdmAdmin` at login to gate `PermanentDeleteSelectedCommand.CanExecute` upfront.

9. **`#29` — Single Active `settings.json` Connection + `.json` Files vs. Multi-Profile Switcher** *(Repo: `wyrmpdm-lite`)*
   - **Legacy Viewpoint:** Provide an in-app dropdown of saved profiles for one-click server/account switching.
   - **WyrmPDM Viewpoint:** Store one active connection in `settings.json` and import/export portable `.json` profiles.
   - **Recommended Synthesis:** Keep `.json` import/export and add a lightweight in-app Saved/MRU Profiles list in `settings.json` (metadata + keychain target only, zero plaintext passwords).
   - [x] **Decision (Option C):** Keep `.json` import/export and add a lightweight in-app Saved/MRU Profiles switcher in `settings.json` (metadata + keychain target only, zero plaintext passwords).

10. **`#30` — Latest-Version Search & `DeletedRemotely` vs. All-Version & `cbxDeletedLocal`** *(Repos: `wyrmpdm-lite`, `wyrmpdm-odoo`)*
    - **Legacy Viewpoint:** Search across all historical versions and offer `"Deleted Existing Locally"` (`cbxDeletedLocal`) for local cleanup.
    - **WyrmPDM Viewpoint:** Search `latest_version_id` only and offer `"Deleted on Server"` (`DeletedRemotely`).
    - **Recommended Synthesis:** Keep WyrmPDM defaults (`latest_version_id` + `DeletedRemotely`) and add opt-in `"All versions"` and `"Present locally"` search toggles.
    - [x] **Decision (Option C):** Keep WyrmPDM defaults (`latest_version_id` + `DeletedRemotely`) and add opt-in `"All versions"` and `"Present locally"` search checkboxes.

11. **`#31` — Read-Only `OdooFileTypeManagerView` vs. Client CRUD + Local Extension Scanner** *(Repos: `wyrmpdm-full`, `wyrmpdm-odoo`)*
    - **Legacy Viewpoint:** Scan local vault folders for unregistered extensions and create `hp_type` rows from the client.
    - **WyrmPDM Viewpoint:** Keep `hp.type` / `hp.entry.name.filter` admin-only in Odoo Web and keep the desktop view read-only.
    - **Recommended Synthesis:** Keep admin-only CRUD in Odoo Web, fix `RegEx` display (`P1-1`), and add a read-only `"Scan Vault for Unknown Extensions"` diagnostic button in `OdooFileTypeManagerView`.
    - [x] **Decision (Option A):** Keep CRUD in Odoo Web, fix `RegEx` display (`P1-1`), and add a read-only `"Scan Vault for Unknown Extensions"` diagnostic button in `OdooFileTypeManagerView`.

12. **`#32` — Compile-Time `EnableAutomationAdapter` Stripping & Non-Windows Manual `.tar.gz` Update** *(Repos: `wyrmpdm-full`, `wyrmpdm-lite`)*
    - **Legacy Viewpoint:** N/A (principle: shipping binaries should match documented/UI promises).
    - **WyrmPDM Viewpoint:** Compile-strip `AutomationBridge` unless `-p:EnableAutomationAdapter=true`, and open the download folder on Linux/macOS instead of self-overwriting.
    - **Recommended Synthesis:** Keep `wyrmpdm-lite` strictly adapter-free and default `wyrmpdm-full` zero-adapter (ship/document separate automation-enabled build flag), update `docs/AUTOMATION.md` to match, and document Linux/macOS manual `.tar.gz` extraction clearly in UI and `docs/RELEASING.md`.
    - [x] **Decision (Option A):** Keep `wyrmpdm-lite` adapter-free and default `wyrmpdm-full` zero-adapter (separate automation build flag), align `docs/AUTOMATION.md` accordingly, and keep clear manual `.tar.gz` extraction instructions on Linux/macOS.

---

## 5. Remaining P2 Polish & Production Hardening Backlog

- [x] **P2-1:** Fix `LocalFileWatcher.Suspend()` dropping `_batcher` events and racing `Flush()`. *(Repo: `wyrmpdm-lite`)*
- [x] **P2-2:** Replace `10,000`-entry `_checksumCache.Clear()` cliff with bounded eviction; fix `EntryRow.DirectoryId` (`Remote?.Id` bug); log `ConfigHeaderReader` fallbacks; evaluate streaming for large `SwStreamStore` assemblies. *(Repo: `wyrmpdm-lite`)*
- [x] **P2-3:** Add TTL recovery for `OdooTransport.ClosesConnections`; honor `max_concurrency = 1` in `OdooRpc.ChunkParallelism`; de-stack `ContentTransfer.DownloadAsync` `3x3` retries; update both byte and count EWMA axes in `TransferThrottle`. *(Repo: `wyrmpdm-lite`)*
- [x] **P2-6 (Theming/Chrome):** Replace hardcoded hex brushes & legacy `EColors` (`StatusBrushes`, `FolderIcon`, tree badges, `EntryTableView`, `NavIconTint`, `PaneSplitter`) with theme tokens + `HighContrastText`; guard `<MicaBackdrop />` with `MicaController.IsSupported()`; eliminate inline `FontSize` literals; fix stale `AppConfig.json` comment in `ThemeEditorViewModel.cs`. *(Repos: `wyrmpdm-lite`, `wyrmpdm-full`)*
- [x] **P2-7:** Log exceptions in `UiLockCoordinator.ApplyToWindow` (`HackLogger.Warn`); migrate `MacKeychainStore.cs` from deprecated `SecKeychain*` to `SecItem*` APIs. *(Repo: `wyrmpdm-lite`)*
- [x] **P2-8:** Log `TryAcquireCrossProcessMutex` fallback warnings; unify corrupt-backup naming between `JsonFileSettingsProvider` and `AppSettingsBackend`; expose explicit `Reload()`. *(Repo: `wyrmpdm-lite`)*
- [x] **P2-9:** Enforce `https://` or UNC `\\` in `ClientUpdate.DownloadInstallerAsync` and preserve prerelease ordering; log plugin load errors in `AutomationOptions.cs`; prefer public `button.Command` before `ButtonBase.OnClick` reflection in `UiInspector.Invoke`. *(Repos: `wyrmpdm-lite`, `wyrmpdm-full`)*
- [x] **P2-10 (Ops):** Quiesce Odoo commits / attachment GC during `deploy/backup.sh`, harden `ODOO_RC` + port `8072` config in `deploy/docker-compose.prod.yml`, and await `HackLogger.FlushAsync` on clean shutdown. *(Repos: `wyrmpdm-odoo`, `wyrmpdm-lite`)*
