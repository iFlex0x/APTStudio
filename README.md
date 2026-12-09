<p align="center">
  <img src="assets/aptstudio.svg" alt="APTStudio emblem" width="220">
</p>

APTStudio is a Windows asset browser for **Resonance: A Plague Tale Legacy**
(build 1.3.0.0). Browse individual archives or search across the game, inspect
assets, and follow relationships between them.

APTStudio is an unofficial community tool, not affiliated with Asobo Studio or
Focus Entertainment. It ships no game assets; you need your own copy of the
game.

## Features

- **Textures:** preview flat, single-surface BC1, BC3, BC4, BC5, BC6H, BC7 and
  R16 textures by mip and channel. Preview the recognized opaque-white neutral
  bitmap and export individual textures or batches as PNG.
- **Models:** rotate, pan and zoom mesh and bind-pose skin previews. Browse
  skin parts and skeletons, or export standalone meshes and composite skins
  as geometry-only, textured, rigged or rigged-and-textured GLB.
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
`Ctrl+F` focuses search. Results update as you type, and Enter runs the search
immediately. The search keeps your caret and selection while results update.
Search by hex hash, unsigned decimal hash, or a bff filename such as
`2568786561783138114.Skin_Z`. Try `eye`, `CODE_EYE`, `cornea` or `CODE_DIFFUSE`
to find material references across materials, textures, meshes and skins.

`Ctrl+O` opens a game, `F5` rescans, `Ctrl+E` exports the current asset and
`Ctrl+Shift+E` exports selected textures, audio or models.

## CLI

```powershell
dotnet run --project src/AptStudio.Cli -c Release --no-build -- assets "<game-folder>"
dotnet run --project src/AptStudio.Cli -c Release --no-build -- materials "<game-folder>" --rebuild
dotnet run --project src/AptStudio.Cli -c Release --no-build -- export "<game-folder>" 6B6CD7B43802AB3F texture.png
dotnet run --project src/AptStudio.Cli -c Release --no-build -- exportmodel "<game-folder>" mesh 5E3D8F6DD0B96E7C geometry model.glb
dotnet run --project src/AptStudio.Cli -c Release --no-build -- exportmodel "<game-folder>" skin 1A7085B8653C17DB rigged-textured character.glb --textures
dotnet run --project src/AptStudio.Cli -c Release --no-build -- exportmodel "<game-folder>" skin 1A7085B8653C17DB rigged-textured character-aux.glb --include-auxiliary --textures
```

Export modes are `geometry`, `textured`, `rigged` and `rigged-textured`.
`rigged` modes refuse to guess a skeleton; a standalone mesh is rigged only when
exactly one authoritative skin-part binding exists. `--textures` writes every
resolved material slot beside the GLB; `--include-auxiliary` keeps effect
overlays and their raw vertex attributes. Add `--overwrite` to
`export`, `exportmodel` or `audioconvert` to replace an existing output. See the
[CLI and build guide](docs/build.md) for exit codes and output locations.
`audioconvert` requires one unambiguous media extent in a complete soundbank
catalog.

## Limitations

Texture previews exclude volume, cube, multi-surface and unverified linear
layouts (`0x11`, `0x15`, `0x19`). Model previews use only material slot 0 for
base color and exclude BC4, BC5, BC6H and R16 from that slot. The measured
`CODE_CORNEA` eye overlay is omitted from the opaque preview; a skin part with
the neutral-white bitmap and a measured control-mask `+28..31` attribute is
classified heuristically as an auxiliary effect overlay and omitted from the
visible-model preview and export. Arbitrary vertex colors and sentinel-white
parts are kept.
The stored attribute is preserved for `--include-auxiliary` (complete source
geometry) as `_APT_VERTEX_COLOR`, not as automatic base color. Textures outside
the 32 MiB model-preview residency budget are reported and omitted.

Animation inspection shows clip metadata and the bind pose. Skin matches
are heuristic, and decoded packed rotations are diagnostic output. Animated
deformation, root motion and frame-table playback are unsupported. See the
[animation format notes](docs/formats.md#animations) for the layouts and
sampler comparisons.

Desktop export and `exportmodel` write geometry-only, textured, rigged and
rigged-textured GLB models with part boundaries, skin weights and bind
transforms. Textured modes include slot-0 base color, normal maps, packed
metallic-roughness, emissive/occlusion where established, alpha for measured
families, generated tangents and resolved auxiliary slots. `--textures` writes
resolved slot textures for the exported draws at full resolution beside the GLB.
BC6H sidecars are tone-mapped displays. `--include-auxiliary` keeps the classified
overlays with their raw attributes and textures. Rigged modes
require an authoritative skeleton and never fall back to a static pose.
Standalone multi-draw material order is taken from a unique skin-part packet
binding; conflicting bindings are reported as ambiguous. Standalone rigged
export also requires complete skin-link discovery. Animation export, morph
targets, raw object extraction, localization tables, videos outside archives and
Requiem support are not implemented.

Game files are opened read-only. Export and cache destinations resolving inside
the selected game folder are refused, and an unverifiable destination is treated
the same way. This path-based protection cannot establish file identity across
all filesystem aliases or prevent every concurrent path replacement.

## Documentation

- [Build, CLI behavior and diagnostics](docs/build.md)
- [Model export Core API](docs/model-export.md)
- [Parsed formats and research limits](docs/formats.md)
- [Technical references](docs/references.md)

## License

GPL-3.0-or-later. See [LICENSE](LICENSE), [NOTICE](NOTICE) and
[third-party notices](THIRD-PARTY-NOTICES.md).
