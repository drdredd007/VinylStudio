# Read the native livery catalog

The optional live catalogue checker uses the Vodka process and log layout. This restriction applies only to this developer tool. The editor and native ASI support other Larp-based runners.

Check a loaded save anywhere on the map with 64-bit Python 3.10+ and PowerShell 5.1+. The checker accepts the current native plugin session header and the older 0.7.2 header. It still requires the Series X 1.0.2.1 game layout. Keep the scripts together with `catalog-1.0.2.1.json`.

### Optional list window

Run the following command from this directory. The window uses Tk, included in the standard Python installer for Windows. Omit `--ru` for English. The viewer is an optional tool in the source tree. The game and editor can run without Python.

~~~powershell
pyw -I -B .\view_catalog.py --vodka 'D:\Example\Vodka' --ru
~~~

When the game is closed, the window lists designs in the selected export as **On disk**. Load a save anywhere, switch to this window and press **F5** for a fresh read of the catalogue. A registered row requires all expected feature IDs in order and the correct product and shop links. A failed check clears the earlier result. **Esc** closes the window. No process is kept in the background.

В окне **На диске** означает, что редактор подготовил работу. После загрузки сохранения нажми **F5**. Надпись **В каталоге игры** означает, что в текущем сеансе найдены нужные записи и связи. Рисунок, цену и наличие раздела в конкретной мастерской проверь в самой игре.

### Command line

Export the cards, restart Vodka and load a save. The active generation is fixed at startup. From this directory, pass the path to your running copy of `vodka.exe` or its containing folder.

```powershell
.\Check-VinylCatalog.ps1 -Vodka .\Vodka
.\Check-VinylCatalog.ps1 -Vodka .\Vodka\vodka.exe -Json
```

The checker reads the PID from `mods\VinylStudio\native-session.log` and verifies the executable path before reading the game catalog. It looks for the current `logs\launcher.log` or a single matching isolated run in `Sessions\*\logs` beside the executable. It never enumerates processes, starts the game, sends input, loads another mod or writes a report to disk.

For redirected output, pass `-Log` with that launch's Vodka log. You can also use the game PID from Task Manager → Details.

```powershell
.\Check-VinylCatalog.ps1 -ProcessId 12345 -Log .\logs\launcher.log
```

Use `-Library` to select the directory containing `native.txt` next to the loaded `VinylStudio.asi`. Use `-Python` to select a Python executable.

## Reading the result

| Exit | Result | Meaning |
| --- | --- | --- |
| 0 | registered | Expected product and vehicle links, feature IDs, shop flags and price variants were found. |
| 2 | mismatch | A new card has missing or inconsistent data. Inspect the reported item and MID. |
| 3 | inconclusive | Check the PID, log, export and version. Retry after loading a save. Stock mismatches also prevent a pass. |

The checker verifies the active generation, manifest, and fragment headers and trailers. It identifies products by reserved token and derives each project's ordered feature IDs from its ID, vehicle code and token using the exporter's BLAKE3 naming rule. Stock counts cover the known vehicle references in the bundled table.

The viewer and command line use `manifest.json` to check each card separately. Current exports (`nativeVersion: 1`) require the primary and diffuse IDs. A solid spoiler in `works[].parts` also requires the route and paint IDs, in that order. The checker derives these two IDs from the spoiler group and the card's reserved MID. The `dominator7` splitter uses the body atlas and adds no links. Missing, extra or reordered links fail the check.

Omit `-FeatureCount` for mixed sets. An older card with neither `nativeVersion` nor `parts` can have one or two links. For those cards, a missing diffuse link is indistinguishable from an intentional single link. If you know every card should have the same count, use `-FeatureCount 1`, `2` or `4` to enforce an additional constraint. It cannot relax the manifest checks.

JSON includes `feature_counts` overall and per vehicle. `single`, `paired`, `quadruple` and `other` count cards by observed length. `links` counts all observed links. `matches` counts cards whose feature IDs, order and required length match. Each card includes `features` in observed order, derived `feature_keys`, `feature_count` and `features_valid`.

This checks registration. Texture appearance, displayed prices, visible rows, purchase, repaint and persistence after reload still need in-game verification in **Customizable Liveries**.

Run offline tests with `py -I -B -m unittest discover -s . -v`. A source checkout also checks the bundled references against `Native/card.rs` and `Native/vehicles.json`.
