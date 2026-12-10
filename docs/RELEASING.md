# Releasing HackPDM (`wyrmpdm-lite`, `wyrmpdm-full`, and Odoo Rollout)

HackPDM ships two desktop client editions from separate GitHub repositories sharing a single sealed kernel (`deps/lite`), plus a server rollout script in `wyrmpdm-odoo`. Releases are strictly **lockstep-versioned** (`vX.Y.Z`) so every `wyrmpdm-full` release maps to an exact tagged commit of `wyrmpdm-lite`.

---

## 1. Per-Edition Metadata & Repositories (`P0-4`)

`ClientUpdate` (`deps/lite/Src/HackPDM.Core/Pdm/ClientUpdate.cs`) resolves edition identity from `<AssemblyMetadata>` attributes baked into each executable `.csproj`:

| Setting | `wyrmpdm-lite` (`Src/HackPDM.Lite/HackPDM.Lite.csproj`) | `wyrmpdm-full` (`Src/HackPDM.Full/HackPDM.Full.csproj`) |
|---|---|---|
| `HackPdmEdition` | `lite` | `full` |
| `HackPdmGitHubRepo` | `moonxbears/wyrmpdm` (`wyrmpdm-lite` branch) | `moonxbears/wyrmpdm-full` (`main` branch) |
| `HackPdmAssetPrefix` | `HackPDM-Lite-` | `HackPDM-` |
| Windows Installer (`AppId`) | `installer/HackPDM-Lite.iss` (`{{C8F2E4A1-7B3D-4E91-9A5C-6D0F1B8E2A37}}`) | `installer/HackPDM.iss` (`{{A996291B-F998-4B0D-BF43-24A28399F485}}`) |
| Windows Install Dir | `%LOCALAPPDATA%\Programs\HackPDM-Lite` | `%LOCALAPPDATA%\Programs\HackPDM` |

Keeping distinct `HackPdmGitHubRepo` and `AppId` values allows Lite and Full to release independently to their respective GitHub Releases pages and coexist on the same Windows workstation without overwriting each other. Client-side `HackPdmAllowLegacyScalarFallback` is retired — both Lite and Full clients consume Schema-1 `hp.settings.client_releases_json` exclusively.

---

## 2. Lockstep Release Sequence (`wyrmpdm-lite` -> `deps/lite` -> `wyrmpdm-full`)

Coordinated cross-repo edits across `deps/lite` and `wyrmpdm-full` are permitted during development while preserving strict upward-only dependency flow (`wyrmpdm-odoo -> wyrmpdm-lite -> wyrmpdm-full`) and zero `HackPDM.Full*` knowledge in `deps/lite`. Always commit and push `deps/lite` to `origin/wyrmpdm-lite` before pushing `wyrmpdm-full` (enable `.githooks/pre-push` via `git config core.hooksPath .githooks`; on Windows, use `scripts/push-all.ps1`). For releases, always tag and release `wyrmpdm-lite` first: both `windows-release.yml` and `desktop-release.yml` in `wyrmpdm-full` fail immediately if `wyrmpdm-full` tag `vX.Y.Z` does not match `git -C deps/lite describe --tags --exact-match HEAD`.

### Step 1 — Release `wyrmpdm-lite` (`moonxbears/wyrmpdm`)

1. Ensure `wyrmpdm-lite` (`wyrmpdm-lite` branch) passes CI (`HackPDM.Lite.sln` Release build, `HackPDM.Tests`, strict `HackPDM.(Lite|Core|Presentation)` allowlist, `0` fonts, `86` Icons SVGs, `9` StatusIcons SVGs) and that `deps/lite/global.json` matches `wyrmpdm-full/global.json`.
2. Tag and push `vX.Y.Z` on `moonxbears/wyrmpdm`:
   ```bash
   git tag -a vX.Y.Z -m "Release vX.Y.Z"
   git push origin wyrmpdm-lite vX.Y.Z
   ```
3. Wait for `wyrmpdm-lite`'s `desktop-release.yml` and `windows-release.yml` to publish `HackPDM-Lite-<version>-*` assets and `.sha256` files to GitHub Releases.
4. When `FULL_DISPATCH_TOKEN` is configured, `wyrmpdm-lite` automatically sends a `lite-updated` `repository_dispatch` event to `moonxbears/wyrmpdm-full`.

### Step 2 — Bump `deps/lite` Submodule in `wyrmpdm-full`

`.github/workflows/bump-lite-submodule.yml` handles `lite-updated` dispatches (and runs weekly / on `workflow_dispatch`) to open a PR advancing `deps/lite` to the tagged commit, or you can bump locally:

