<p align="center">
  <img src="assets/aptstudio.svg" alt="APTStudio emblem" width="220">
</p>

APTStudio is a Windows asset browser for **Resonance: A Plague Tale Legacy**
(1.3.0.0). It indexes the game's DPC archives and lets you inspect textures,
meshes, materials, skins, skeletons, animations and Wwise audio. It can also
export textures, audio and glTF models.

APTStudio is an unofficial community tool, not affiliated with Asobo Studio or
Focus Entertainment. It ships no game assets; you need your own copy of the
game.

## Features

- **Textures:** preview flat BC1, BC3, BC4, BC5, BC6H, BC7 and R16 textures,
  inspect mips and channels, and export PNG files individually or in batches.
- **Models:** preview meshes and bind-pose skins, inspect skin parts and
  skeletons, and export GLB models.
- **Materials:** inspect material slots, preview resolved slot textures, browse
  thumbnails and follow material, mesh, skin and skeleton relationships.
- **Animations:** inspect clip metadata and possible skin matches. The
  inspector shows the bind pose and can decode packed rotations for
  diagnostic inspection; animated deformation is not supported.
- **Audio:** browse Wwise audio by pack and language, play supported Vorbis
  media in the inspector, and export it as Ogg Vorbis.

## Requirements

The desktop application requires Windows and the .NET 10 Desktop Runtime. The
CLI requires the .NET 10 Runtime. Building from source requires the .NET 10 SDK
specified by [global.json](global.json).

## Build and run

```powershell
dotnet restore APTStudio.slnx --locked-mode
dotnet build APTStudio.slnx -c Release --no-restore
dotnet run --project src/AptStudio.Desktop -c Release --no-build
```

Use **File > Open game folder** and select the folder containing `Resonance.exe`,
or start the application with `--game "<game-folder>"`. Settings and caches are
stored under `%LOCALAPPDATA%\APTStudio`.

## Using the browser

The browser opens with **All types**. The archive tree lists the game's
archives, and the search box filters across the loaded catalog. Double-click a
related asset to open its occurrence, and use `Alt+Left` / `Alt+Right` or the
Back and Forward commands to move through the browse history.

Search accepts a 64-bit hexadecimal hash, an unsigned decimal hash, or a bff
filename such as `2568786561783138114.Skin_Z`. A bff filename limits the result
to its asset class. Material-code fragments such as `eye`, `CODE_EYE` or
`cornea` match related materials, textures, meshes and skins.

Keyboard shortcuts:

- `Ctrl+O` opens a game folder.
- `Ctrl+F` focuses search.
- `F5` rescans the game.
- `Ctrl+E` exports the current asset.
- `Ctrl+Shift+E` exports the selected textures, audio or models.

## Model export

Desktop export and the CLI write glTF 2.0 binary models in four modes:

- `geometry`: positions, normals and triangles.
- `textured`: adds UVs, materials and embedded textures.
- `rigged`: adds skeleton joints, skin weights and bind transforms.
- `rigged-textured`: combines textured and rigged output.

Rigged modes require a confirmed skeleton and skin weights. If the rig
cannot be established, the export fails instead of writing a static model.
Textured modes use slot 0 for base color and resolve the supported normal,
metallic-roughness, occlusion and emissive slots. `--textures` writes the
resolved slot textures beside the GLB. `--include-auxiliary` keeps effect
overlays that are otherwise omitted from the visible model.

## CLI

```powershell
dotnet run --project src/AptStudio.Cli -c Release --no-build -- assets "<game-folder>"
dotnet run --project src/AptStudio.Cli -c Release --no-build -- materials "<game-folder>" --rebuild
dotnet run --project src/AptStudio.Cli -c Release --no-build -- export "<game-folder>" 6B6CD7B43802AB3F texture.png
dotnet run --project src/AptStudio.Cli -c Release --no-build -- exportmodel "<game-folder>" mesh 5E3D8F6DD0B96E7C geometry model.glb
dotnet run --project src/AptStudio.Cli -c Release --no-build -- exportmodel "<game-folder>" skin 1A7085B8653C17DB rigged-textured character.glb --textures
```

Run `aptstudio` without arguments for the full command list. `export`,
`exportmodel` and `audioconvert` refuse to replace an existing file unless
`--overwrite` is provided. Export destinations inside the game folder are
refused.

Exit code 0 means the command completed. Exit code 2 means the result was
partial or the catalog was incomplete. Exit code 1 means invalid arguments or
no matching asset.

## Limitations

Texture previews exclude volume, cube, multi-surface and unsupported linear
layouts (`0x11`, `0x15`, `0x19`). Model previews use material slot 0 for base
color and exclude BC4, BC5, BC6H and R16 from that slot. Skin previews and
exports omit auxiliary effect overlays unless `--include-auxiliary` is used.
Textures outside the model preview's 32 MiB residency budget are reported and
omitted.

Animation inspection supports clip metadata, possible skin matching and
bind-pose display. Packed rotation decoding remains diagnostic. Animated
deformation, root motion, animation export, morph targets, raw object
extraction, localization tables, videos outside archives and Requiem are not
implemented.

Game files are opened read-only. Export and cache destinations that resolve
inside the selected game folder are refused.

## Documentation

- [Build and CLI guide](docs/build.md)
- [Model export API](docs/model-export.md)
- [Format notes](docs/formats.md)
- [Technical references](docs/references.md)

## License

GPL-3.0-or-later. See [LICENSE](LICENSE), [NOTICE](NOTICE) and
[third-party notices](THIRD-PARTY-NOTICES.md).
