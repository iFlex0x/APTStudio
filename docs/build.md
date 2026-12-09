# Windows build and CLI guide

Install .NET SDK 10.0.400 or a later patch in the same feature band, as specified
by [`global.json`](../global.json). From the source directory:

```powershell
dotnet restore APTStudio.slnx --locked-mode
dotnet build APTStudio.slnx -c Release --no-restore
```

The GUI executable is `src/AptStudio.Desktop/bin/Release/net10.0-windows/AptStudio.Desktop.exe`.
The CLI is `src/AptStudio.Cli/bin/Release/net10.0/aptstudio.exe`.

To create framework-dependent application folders, run these commands after
restoring. Keep each executable with the other files in its output directory.

```powershell
dotnet publish src/AptStudio.Desktop -c Release --no-restore -o artifacts/desktop
dotnet publish src/AptStudio.Cli -c Release --no-restore -o artifacts/cli
```

The published GUI requires the .NET 10 Desktop Runtime. The CLI requires the
.NET 10 Runtime. See [NOTICE](../NOTICE) and
[third-party notices](../THIRD-PARTY-NOTICES.md) when redistributing binaries.

## CLI behavior

Run `aptstudio` without arguments to list commands. Texture and asset names
are 64-bit hexadecimal hashes; `audioconvert` takes a 32-bit hexadecimal
media ID. An optional `0x` prefix is accepted.

Whole-game DPC discovery requires `DATAS`, `FONT` and `LEVELS`, and also scans
`RTC` and `RTE` when present. Missing required roots and unreadable archives
can leave an incomplete catalog. Commands such as `assets` report it on stderr
and return 2, even if they can list some results. Invalid arguments return 1.
`scan` checks external row extents against `DATAS/COMMON.DPC`; a
same-named archive in another folder is a different file.

Texture `export` resolves external rows to their bodies in `COMMON.DPC`.
Where a command requires a unique body, byte-identical copies are equivalent
and conflicting usable bodies are reported instead of picked by directory
order. A catalog or occurrence failure can produce exit 2 alongside useful
output. `mesh` reports bounds across the entire indexed surface.

`exportmodel <gameRoot> <mesh|skin> <nameHash> <geometry|textured|rigged|rigged-textured> <output.glb>`
writes glTF 2.0 binary models. `geometry` writes positions, indices and normals;
`textured` adds UVs, materials and embedded mip-0 textures; `rigged` adds skin
weights and joints; `rigged-textured` combines both. A standalone mesh is rigged
only when exactly one authoritative skin-part binding exists. A skin without a
skeleton can be exported as `geometry` or `textured`, but a `rigged` request is
refused rather than silently replaced by a static pose. Standalone multi-draw
material order uses a unique skin-part packet sequence; incompatible bindings
across skin archive occurrences are reported as ambiguous. A standalone rig
is refused if skin-link discovery is incomplete. Missing parts, unresolved
materials, undecodable textures and ambiguous bindings are reported on stderr.
Exit 0 means the requested export was complete, exit 2 means a partial or reported export (or a
catalog/occurrence failure), and exit 1 means invalid arguments or no matching
asset. See the [format notes](formats.md#gltfglb-export) for the axis, winding,
material and skin conventions.

`audioconvert` matches the pack name without its `.PC.PCK` or `.PCK` suffix
and treats repeated references to the same pack, offset and length as one
extent. If multiple extents match or the soundbank catalog is incomplete,
it reports the problem, returns 2 and leaves the destination alone.

`export`, `exportmodel` and `audioconvert` refuse an existing destination without
`--overwrite`. Put the flag last for `export` and `audioconvert`. A collision
or write failure returns 2.

Export destinations must be outside the game folder. The check runs before
temporary-file creation and again before publication by rename. It resolves
reparse points and refuses unverifiable paths, including unsupported device
paths. A final file link cannot place the temporary file inside the game,
even if the link points outside. This is a path check: 8.3 names, SUBST and volume
aliases, UNC/DFS names and hard links are not compared by filesystem identity.
It cannot see a directory replacement after the final check.

## Desktop search

Use `Ctrl+F` to focus Archive Explorer search. Typing updates the results after
a short pause; Enter submits immediately without moving keyboard focus.

Search accepts a full hexadecimal hash (with or without `0x`), an unsigned
decimal hash, or a bff filename such as `2568786561783138114.Skin_Z`. A bff
filename restricts the result to its class. A bare 16-digit number checks both
its decimal and hexadecimal values. Short hexadecimal fragments still work;
prefix an all-digit fragment with `0x` to search within hexadecimal hashes.

Material codes match case-insensitively, including fragments such as `eye` and
`cornea`. Results can include materials with the code, textures named in their
slots, meshes that reference those materials and composite skins linked to
those meshes when the references agree. These matches describe relationships;
the rows still show their original archive and hash. Category and archive
filters apply to the result rows. The first material-code search builds a
relationship index in the background and updates the results when it is ready.

## Desktop model export

Use **Export mesh…** or **Export whole skin…** in the model inspector, or
**Export > Current asset** (`Ctrl+E`). A standalone mesh exports only that mesh;
a composite skin exports its available parts together into one GLB.
Select multiple mesh or skin rows and use **Export > Selected assets**
(`Ctrl+Shift+E`) to write one GLB per row.

Choose geometry only, textured, rigged, or rigged and textured. Textured modes
embed full-resolution mip-0 base color and supported material maps. Choose
**Include auxiliary effect geometry** to keep geometry matched by the
[auxiliary heuristic](formats.md#material-bindings), or pass `--include-auxiliary`
in the CLI. In textured modes, **Save separate material texture files**
(`--textures` in the CLI) additionally writes a sibling `_textures` folder with
individual resolved material inputs for manual use. The GLB already embeds its
supported material textures; the separate files are not required for the model
to render. Rigged modes require authoritative weights and a skeleton. If the
rig cannot be established, that file fails instead of writing static geometry.

Choose a filename for one model or a folder for a batch, outside the game
folder. Single-file replacement asks for confirmation; batches use new names
when there is a collision. Press `Esc` or use **Export > Cancel running export**
to stop pending work. Already exported files are kept. The results identify
complete files, partial files, failures, and any models left unwritten by
cancellation.

## Desktop diagnostics

Settings and caches live under `%LOCALAPPDATA%\APTStudio`. Malformed settings
are preserved beside the original file if they can be quarantined.

```powershell
AptStudio.Desktop.exe --poseshot pose.png --game "<game-folder>" --skin "<hash>"
```

This captures a diagnostic skin pose, with a `.log` sidecar. The older
`--shot`, `--skeletonshot` and `--animskinshot` switches are unsupported.