```bash
git -C deps/lite fetch origin wyrmpdm-lite --tags
git -C deps/lite checkout vX.Y.Z
git add deps/lite
git commit -m "chore(deps): bump deps/lite to vX.Y.Z"
```

`.github/workflows/ci.yml` verifies that:
- `submodule.deps/lite.url` equals `https://github.com/moonxbears/wyrmpdm.git`,
- `deps/lite` has a clean working tree and is an ancestor of `origin/wyrmpdm-lite`,
- `deps/lite/global.json` is byte-identical to root `global.json`.

### Step 3 — Tag and Release `wyrmpdm-full` (`moonxbears/wyrmpdm-full`)

1. Merge the `deps/lite` bump and any Full-edition/adapter changes onto `main`, ensuring `ci.yml` passes completely (`HackPDM.Full.sln`, `HackPDM.Full.Tests`, `HackPDM.Adapters.sln`, `HackPDM.Adapters.Tests`, `HackPDM.Adapters.AutomationBridge.Tests`, and zero-adapter publish audit).
2. Tag and push the matching `vX.Y.Z` tag on `moonxbears/wyrmpdm-full`:
   ```bash
   git tag -a vX.Y.Z -m "Release vX.Y.Z"
   git push origin main vX.Y.Z
   ```
3. Both `windows-release.yml` and `desktop-release.yml` verify `wyrmpdm-full@vX.Y.Z == deps/lite@vX.Y.Z`, build all platform packages, and attach them with `.sha256` files to the `vX.Y.Z` GitHub Release.

---

## 3. Windows Packaging & Inno Setup (`windows-release.yml`)

`.github/workflows/windows-release.yml` runs on `windows-latest`:

1. **Version Resolution:** Extracts `X.Y.Z` from `refs/tags/vX.Y.Z` (or `<HackPdmVersion>` in `Directory.Build.props` on branch/manual builds) and passes `-p:HackPdmVersion=$HACKPDM_VERSION` (producing `AssemblyVersion`/`FileVersion` `X.Y.Z.0`).
2. **Test & Publish:** Runs `HackPDM.Full.Tests` on Windows, then publishes self-contained `win-x64` (`net10.0-windows10.0.26100.0`, `-p:WindowsPackageType=None`).
3. **Zero-Adapter & Asset Audit:** Verifies `HackPDM.exe` `FileVersion`, fails if any `HackPDM.Adapters.*` or server framework DLLs (`Microsoft.AspNetCore.*`, `Grpc.*`, `HotChocolate.*`, `ModelContextProtocol*`) are present, and verifies `16` TTF fonts, `224` Icons SVGs, and `9` StatusIcons SVGs.
4. **Optional Authenticode Signing:** When `WINDOWS_CERT_PFX_BASE64` and `WINDOWS_CERT_PASSWORD` secrets are configured, signs `HackPDM.exe` and `HackPDM*.dll` with `signtool.exe` (`/fd sha256 /tr http://timestamp.digicert.com /td sha256`) and verifies `/pa`.
5. **Inno Setup Installer & Portable Zip:** Compiles `installer/HackPDM.iss` via Inno Setup 6 (`ISCC.exe`) into `HackPDM-<version>-win-x64-setup.exe` (re-signing the installer if `HAS_CERT == true`), creates `HackPDM-<version>-win-x64.zip`, and writes `<artifact>.sha256` checksum files.

### Installer Behavior (`installer/HackPDM.iss`)

- Installs per-user (`PrivilegesRequired=lowest`) into `{localappdata}\Programs\HackPDM` so standard users and the in-app updater can upgrade without UAC elevation.
- Sets `CloseApplications=yes` and `RestartApplications=no` (`HackUpdater` launches the verified installer with `/CLOSEAPPLICATIONS` and exits cleanly).
- Uses `SetupIconFile=..\Src\HackPDM.Full\Assets\hackpdm-icon.ico`.

---

## 4. Linux & macOS Packaging & Manual `.tar.gz` Updates (`desktop-release.yml`)

`.github/workflows/desktop-release.yml` builds self-contained `net10.0-desktop` archives across `linux-x64` (`ubuntu-latest`, `-p:Platform=x64`), `osx-arm64` (`macos-14`, `-p:Platform=ARM64`), and `osx-x64` (`macos-15-intel`, `-p:Platform=x64`):

