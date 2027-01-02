# Building Vinyl Studio

Use Windows x64, PowerShell 7, .NET 10 SDK, Python 3.11 or later, Rust stable with the x64 MSVC target and the Visual Studio C++ build tools with a Windows SDK. Run from a clean checkout in a Developer PowerShell shell.

```powershell
./Scripts/build.ps1 -SelfContained
```

The output is `work/package/VinylStudio`. Omit `-SelfContained` for a smaller package requiring the .NET 10 Desktop Runtime. Pass `-Python py` to use the Windows Python launcher.

## Reproducible inputs

- `Scripts/prepare.py` fetches the pinned OpenRage revision from GitHub. It checks every required file against `Scripts/openrage.sha256`. Alternatively pass `-OpenRage <folder>` with a clean checkout of that revision.
- The script stages the reader in `work/reader`, adds two read-only accessors, sparse vehicle pack verification, an in-memory PSO checksum helper and a compression cache. No changes are made to the supplied checkout. `Cargo.lock` pins the library graph.
- The Windows texture export test uses `fsutil sparse setflag` on a temporary synthetic pack. Use a temporary directory on NTFS. The editor itself only reads the game pack. It accepts a sparse copy when its length matches its RDS5 index and its full BLAKE3 digest matches the supported reference in `Native/texture.rs`. Regular packs follow the usual reader checks.
- The editor pins [Magick.NET-Q8-x64](https://www.nuget.org/packages/Magick.NET-Q8-x64/15.1.2) for local image import. Publish copies the native library and notices into the Windows package. No standalone ImageMagick installation is required.
- After the first complete build, `-Offline` reuses verified OpenRage inputs and the Cargo and NuGet caches. The appropriate .NET runtime packs must also be available for the selected publish mode.
- Rust tests and a QA-only editor build exercise the catalogue, project serialization and first-run path handling with temporary fixtures. Only the production editor is packaged. Neither CI nor the tests require a game or a launcher.
- `work/` is disposable build output. Never use it to store user projects. Keep the release output clean, as previous publish files can interfere with packaging.

## Source layout

- `Editor/` contains the WPF application and CPU preview renderer.
- `Native/` contains the local file reader, compatibility index and mod export pipeline. The editor launches VinylBridge as a separate process and receives model data through a pipe.
- **Plugin** builds a single x64 ASI. Classic Larp and Vodka use the runner’s file APIs and pass the title in their launch arguments. For Tequila Native the ASI validates both the title and the loaded `native/tequila_native.dll` storage module, then uses `LARP_GAME_DIR`. Both paths select the same immutable `VINYL2` generation. The editor embeds the ASI. No launcher sources, drivers or game assets are required to build it.
- **Scripts/test-native.ps1** runs the plugin in isolated synthetic hosts. It tests classic Larp, Vodka, custom runner names and Tequila’s split title and storage paths. Checks include file size, timestamp, re-opened handles, short reads, the virtual texture tail, incomplete installations, conflicting replacements, invalid libraries and disabled mods. `Plugin/storage_probe.rs` is a QA-only DLL. Neither probe ships in the editor. The build also runs the installer and project tests in a separate QA editor.
- `Scripts/` and `.github/workflows/build.yml` implement the same local and GitHub build. Build jobs have read-only repository access. Only the tag publication job can write releases.

The launcher, the game and local extensions are separate from the published editor. Building Vinyl Studio must never launch or repackage them.

## Optional offline catalogue check

Once the reader is prepared, run this from a Developer PowerShell with a matching installation. The ignored test reads each model, creates one card in memory and checks the references on readback. Set `VINYL_CHECK_SIZE=1` to also try compression against each archive’s storage limits. The full size check can take several minutes. Neither test starts the game.

```powershell
$env:VINYL_CATALOG_GAME = 'D:\Example\Game'
$env:CARGO_TARGET_DIR = Join-Path $PWD 'work/cargo'
cargo test --release --locked catalogue_roundtrip -- --ignored
```

The active generation has a VINYL2 receipt, a nativeVersion of 1 in manifest.json, and four read-only layers for the workshop catalogue, texture pack, shop products and localized labels. The editor prepares each set outside the game directory and switches native.txt only after validating it. Keep the reservation file with the library to preserve card IDs.

The [catalogue diagnostics and instructions on GitHub](https://github.com/drdredd007/VinylStudio/blob/main/Scripts/Diagnostics/README.md) explain how to verify registration after a save loads. For an in-game check, preview the cards in Vice Auto Customs, buy a style, change the body paint and reload the save. Run game tests only with a disposable copy of a profile.

## Offline body part checks

With the same game path and Cargo target as above, run the part tests against the local catalogue. The optional registry test reads every vehicle, builds each verified solid option in memory, checks its compressed size, compares decoded stock entries and tests shared tables in groups of up to 16 designs.

```powershell
cargo test --release --locked --bin VinylBridge model::accessories -- --include-ignored
cargo test --release --locked --bin VinylBridge paintable_registry_roundtrip -- --ignored --nocapture
```

For the editor tests, place the matching VinylBridge.exe next to the QA editor, use a fresh output directory and pass the parent of the Game folder. Omit VINYL_TEST_PROJECT to use the built-in project, or set it to the original Comet Retro SAMURAI project to check the eyedropper against the green rear quarter. The parts mode checks preview, reset, undo, reopening, projection and trim. The parts-build mode also builds a separate library, checks unsupported export, card isolation and rollback, and keeps a two-card snapshot under the test output.

```powershell
Copy-Item -LiteralPath 'work/cargo/release/VinylBridge.exe' -Destination 'work/qa-editor/'
dotnet work/qa-editor/VinylStudio.dll --offline 'D:\Example' 'work/parts-test' parts-build
```

For an upgrade check use the parts-upgrade mode with an isolated copy of the active set and its native.txt, native.previous.txt and card-ids.json in the output directory's Library subfolder. Put a new material project with an embedded atlas next to Library as PartDemo.vinyl. Use a disposable copy because this test writes and rolls back a generation. It compares all prior project bytes and reserved IDs.

## Offline glow checks

The regular build checks colour selection, layer compositing, project compatibility and decoded BC7 blocks with synthetic inputs. Set `VINYL_CHECK_GLOW=1` for emissive cards in the catalogue test above.

For the optional editor test, put the matching VinylBridge.exe next to the QA editor. Use a fresh output directory and pass the parent of the Game folder. The test captures all three preview modes, exercises the eyedropper on the car and UV map, and verifies that the daytime atlas is unchanged.

```powershell
$sample = New-Item -ItemType Directory -Path ('work/glow-' + [guid]::NewGuid().ToString('N'))
dotnet work/qa-editor/VinylStudio.dll --offline 'D:\Example' $sample.FullName glow-build
```

Use `glow` to skip mod generation. The `glow-build` test also generates a mod in the test directory, rebuilds and rolls back. An optional `reference.vinyl` and `reference.glow` pair in the test directory exercises an embedded UV mask. This internal fixture contains 2048 × 2048 one-byte material indices in row order, from 0 to 5. For this fixture in `glow-build`, put a copy of the corresponding active library and its card reservations under `Library`. Keep the test directory separate from the installed library.

For a lossless reference check, start with a mask decoded from an existing control texture, with zero at all unpainted texels. Set `VINYL_GLOW_REFERENCE` to the test directory containing the resulting `day.png` and `baked.glow`. Run `cargo test --release --locked reencode_reference -- --ignored` to check the selected material at full resolution, plus paint coverage and the diffuse texture at every mip level.

## Mixed vehicle export test

After building, use the QA editor with a fresh output directory and the **parent** of your local Game folder. The test uses an isolated library, leaves the existing mods and saves alone, and does not launch the game or its runner. It bakes 16 different atlases across 15 cars and motorcycles, migrates 15 designs while adding one, reopens each project, and checks that a seventeenth design cannot replace the active set. The test includes English and Russian names.

~~~powershell
$sample = Join-Path $PWD ("work\tests\" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $sample | Out-Null
Copy-Item -LiteralPath .\work\package\VinylStudio\VinylBridge.exe -Destination .\work\qa-editor -Force
dotnet .\work\qa-editor\VinylStudio.dll --offline 'D:\Example' $sample fleet
if ($LASTEXITCODE) { throw 'Fleet export failed' }
Get-Content -LiteralPath "$sample\report.txt" -Tail 4
~~~

The mixed test checks file generation. Use the separate live catalogue check to verify registration of the exported products. Appearance and purchases depend on the shop and vehicle.

## Publishing a GitHub release

### Editor updates

The editor uses the [latest published release](https://docs.github.com/en/rest/releases/releases#get-the-latest-release) for this repository. A branch build has the development version in `Editor/VinylStudio.csproj`. In Actions, a version tag sets the version of the executable and assembly. Keep the next development version ahead of the last tag. A stable version sorts above a development build with the same three version numbers.

The updater expects both `VinylStudio-vX.Y.Z-windows-x64.zip` and its matching `.zip.sha256`. Keep a single top-level `VinylStudio/` directory and the generated `VinylStudio.files.txt`. The latter contains hashes of the application files. Keep the whitelist in `Scripts/write-manifest.ps1` consistent with `Editor/Updates/EditorPackage.cs`. A package layout change must be understood by the previous updater before it is shipped.

The QA build runs synthetic release and archive checks. `Scripts/test-update.ps1` publishes a second QA version and exercises restart, project handoff, retention of user files and automatic rollback after a simulated startup failure. These tests run without GitHub, a launcher or game data. They never use the installed editor.

### Release tags

From the commit to release, push a new version tag. Replace the example with the intended version.

```sh
git tag v1.2.3
git push origin v1.2.3
```

Add optional notes in `Docs/releases/v1.2.3.md` before tagging. After the Windows build and tests pass, GitHub Actions publishes the self-contained ZIP and a SHA-256 checksum. If there is no matching notes file, GitHub generates release notes. A suffix such as `v1.2.3-rc.1` marks a prerelease. Branch pushes, pull requests and manual builds only produce Actions artifacts.
