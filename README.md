<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/aptstudio-logo-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="assets/aptstudio-logo-light.svg">
    <img src="assets/aptstudio-logo-dark.svg" alt="APTStudio" width="440">
  </picture>
</p>

APTStudio is a Windows asset browser for **Resonance: A Plague Tale Legacy**
(build 1.3.0.0). Browse individual archives or search across the game, inspect
assets, and follow relationships between them.

## Features

- **Textures:** preview BC1, BC3 and BC7 textures by mip and channel; export
  individual textures or batches as PNG.
- **Geometry:** inspect meshes in 3D, browse skin parts and pose explicitly
  bound skins. Skeletons include a searchable bone table and bind-pose view.
- **Materials:** inspect texture slots and follow material, mesh, skin and
  skeleton relationships. Unverified texture bindings remain shaded.
- **Animations:** inspect headers, indexed clips and possible skin matches.
- **Audio:** browse Wwise audio by pack or language, play clips and export
  Ogg Vorbis.

## Build and run

Requires Windows and the .NET 10 SDK (see [global.json](global.json)).

```powershell
dotnet build APTStudio.slnx -c Release
dotnet test APTStudio.slnx -c Release
dotnet run --project src/AptStudio.Desktop -c Release
```

Open the folder containing `Resonance.exe`, or pass `--game "<game-folder>"`
when launching the Desktop executable. Settings and caches are stored under
`%LOCALAPPDATA%\APTStudio`.

`Ctrl+O` opens a game, `F5` rescans and `Ctrl+E` exports selected textures.
The toolbar arrows and mouse side buttons navigate asset history.

## CLI

```powershell
dotnet run --project src/AptStudio.Cli -- assets "<game-folder>"
dotnet run --project src/AptStudio.Cli -- materials "<game-folder>" --rebuild
dotnet run --project src/AptStudio.Cli -- export "<game-folder>" 6B6CD7B43802AB3F eye.png
```

Run `aptstudio` without arguments for the command list. Body-specific commands
report unavailable physical bodies on stderr and exit with code 2; missing
or invalid arguments exit 1. When multiple occurrences exist, available
rows can still be processed, with exit 2 if any requested body is unavailable.

## Limitations

Other texture formats and multi-surface textures may be listed without a
preview. Packed rotation and frame-table animation playback are unsupported;
translations and root motion are not applied. Animation skin matches are
heuristic, not a verified rig fit.

Raw object extraction, mesh/skin/skeleton/material/animation export, portable
or rigged model export, localization tables, videos outside archives and
Requiem support are not implemented.

Game files are opened read-only. Export destinations resolving inside the
selected game folder are refused. This path-based protection cannot establish
file identity across all filesystem aliases or prevent every concurrent path
replacement.

## Developer documentation

- [Parsed formats and research limitations](docs/formats.md)
- [Build, diagnostics and release checks](docs/release.md)

## License

GPL-3.0-or-later. See [LICENSE](LICENSE).

Format knowledge cross-checked against bff by widberg. Dependency credits
and license notices are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