1. **Test & Publish:** Runs `HackPDM.Full.Tests` and publishes self-contained `net10.0-desktop` with `-p:Platform=${{ matrix.platform }}` (`x64` for `linux-x64`/`osx-x64`, `ARM64` for `osx-arm64`).
2. **Zero-Adapter & Asset Audit:** Asserts zero `HackPDM.Adapters.*` and server-framework DLLs, `16` TTF fonts, `224` Icons SVGs, and `9` StatusIcons SVGs (Lite asserts `86` Icons, `9` StatusIcons, `0` Fonts, and strict `HackPDM.(Lite|Core|Presentation)` allowlist).
3. **Linux Desktop Entry (`linux-x64` only):** Copies `packaging/linux/hackpdm.desktop` and executable `packaging/linux/install-desktop-entry.sh` into `publish/HackPDM/`. Running `./install-desktop-entry.sh` after extraction installs `hackpdm.png` (`Assets/Square150x150Logo.scale-200.png`) and writes `~/.local/share/applications/hackpdm.desktop` pointing `Exec=` to the extracted binary.
4. **Archive & SHA-256:** Produces `HackPDM-<version>-<rid>.tar.gz` + `.sha256` (extracting to `HackPDM/`).

### Non-Windows In-App Update Policy (`#32 Option A`)

HackPDM does **not** attempt to overwrite a running binary in-place on Linux or macOS. When an update is accepted on non-Windows platforms, `HackUpdater` downloads the `.tar.gz` package, verifies its SHA-256 digest against the server manifest or GitHub `.sha256` asset, opens the download folder in the desktop file manager, and displays explicit instructions to close HackPDM, extract (`tar -xzf "<archive>"`), copy the extracted files over the installation directory, and (on Linux) run `install-desktop-entry.sh`.

---

## 5. Odoo Server Rollout (`rollout-update.yml` & `publish_client_release.py`)

Odoo enforces minimum client versions (`hp.settings` `client_version`) and advertises per-edition, per-RID packages via **`client_releases_json` (schema 1)**.

### `client_releases_json` Schema 1

```json
{
  "schema": 1,
  "required_version": ">=1.2.0, <2.0.0",
  "editions": {
    "lite": {
      "latest_version": "1.2.0",
      "release_notes_url": "https://github.com/moonxbears/wyrmpdm/releases/tag/v1.2.0",
      "packages": {
        "win-x64": { "url": "https://.../HackPDM-Lite-1.2.0-win-x64-setup.exe", "sha256": "..." },
        "linux-x64": { "url": "https://.../HackPDM-Lite-1.2.0-linux-x64.tar.gz", "sha256": "..." }
      }
    },
    "full": {
      "latest_version": "1.2.0",
      "release_notes_url": "https://github.com/moonxbears/wyrmpdm-full/releases/tag/v1.2.0",
      "packages": {
        "win-x64": { "url": "https://.../HackPDM-1.2.0-win-x64-setup.exe", "sha256": "..." }
      }
    }
  }
}
```

### Automated & Manual Rollout

- **Automatic on stable `vX.Y.Z` tag (`windows-release.yml` `rollout-odoo` job):** When repository secrets `ODOO_URL`, `ODOO_DB`, `ODOO_USER`, and `ODOO_PASSWORD` are configured (and tag has no `-prerelease` suffix), CI calls `.github/scripts/publish_client_release.py` (identical to `wyrmpdm-odoo/deploy/publish_client_release.py`) using `vars.CLIENT_VERSION_RULE` (`soft`, `min`, `exact`, or custom semver range).
- **Manual rollout or rollback (`.github/workflows/rollout-update.yml`):** Dispatch via GitHub Actions with `tag` (`vX.Y.Z`), `rollout_mode` (`soft`, `mandatory`, `exact`, `custom`), and optional `custom_version_rule`.
- **Direct CLI (`deps/odoo/deploy/publish_client_release.py`):**
  ```bash
  ODOO_URL=https://odoo.example.com ODOO_DB=prod ODOO_USER=admin ODOO_PASSWORD=... \
    python3 deps/odoo/deploy/publish_client_release.py \
      ">=1.2.0, <2.0.0" \
      "https://github.com/moonxbears/wyrmpdm-full/releases/download/v1.2.0/HackPDM-1.2.0-win-x64-setup.exe" \
      "<64-char-sha256>" \
      --edition full --rid win-x64 --latest-version 1.2.0 --update-legacy-scalars
  ```
  - Uses optimistic concurrency (`write_date` check, up to 3 attempts) so publishing one `(edition, rid)` entry never clobbers sibling editions or platforms.
  - Enforces `https://` URLs or UNC `\\server\share\...` paths and 64-character lowercase hex SHA-256 digests (`P2-9` client parity).
  - `--update-legacy-scalars` keeps legacy `client_version`, `client_latest_version`, `client_download_url`, and `client_download_sha256` Odoo `hp.settings` keys in sync alongside `client_releases_json` for server/older-client compatibility (current Lite and Full clients have retired `HackPdmAllowLegacyScalarFallback` and consume Schema-1 `client_releases_json` exclusively).
