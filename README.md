<p align="center">
  <img src="assets/aptstudio.svg" alt="APTStudio emblem" width="220">
</p>

APTStudio is a Windows asset browser for **Resonance: A Plague Tale Legacy**
(build 1.3.0.0). Browse individual archives or search across the game, inspect
assets, and follow relationships between them.

## Features

- **Textures:** preview flat, single-surface BC1, BC3, BC4, BC5, BC6H, BC7 and
  R16 textures by mip and channel. Preview the recognized opaque-white neutral
  bitmap and export individual textures or batches as PNG.
- **Geometry:** rotate, pan and zoom mesh and bind-pose skin previews. Browse
  skin parts and view skeletons with a searchable bone table.
- **Materials:** inspect texture slots, preview the resolved texture and export
  it without leaving the material, and browse material thumbnails. Follow
  material, mesh, skin and skeleton relationships; unverified texture bindings
  remain shaded.
- **Animations:** inspect clip metadata and possible skin matches, with
  format evidence in the Diagnostics tab.
- **Audio:** browse Wwise audio by pack or language. Double-click supported
  Vorbis media to play in the inspector, with pause, stop and a seekable
  timeline. Export supported media as Ogg Vorbis.

## Build and run

Requires Windows and the .NET 10 SDK (see [global.json](global.json)).

```powershell
dotnet restore APTStudio.slnx --locked-mode
dotnet build APTStudio.slnx -c Release --no-restore
dotnet run --project src/AptStudio.Desktop -c Release --no-build
```

Use **File > Open game folder** and select the folder containing `Resonance.exe`,
or launch `AptStudio.Desktop.exe --game "<game-folder>"`. Settings and caches
are stored under `%LOCALAPPDATA%\APTStudio`.

The browser opens in **All types**. Soundbank packs appear in the archive tree
while audio is indexed in the background. Catalog read failures are shown
alongside the results that could be loaded. Double-click an asset reference to
open its occurrence in the browser. The toolbar arrows, mouse Back/Forward
buttons or `Alt+Left`/`Alt+Right` return to the previous or next browse state.
In the texture gallery, use Ctrl-click to toggle items and Shift-click to select
a range.

`Ctrl+O` opens a game, `F5` rescans, `Ctrl+E` exports the current asset and
`Ctrl+Shift+E` exports selected textures or audio.

## CLI

```powershell
dotnet run --project src/AptStudio.Cli -c Release --no-build -- assets "<game-folder>"
dotnet run --project src/AptStudio.Cli -c Release --no-build -- materials "<game-folder>" --rebuild
dotnet run --project src/AptStudio.Cli -c Release --no-build -- export "<game-folder>" 6B6CD7B43802AB3F texture.png
```

Run `aptstudio` without arguments for the command list. Add `--overwrite` to
`export` or `audioconvert` to replace an existing output. See the
[CLI and build guide](docs/build.md) for exit codes and output locations.
`audioconvert` requires one unambiguous media extent in a complete soundbank
catalog.

## Limitations

Texture previews exclude volume, cube, multi-surface and unverified linear
layouts (`0x11`, `0x15`, `0x19`). Model previews use only material slot 0
for base color and exclude BC4, BC5, BC6H and R16 from that slot. Textures
outside the 32 MiB model-preview residency budget are reported and omitted.

Animation inspection shows clip metadata and the bind pose. Skin matches
are heuristic, and decoded packed rotations are diagnostic output. Animated
deformation, root motion and frame-table playback are unsupported. See the
[animation format notes](docs/formats.md#animations) for the layouts and
sampler comparisons.

Raw object extraction, mesh/skin/skeleton/material/animation export, portable
or rigged model export, localization tables, videos outside archives and
Requiem support are not implemented.

Game files are opened read-only. Export and cache destinations resolving inside
the selected game folder are refused, and an unverifiable destination is treated
the same way. This path-based protection cannot establish file identity across
all filesystem aliases or prevent every concurrent path replacement.

## Documentation

- [Build, CLI behavior and diagnostics](docs/build.md)
- [Parsed formats and research limits](docs/formats.md)
- [Technical references](docs/references.md)

## License

GPL-3.0-or-later. See [LICENSE](LICENSE), [NOTICE](NOTICE) and
[third-party notices](THIRD-PARTY-NOTICES.md).
