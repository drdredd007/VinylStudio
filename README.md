# Vinyl Studio

[![Windows build](https://github.com/drdredd007/VinylStudio/actions/workflows/build.yml/badge.svg)](https://github.com/drdredd007/VinylStudio/actions/workflows/build.yml) · [Русский](README.ru.md) · [Body part compatibility](Docs/BodyParts.md) · [Build guide](BUILD.md)

Vinyl Studio is a Windows x64 livery editor. Design on a 3D vehicle from your own game installation, save an editable project and add it as a style in **Customizable Liveries**. Transparent areas let the body colour you choose in the workshop show through.

[Import artwork](#import-artwork) · [Find your livery in the game](#find-your-design-in-the-workshop) · [Keyboard and mouse](#controls) · [Update the editor](#update-the-editor) · [Troubleshooting](#troubleshooting)

## Quick start

Already using v1.3.0? Go to **Settings → Check for updates → Update and restart**. The new importer only needs an editor update. Keep your existing Vodka integration.

1. Download [Vinyl Studio v1.3.1 for Windows x64](https://github.com/drdredd007/VinylStudio/releases/download/v1.3.1/VinylStudio-v1.3.1-windows-x64.zip). If you are upgrading from v1.2.1, [back up your work](#what-to-keep) before continuing.
2. Extract the whole archive into a writable folder outside the game. Run **VinylStudio.exe** and choose your **Game** folder. For in-game use, also select the main **Vodka 0.7.2** folder.
3. With the game and launcher closed, click the Vodka indicator at the top right and choose **Install**. Existing users should [back up and migrate](#backup-and-migration) first.
4. Choose a car. Press **Ctrl+N**, give the project a name, add a stripe or text and press **Ctrl+S**. Try the [Comet Retro walkthrough](#make-a-comet-retro-livery) below.
5. Choose **Add to game → Build mod**. After **Mod ready**, launch the game through Vodka. Take that car to **Vice Auto Customs → Appearance → Customizable Liveries → Vinyl Studio**. Press **↑ / ↓** within the series to choose your design.

The [v1.3.1 release notes](https://github.com/drdredd007/VinylStudio/releases/tag/v1.3.1) cover image import and compatibility. The portable ZIP includes the .NET Desktop Runtime and image codecs. You can compare its SHA-256 with the [published checksum](https://github.com/drdredd007/VinylStudio/releases/download/v1.3.1/VinylStudio-v1.3.1-windows-x64.zip.sha256) before extracting it. Previous releases [v1.3.0](https://github.com/drdredd007/VinylStudio/releases/tag/v1.3.0) and [v1.2.1](https://github.com/drdredd007/VinylStudio/releases/tag/v1.2.1) remain available for rollback with a matching library backup.

## Set up the editor

The Windows package includes .NET. Keep **VinylBridge.exe** beside **VinylStudio.exe** and keep the rest of the extracted folder together. The game and launcher are separate installations.

![Game folder, optional Vodka folder and language selector](Docs/setup.png)

In **Connect your game**, choose English or Russian and use **Browse…** for each folder.

| Field | Folder to select |
| --- | --- |
| **Game folder** | The directory containing `levels.rpf`, `packs.rpf`, `data.rpf` and `game_scarlett_master.exe`. Its parent also works if the child folder is named `Game`. The editor checks for `data/ttdb/vehicles/ttdb_vehicles_loose_1_1.ttpf` as well. |
| **Vodka folder · Optional** | The main folder containing `vodka.exe` and `launcher-config.json`, outside `Game`. Check the suggested path if you have several installations. Clear it to work on projects and PNGs without Vodka. |

Click **Open editor**. Use the gear icon to reopen **Settings** and click **Apply** after changing the folders or language. Vehicle meshes, UVs and names come from your local installation. The editor never starts the game.

### Connect Vodka 0.7.2

1. If `launcher-config.json` is missing, open the Vodka launcher, select the same game directory, enable native mods and close the launcher so it saves the settings.
2. Close both the game and the launcher before changing the integration. In the top-right **Vodka** panel, check the paths and click **Install**. If it offers **Switch to ASI**, follow [Backup and migration](#backup-and-migration).
3. **ASI connected** confirms that the editor verified the installed `mods/VinylStudio.asi`. It cannot confirm which cards appear in a running game.

Vodka loads the ASI through its built-in mod support. The module supplies the additional catalogue records, labels and textures in memory during the session. A fresh install leaves the game archives, Vodka executables and launcher settings intact. Use the usual Vodka launcher. No second launcher, VISE or filesystem driver is required.

## Make a Comet Retro livery

Make **Harbour 27** from a blank project. You only need the built-in tools. The design has a diagonal rear band, a door number on each side and a stripe on the hood.

1. Click the vehicle name on the left, search for `cometretro` and choose **Select**. Look for the **1988 Pfister Comet**, which is a different car from the Comet S2. Press **Ctrl+N** to clear the sample while keeping the selected vehicle.
2. Enter **Harbour 27** in **Project name**. For a workshop card, use 1–64 characters and avoid `~`, `<`, `>` and `%`. The title is shared by the English and Russian catalogues. The optional description, up to 180 characters, appears in **My mods**.
3. Choose **Left** above the preview. Set **Body paint** to `#E7E8DE` for a light background. The project remembers this preview colour. You can pick a different paint in the game.
4. Add the layers in the order below. Each row is a new layer. Choose its **Projection** on the right, turn off **Lock aspect ratio** while entering width and height, and press **Enter** to apply a field. Enter numbers without units. X, Y, width and height are percentages and the angle is in degrees. Leave opacity at 100%.

| Add layer | Projection | X | Y | Width | Height | Angle | Colour |
| --- | --- | ---: | ---: | ---: | ---: | ---: | --- |
| **Stripe** | Wrap | 30 | 50 | 12 | 165 | -9 | `#E84030` |
| **Shapes → Ellipse** | Both sides | 55 | 62 | 9.6 | 35 | 0 | `#183642` |
| **Text** · enter `27` | Both sides | 55 | 62 | 6.8 | 18 | 0 | `#FAFAF2` |
| **Shapes → Rectangle** | Top | 50 | 15 | 8 | 32 | 0 | `#183642` |

5. On the text layer, keep **Readable on both sides** enabled. Switch between **Left**, **Right** and **Top**. If the number disappears behind its background, select the text and use **Move up** in the layer list.
6. Switch to **3D**, press **Q** to hide the green highlight and right-drag around the car. Check the edges of the band at the windows and seams. Press **Ctrl+S** and save `Harbour 27.vinyl`. You can now [add it to the game](#find-your-design-in-the-workshop) or try a matching spoiler.

![Harbour 27 in the 3D editor with the four layers and the hood stripe settings](Docs/harbour.png)

## Paint a fitted part

To keep both designs in the workshop, first [build the original mod](#find-your-design-in-the-workshop). Click **Save copy**, choose a new file name and set **Project name** to **Harbour 27 GT**. Editing the original project would update its existing card.

1. Open **Body parts** under the vehicle picker. Choose **Spoiler → 02 · Wide vented spoiler** on `cometretro`. Use **Focus part** to inspect the grille. Choosing another variant in the same group replaces the one in the preview.
2. Select **Solid**. Enter `#E84030`, choose a project swatch, or click **Sample from body** and then click the red band. The eyedropper samples the paint without lighting or reflections. The trim keeps its own finish.
3. Click **Done** and save the project. **Add to game** carries the part colour. In the workshop, fit the matching spoiler separately. The livery does not purchase, fit or swap body parts for you.

**Stock** keeps a part in the preview with its factory finish. **Remove from preview** removes it from the project. You can also create a spoiler-only design by starting with an empty body and choosing a supported **Solid** finish.

| Part | Export support |
| --- | --- |
| Comet Retro spoilers 01 and 02 | **Solid** exports as a separate colour. **Livery** shows a pattern in the editor only. |
| Dominator ASP splitter 01 (`dominator7`) | **Solid** and **Livery** both export on the UV atlas. For **Livery**, position artwork over the part using the body layers. |
| A variant labelled **preview** | Save the experiment as `.vinyl`. To export, choose **Stock**, remove the part or select a supported finish. |

See [all 99 solid-colour spoilers and the UV-mapped splitter](Docs/BodyParts.md). Available choices depend on your local files. The exporter checks the binding again when it builds the set.

## Save, export or add to the game

| Action | Result |
| --- | --- |
| **Save** · Ctrl+S | Writes an editable `.vinyl` with layers, embedded images, the preview paint and selected parts. The workshop stays as it was. |
| **Save copy** · Ctrl+Shift+S | Creates an independent project with a new ID and switches to that copy. Give it a distinct file name and check the new project title. Building it creates a separate card. |
| **PNG** · Ctrl+E | Exports a transparent 2048 × 2048 body atlas. It omits the preview paint, selection marks and separate spoiler colour. With only a solid spoiler there is no body PNG to write. |
| **Add to game → Build mod** | Builds a local set with the new design and your existing library. It includes a copy of each project and the shared data Vodka loads next time. |
| **Update mod** | Rebuilds the existing card for the same project and vehicle. Use **My mods → Edit** to reopen the published copy even if you moved the original file. |

To make a second card, use **Save copy** inside the editor. Duplicating the file in Explorer preserves the original project ID. Changing vehicles clears selected parts. Check layer placement and UV seams again on the new body.

## Find your design in the workshop

1. Choose **Add to game → Build mod** and wait for **Mod ready**. If the button is disabled, check the message below the layer properties and [connect Vodka](#connect-vodka-072) if needed.
2. Fully exit any running game and launch it through your usual Vodka launcher with native mods enabled. No changes are applied to a session that is already running.
3. Drive the matching vehicle to **Vice Auto Customs**. If you painted a part, fit the matching variant through the bodywork menu. Allow for the separate purchase of the part.
4. Open **Appearance → Customizable Liveries → Vinyl Studio**. The series can contain several designs. Use **↑ / ↓** to cycle through styles and check the project title and preview.
5. Check the displayed price and confirm the purchase using the shop prompt. The icon and standard price come from a stock template. The game may charge again when you return to an earlier design.
6. Try **Appearance → Respray**. A change to the base colour should show through the clear areas of your livery. An opaque layer covering the entire car will hide that effect.

**Wrong shop?** Vice Vinyl can omit **Customizable Liveries** for this same vehicle. Look for the Vinyl Studio series at **Vice Auto Customs**. The separate menus for unique liveries and stickers do not list this series.

## Editing reference

A camera button changes the view. **Projection** on the right chooses the surfaces that receive a layer. Select the layer before changing its projection.

| Projection | Use it for |
| --- | --- |
| **Both sides** | Matching door graphics. **Readable on both sides** keeps text and images legible across the car. **Flip** mirrors a layer. |
| **Left side** or **Right side** | One-sided decals or different graphics on each door. |
| **Top** | Upward-facing panels such as the hood and roof. |
| **Front** or **Rear** | Surfaces facing the nose or tail, such as a bumper. |
| **Wrap** | A band around the body. Check the roof, rear and both sides for unexpected coverage. |
| **UV atlas** | A flat texture made for this exact model. Press **F1 → UV template PNG** to get a guide. Add the finished PNG via **Image**, then choose **Fit to UV atlas**. |

Select **Shapes** for rectangles, ellipses, chevrons, stars and rings. Use the eye beside a layer to hide it and the layer arrows to change the stacking order. Use **My mods → Sample** to open the built-in **Apex 73** example with 11 editable layers.

### Import artwork

Use **v1.3.1 or later** for the expanded importer. Earlier versions accept PNG and JPEG.

Click **Image** to select one or several files, or drop them into the editor. Each file becomes a separate layer. If a file is missing from the picker, switch to **All files**. The editor checks the contents first, so an AVIF downloaded as `.png` can be used as it is. Keep the correct extension for formats with no identifying header, such as older TGA files.

- Common formats include PNG, JPEG, WebP, AVIF, GIF, BMP, TIFF, SVG, SVGZ, PSD, TGA, DDS, ICO, JPEG XL and JPEG 2000. HEIC and some camera formats can require additional Windows imaging codecs. Some containers and compression variants may be unsupported.
- Animation and multipage files use the first frame or page. Layered artwork is imported as a single image. Save a composite preview in PSD, Krita or OpenRaster files. Embed linked images in SVGs before importing. SVGs are rendered at up to 2048 pixels on their longest side.
- Images are embedded in the `.vinyl` project as PNG or JPEG. The original files stay untouched. You can reopen the project on another PC without the source images. For cutouts, use a source with transparency.
- Each input file can be up to 20 MB, 26 megapixels and 8192 pixels per side. Embedded images together can take up to 48 MB. If a file fails, other selected images still load. Export a flattened PNG with transparency from your graphics editor as a fallback.

### Controls

Finish typing in a field with **Enter** before using the single-key tools. For **W**, **R** and **T**, drag with the left mouse button. In **UV** view these tools work on UV layers.

| Input | Effect |
| --- | --- |
| **Q** | Hide the editing overlay. Click the body to select the top visible layer under the pointer. |
| **W** / **R** / **T** | Move / rotate / scale proportionally. Hold **Shift** while rotating for 15° steps. **Esc** cancels a drag. |
| **Arrow keys** / **Shift + arrows** | Nudge the selected layer by 0.1% / 1%. If you just used **Q**, press **W** first. |
| **Right-drag** / **wheel** / **middle-drag** | Orbit in 3D / zoom / pan. Press **F** to fit the vehicle at the current angle. |
| **Ctrl+N** / **Ctrl+O** | New project / open a `.vinyl` file. |
| **Ctrl+D** / **Delete** | Duplicate / delete the selected layer. |
| **Ctrl+Z** / **Ctrl+Y** or **Ctrl+Shift+Z** | Undo / redo. |
| **Ctrl+S** / **Ctrl+Shift+S** / **Ctrl+E** | Save / save copy / export PNG. |
| **F1** | Open help and export a UV template. |

## Update the editor

Vinyl Studio includes an updater starting with v1.3.0. If you use v1.2.1, first [download the Windows ZIP](#quick-start) and follow the [migration steps](#backup-and-migration). The updater looks for **stable GitHub Releases**. New commits, test artifacts and prereleases do not trigger it.

1. Click the gear icon. **Settings** shows your version. Click **Check for updates** to check now. **Check for updates at startup** is on by default. Change it and click **Apply** to save that preference. Background checks show a button in the bottom bar only when a newer stable build is available. You can keep editing offline.
2. Compare the installed and available versions. Click **What's new** to read the release notes. Close other copies of Vinyl Studio before proceeding.
3. Click **Update and restart**. If the editor asks about unsaved changes, choose **Yes** and save the project. Cancelling the prompt or the save dialog stops the update. Choosing **No** discards the unsaved changes on restart.
4. The editor downloads the Windows ZIP, checks SHA-256, verifies the package files and makes a backup. After restarting it reopens your saved project if the file is still available. You can cancel during the download or preparation.

Keep `VinylStudio.files.txt` with the app. It lists the files the updater owns. Your project folders, settings and Vodka library stay in place. The **Update** button in the **Vodka** panel is a separate action for the ASI. An editor update never installs that plugin automatically.

If a check fails, you can retry in **Settings**. If installation fails, the updater attempts to restore the previous build. Its files are in `VinylStudio-backup-…/previous` inside the editor folder. If recovery fails, close all copies and keep that backup and your projects before extracting a clean build. See [what to keep](#what-to-keep).

## Backup and migration

### What to keep

Close the editor, game and launcher before copying an installation. Save your working `.vinyl` files in a regular folder outside `Game` and the installed mod library. The default folder is **Projects** beside the editor, with **Documents/Vinyl Studio/Projects** as a fallback. Settings normally live in `%LOCALAPPDATA%/VinylStudio/settings.json`. If you use `settings.local.json` beside the editor, keep that file too.

Back up the **entire** `Vodka/mods/VinylStudio` folder, the matching `Vodka/mods/VinylStudio.asi` if installed, and `Vodka/launcher-config.json`. The library folder holds `card-ids.json`, the projects and compiled data in `sets`, and the active and previous selection files `native.txt` and `native.previous.txt`. Keep them together. Copying one `.vinyl` is enough to share an editable design. The recipient needs a compatible installation to build their own mod.

### Move from an older integration

1. Extract the v1.3.1 ZIP into a fresh folder. In **Settings**, choose the main Vodka folder. A legacy `CometCore` subfolder cannot host the new integration.
2. If offered, choose **Switch to ASI** in the Vodka panel. For a recognised VinylHost setup the editor backs up the launcher configuration and restores its executable path to `vodka.exe`. It disables the old set and keeps the source projects. The migration backups in `mods/VinylStudio` can include `launcher-config.before-native.json` and `legacy-active.txt`.
3. Open **My mods → Migrate designs** when offered. Earlier replacement designs become separate cards. Review their titles after migration. Purchases tied to the old product IDs do not transfer.
4. Restart the game through Vodka. Check each style in the workshop before discarding your backup.

### Remove or restore

- **My mods → Remove from mod** rebuilds the active set without that project. Your separately saved files remain available. Removing a design does not refund a purchase.
- **My mods → Restore set** swaps the active and previous sets when available. If the dialog says the previous selection is off, restoring it disables the library. Use the same command again to bring it back. Keep an independent backup for older versions.
- **Vodka → Disconnect** removes the managed ASI and keeps your designs. The old loader stays disabled. Restart the game after changing the active set or integration.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| The editor cannot find a file | Extract the whole archive. Check the game folder against the files listed in [setup](#set-up-the-editor). Change the game path first, then recheck the suggested Vodka path. |
| The Vodka panel says **Disabled** or **Check setup** | Check the 0.7.2 build, matching game paths, native mods setting, `LARP_NO_MODS=1` and a possible `mods/VinylStudio/disabled` marker. A second ASI in a higher-priority mod folder can conflict. The editor leaves unmanaged or modified plugins untouched. Back up and identify their owner before changing anything. |
| **ASI connected**, but no new style | Confirm **Mod ready**, restart through the selected Vodka installation and check the exact car, shop and series. Try **↑ / ↓**. Check `mods/VinylStudio/native-session.log` after launch if present. |
| The colour or lettering looks wrong | Check the layer’s projection, stacking order, opacity and **Readable on both sides**. Inspect the UV view for seams. Verify that the exact part variant is fitted in the shop. |
| PNG or mod export is blocked | Resolve any preview-only finish under **Body parts**. A project containing only a solid spoiler can go straight to **Add to game**. Check the workshop title and library limits as well. |
| A build fails | A failed build leaves the previous active set selected. Keep the error message, check the project and free space, and retry. The editor switches `mods/VinylStudio/native.txt` only after verifying the new set. |

### Limits and verification

- The catalogue covers 147 vehicles on the supported resource layout. The library allows 16 active designs and 46 reserved IDs. A project and vehicle pair keeps its ID after removal. Independent libraries sharing the same saves can reuse IDs. Some vehicles run out of space sooner.
- A project supports 80 layers and up to 48 MiB of embedded images. Each image can be up to 20 MiB, 26 megapixels and 8192 pixels on either axis. Projects with selected parts use format v2. Projects without parts keep v1.
- The editor’s `Cache/shop-v2` holds up to 96 MiB of compressed table data. It can be cleared with the editor closed. Leave the published library intact.

Offline checks cover local model data, export and catalogue links. Wheels, glass and lighting in the preview are approximate. The optional [read-only catalogue viewer](https://github.com/drdredd007/VinylStudio/blob/main/Scripts/Diagnostics/README.md) lists designs on disk. With a save loaded anywhere, press **F5 in the viewer** to check registration in the running game. Appearance, displayed price, purchase, repainting and persistence after reloading still require in-game checks. Vinyl Studio does not edit saves or grant purchases.

The editor reads local data with a pinned [OpenRage revision](https://github.com/ragetools/openrage/tree/5f5c0d5dd4e38c6938434a289377b9694ededafc). The distribution excludes extracted meshes, game textures, saves and personal projects. See [third-party notices](ThirdParty.txt) and the [OpenRage license](Docs/OpenRage-LICENSE.txt).
