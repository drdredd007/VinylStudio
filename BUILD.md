# Building Vinyl Studio

Use Windows x64, PowerShell 7, .NET 10 SDK, Python 3.11 or later, Rust stable with the x64 MSVC target and the Visual Studio C++ build tools with a Windows SDK. Run from a clean checkout in a Developer PowerShell shell.

```powershell
./Scripts/build.ps1 -SelfContained
```

The output is `work/package/VinylStudio`. Omit `-SelfContained` for a smaller package requiring the .NET 10 Desktop Runtime. Pass `-Python py` to use the Windows Python launcher.

## Reproducible inputs

- `Scripts/prepare.py` fetches the pinned OpenRage revision from GitHub. It checks every required file against `Scripts/openrage.sha256`. Alternatively pass `-OpenRage <folder>` with a clean checkout of that revision.
- The script stages the reader in `work/reader`, adds two read-only accessors, an in-memory PSO checksum helper and a compression cache. No changes are made to the supplied checkout. `Cargo.lock` pins the library graph.
- After the first complete build, `-Offline` reuses verified OpenRage inputs and the Cargo cache. The appropriate .NET runtime packs must also be available for the selected publish mode.
- Rust tests and a QA-only editor build exercise the catalogue, project serialization and first-run path handling with temporary fixtures. Only the production editor is packaged. Neither CI nor the tests require a game or a launcher.
- `work/` is disposable build output. Never use it to store user projects. Keep the release output clean, as previous publish files can interfere with packaging.

## Source layout

- `Editor/` contains the WPF application and CPU preview renderer.
- `Native/` contains the local file reader, compatibility index and mod export pipeline. The editor launches VinylBridge as a separate process and receives model data through a pipe.
- `Integration/` builds the optional VinylHost runner. Only three pinned Dokan SDK headers are fetched for the build. Standard tests exercise the real file callbacks against generated data. The separate mount test installs the official hash-checked and signature-checked x64 runtime on a disposable GitHub runner and mounts a synthetic read-only fixture. It never uses a game or Vodka. No driver is installed by local builds.
- `Native/mount.rs` contains the selection logic for an integrated Vodka reader. It is an integration source fragment, not a standalone plugin.
- `Scripts/` and `.github/workflows/build.yml` implement the same local and GitHub build. Build jobs have read-only repository access. Only the tag publication job can write releases.

The launcher, the game and local extensions are separate from the published editor. Building Vinyl Studio must never launch or repackage them.

## Optional offline catalogue check

Once the reader is prepared, run this from a Developer PowerShell with a matching installation. The ignored test reads each model, creates one card in memory and checks the references on readback. Set `VINYL_CHECK_SIZE=1` to also try compression against each archive’s storage limits. The full size check can take several minutes. Neither test starts the game.

```powershell
$env:VINYL_CATALOG_GAME = 'D:\Example\Game'
$env:CARGO_TARGET_DIR = Join-Path $PWD 'work/cargo'
cargo test --release --locked catalogue_roundtrip -- --ignored
```

A `VINYL1` generation uses shop and paint layers. A `VINYL2` generation also requires the story and text layers. The runner verifies every required file before opening the temporary view. Stock projects and the optional companion profile share the same active generation. Missing registration tables, key collisions, full model tables or size overflow stop publication before activation.

A private build can optionally supply MSBuild properties `VinylNative` (path to a locally built compatible reader) and `VinylNativeFor` (SHA-256 of the specific original core it matches). This is an opt-in alternative for the matching core only. GitHub builds do not supply these values or distribute any Vodka executable.

## Publishing a GitHub release

From the commit to release, push a new version tag. Replace the example with the intended version.

```sh
git tag v1.2.3
git push origin v1.2.3
```

Add optional notes in `Docs/releases/v1.2.3.md` before tagging. After the Windows build and tests pass, GitHub Actions publishes the self-contained ZIP and a SHA-256 checksum. If there is no matching notes file, GitHub generates release notes. A suffix such as `v1.2.3-rc.1` marks a prerelease. Branch pushes, pull requests and manual builds only produce Actions artifacts.
