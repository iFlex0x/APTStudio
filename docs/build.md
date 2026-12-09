# Build and CLI guide

## Build

Install .NET SDK 10.0.400 or a later patch in the same feature band, as
specified by [`global.json`](../global.json). From the source directory:

```powershell
dotnet restore APTStudio.slnx --locked-mode
dotnet build APTStudio.slnx -c Release --no-restore
```

The desktop executable is
`src/AptStudio.Desktop/bin/Release/net10.0-windows/AptStudio.Desktop.exe`.
The CLI is `src/AptStudio.Cli/bin/Release/net10.0/aptstudio.exe`.

To create framework-dependent application folders, run:

```powershell
dotnet publish src/AptStudio.Desktop -c Release --no-restore -o artifacts/desktop
dotnet publish src/AptStudio.Cli -c Release --no-restore -o artifacts/cli
```

The desktop application requires the .NET 10 Desktop Runtime. The CLI requires
the .NET 10 Runtime. See [NOTICE](../NOTICE) and
[third-party notices](../THIRD-PARTY-NOTICES.md) when redistributing binaries.

## CLI behavior

Run `aptstudio` without arguments to list commands. Texture and asset names are
64-bit hexadecimal hashes; `audioconvert` takes a 32-bit hexadecimal media ID.
An optional `0x` prefix is accepted.

Whole-game DPC discovery requires `DATAS`, `FONT` and `LEVELS`, and also scans
`RTC` and `RTE` when present. Missing required roots and unreadable archives can
leave an incomplete catalog. Commands such as `assets` report that condition on
stderr and return 2 even when some results are available. Invalid arguments
return 1. `scan` checks external row extents against `DATAS/COMMON.DPC`; a
same-named archive in another folder is a different file.

Texture `export` resolves external rows to their bodies in `COMMON.DPC`. Where
a command requires a unique body, byte-identical copies are equivalent and
conflicting bodies are reported instead of selected by directory order. A
catalog or occurrence failure can produce exit 2 alongside useful output.
`mesh` reports bounds across the complete indexed surface.

`exportmodel <gameRoot> <mesh|skin> <nameHash> <geometry|textured|rigged|rigged-textured> <output.glb>`
writes glTF 2.0 binary models:

- `geometry` writes positions, indices and normals.
- `textured` adds UVs, materials and embedded mip-0 textures.
- `rigged` adds skin weights and joints.
- `rigged-textured` combines both.

A standalone mesh is rigged only when exactly one skin-part
binding exists. A skin without a skeleton can be exported as `geometry` or
`textured`; a `rigged` request is refused rather than replaced with a static
pose. Multi-draw material order for a standalone mesh is taken from a unique
skin-part packet sequence. Incompatible bindings across skin occurrences are
reported as ambiguous. A standalone rig is refused if skin-link discovery is
incomplete. Missing parts, unresolved materials, undecodable textures and
ambiguous bindings are reported on stderr.

Exit 0 means the requested export was complete. Exit 2 means the export was
partial or a catalog or occurrence failure was reported. Exit 1 means invalid
arguments or no matching asset. See the
[format notes](formats.md#gltfglb-export) for axis, winding, material and skin
conventions.

`audioconvert` matches the pack name without its `.PC.PCK` or `.PCK` suffix and
treats repeated references to the same pack, offset and length as one extent.
If multiple extents match or the soundbank catalog is incomplete, it reports the
problem, returns 2 and leaves the destination unchanged.

`export`, `exportmodel` and `audioconvert` refuse an existing destination
without `--overwrite`. Put the flag last for `export` and `audioconvert`. A
collision or write failure returns 2.

Export destinations must be outside the game folder. The check runs before
temporary-file creation and again before publication by rename. It resolves
reparse points and refuses unverifiable paths, including unsupported device
paths. This is a path check: 8.3 names, SUBST and volume aliases, UNC/DFS names
and hard links are not compared by filesystem identity.

## Desktop search

Use `Ctrl+F` to focus search. Results update after a short pause; Enter submits
immediately.

Search accepts a full hexadecimal hash with or without `0x`, an unsigned
decimal hash, or a bff filename such as `2568786561783138114.Skin_Z`. A bff
filename restricts the result to its class. A bare 16-digit number checks both
its decimal and hexadecimal values. Short hexadecimal fragments match within
hexadecimal hashes; prefix an all-digit fragment with `0x` for the same
behavior.

Material codes match case-insensitively, including fragments such as `eye` and
`cornea`. Results can include materials with the code, textures named in their
slots, meshes that reference those materials and skins linked to those meshes
when the references agree. Category and archive filters apply to the result
rows. The first material-code search builds a relationship index in the
background and updates the results when it is ready.

## Desktop model export

Use **Export mesh...** or **Export whole skin...** in the model inspector, or
**Export > Current asset** (`Ctrl+E`). A standalone mesh exports only that mesh;
a composite skin exports its available parts together in one GLB. Select
multiple mesh or skin rows and use **Export > Selected assets**
(`Ctrl+Shift+E`) to write one GLB per row.

Choose geometry only, textured, rigged, or rigged and textured. Textured modes
embed full-resolution mip-0 base color and supported material maps. Choose
**Include auxiliary effect geometry** to keep geometry matched by the
[auxiliary overlay rule](formats.md#material-bindings), or pass
`--include-auxiliary` in the CLI. In textured modes, **Save separate material
texture files** (`--textures` in the CLI) writes a sibling `_textures` folder
with individual resolved material inputs. The GLB already embeds its supported
material textures; the separate files are optional.

Choose a filename for one model or a folder for a batch, outside the game
folder. Single-file replacement asks for confirmation; batches use new names
when a name is already taken. Press `Esc` or use **Export > Cancel running
export** to stop pending work. Already exported files are kept. The results
identify complete files, partial files, failures, and models left unwritten by
cancellation.

## Desktop diagnostics

Settings and caches live under `%LOCALAPPDATA%\APTStudio`. Malformed settings
are preserved beside the original file when they can be quarantined.

```powershell
AptStudio.Desktop.exe --poseshot pose.png --game "<game-folder>" --skin "<hash>"
```

This captures a diagnostic skin pose with a `.log` sidecar. The older `--shot`,
`--skeletonshot` and `--animskinshot` switches are not supported.
