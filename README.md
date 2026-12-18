# Vinyl Studio

[![Windows build](https://github.com/drdredd007/VinylStudio/actions/workflows/build.yml/badge.svg)](https://github.com/drdredd007/VinylStudio/actions/workflows/build.yml) · [Русский](README.ru.md) · [Build guide](BUILD.md)

Vinyl Studio is a Windows x64 livery editor for a compatible local game installation. Compose decals on a 3D vehicle, save an editable project and bake a transparent 2048 × 2048 atlas. The preview paint stays separate from the artwork.

## Install

1. Download **VinylStudio-vX.Y.Z-windows-x64.zip** from [Releases](https://github.com/drdredd007/VinylStudio/releases). For development builds, sign in to GitHub and download **VinylStudio-windows-x64** from a successful [main run](https://github.com/drdredd007/VinylStudio/actions/workflows/build.yml?query=branch%3Amain).
2. Extract the entire folder to a writable location outside your game files. Run **VinylStudio.exe**. The Windows artifact includes .NET.
3. Choose the folder containing `levels.rpf` or its parent if the subfolder is called `Game`. Vinyl Studio reads the model, paint UVs and text directly from your installation. It never starts the game.
4. The Vodka folder is optional. Leave it empty for project editing and PNG export. Use the gear icon to change folders or language again. The editor, setup, export messages and in-game names support English and Russian. Your own project names and labels are preserved.

![Choose a game folder](Docs/setup.png)

## Design

- Pick a vehicle or search by its model code. Use the built-in **Apex 73** sample, or press **Ctrl+N** for a blank design.
- Stack text, images, stripes and shapes. Drag a PNG or JPEG onto the editor. Choose a surface, position, opacity, rotation and colour. Use the UV view for custom atlases.
- Choose a tool beside the car or press its key. **Q** hides the selection frame and highlight. Click the body to pick the top visible layer under the pointer without changing it.
- Left-drag to move (**W**), rotate (**R**) or scale proportionally (**T**). Hold Shift while rotating to snap to 15° increments. Esc cancels a drag. The green overlay appears only in the editor.
- Orbit with the right button, zoom with the wheel and pan with the middle button. The 3D view uses perspective and holds its framing as you rotate. Press **F** to fit the current angle. Use the orthographic side, top, front and rear views for alignment. **F1** includes template export. The UV view supports dragging, rotating and scaling UV layers.
- **Ctrl+S** saves a project, **Ctrl+Shift+S** makes an independent copy and **Ctrl+E** exports a transparent PNG. The project embeds your image layers. It never includes a vehicle mesh.
- Previews approximate wheels, lighting and glass. Additional tuning parts can differ. The catalogue currently references 147 vehicles from a specific resource layout.

## Publishing

### Connect Vodka

Choose the folder containing `vodka.exe` and `launcher-config.json`. Check the indicator in the top right. **Built in** or **Connected** in green means that separate cards are supported. **Built in · v1** in amber supports replacements only. For a standard build or a v1 upgrade, close Vodka and choose **Install**. With no Vodka folder selected, **Connect** opens folder selection.

- Standard Windows x64 builds need a launcher that exposes `paths.larpExe` and passes the usual `run` command, a matching game folder, and the [Dokan 2 x64 runtime](https://github.com/dokan-dev/dokany/releases/tag/v2.3.1.1000). The editor links to the official installer if required. Installing the driver may require administrator permission. The editor does not install drivers or start the game.
- The editor installs its embedded **VinylHost.exe** next to `vodka.exe`, backs up the settings in `mods/VinylStudio` and switches only the launcher’s core path. The original executable stays intact. Use the usual **Vodka launcher**. Starting the original core directly skips the integration.
- When a design is active, the runner exposes game assets to the original core through a temporary, local, read-only view. No duplicate game archive is created. Shader preparation and launches without active designs use the original folder. Set the library to disabled if a different mod requires writes to the game folder.
- Click the status to change folders or **Disconnect**. This restores the original core path and keeps your designs. Disconnect before upgrading Vodka, then reconnect if needed. Unknown cores, conflicting files and redirected install directories are left untouched. A green indicator confirms the integration was detected, not that an in-game purchase has been tested.

The package contains no game, launcher, system driver or personal mods.

### New cards (beta)

1. Choose **New card · beta** at the bottom right. The project name becomes the title in both English and Russian. Use up to 64 characters without `~`, `<`, `>` or `%`.
2. Select **Add to game → Build mod** and wait for verification. The game stays closed. At your next start, look under **Vice Vinyl → Appearance → Customizable Liveries**. The intended result is a separate item alongside the stock options, with the template's price and icon. The decal leaves uncovered paint areas transparent.
3. Edit the same project to keep its card ID. Use **Ctrl+Shift+S** to create another. Use **My mods** to remove a design or roll back one generation. Check the preview and displayed price before buying.

**Limits.** Up to 16 designs can be active. A specific model may run out of space sooner. The supported game layout has 46 candidate product IDs with no corresponding products in the checked tables. Each published project/vehicle pair keeps a reservation even after removal. Keep `mods/VinylStudio/card-ids.json` with the library when moving an installation. Other tools and unverified game versions may use these IDs differently. Do not mix independent libraries that use the same saves. No save data is edited. Offline verification covers the generated files. Menu visibility, purchase, ownership after reloading and repainting still need in-game testing.

### Compatibility mode

Choose a stock name in the card list to keep working with an old project. This mode borrows an existing Customizable Liveries slot. This changes the artwork wherever that slot is shown and preserves its stock title, price, icon and ownership. Published designs live under `mods/VinylStudio` in the selected launcher. Restart the game to mount a new generation. Look under **Vice Vinyl → Appearance → Customizable Liveries**. Check the preview before purchasing. Removing a design restores the original art and does not refund a purchase.

Existing projects keep their chosen card. A library containing any separate card needs the expanded reader. The editor verifies the generated overlays before activation. Keep your own project files too. The editor caches up to 96 MiB of compressed table data under `Cache/shop-v2` to speed up repeat exports.

## Data

The repository contains editor code, build scripts and a compatibility index of identifiers. No extracted meshes, dictionaries, textures, game executables, saves or personal projects are distributed. The native reader uses a pinned [OpenRage revision](https://github.com/ragetools/openrage/tree/5f5c0d5dd4e38c6938434a289377b9694ededafc). See [third-party notices](ThirdParty.txt) and the [OpenRage license](Docs/OpenRage-LICENSE.txt).
