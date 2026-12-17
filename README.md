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
- Drag a selected layer with the left mouse button. Orbit with the right button, zoom with the wheel and pan with the middle button. **F** frames the car. **F1** includes template export.
- **Ctrl+S** saves a project, **Ctrl+Shift+S** makes an independent copy and **Ctrl+E** exports a transparent PNG. The project embeds your image layers. It never includes a vehicle mesh.
- Previews approximate wheels, lighting and glass. Additional tuning parts can differ. The catalogue currently references 147 vehicles from a specific resource layout.

## Publishing

**Publishing requires a compatible Vinyl Studio reader in Vodka.** Choosing a folder does not install a launcher. A stock launcher that lacks this reader will ignore the overlay files. The editor package contains no game, launcher or third-party mods.

The original compatibility mode borrows an existing Customizable Liveries slot. This changes the artwork wherever that slot is shown and preserves its stock title, price, icon and ownership. Published designs live under `mods/VinylStudio` in the selected launcher. Restart the game to mount a new generation. Look under **Vice Vinyl → Appearance → Customizable Liveries**. Check the preview before purchasing. Removing a design restores the original art and does not refund a purchase.

Up to 16 projects can be active at once. The library keeps one previous generation. Keep your own project files too. The editor verifies the generated overlays before activating them. Offline checks cover archive structure, export and readback. In-game purchase and repaint behaviour still require verification.

## Data

The repository contains editor code, build scripts and a compatibility index of identifiers. No extracted meshes, dictionaries, textures, game executables, saves or personal projects are distributed. The native reader uses a pinned [OpenRage revision](https://github.com/ragetools/openrage/tree/5f5c0d5dd4e38c6938434a289377b9694ededafc). See [third-party notices](ThirdParty.txt) and the [OpenRage license](Docs/OpenRage-LICENSE.txt).
