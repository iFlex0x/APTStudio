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

`audioconvert` matches the pack name without its `.PC.PCK` or `.PCK` suffix
and treats repeated references to the same pack, offset and length as one
extent. If multiple extents match or the soundbank catalog is incomplete,
it reports the problem, returns 2 and leaves the destination alone.

`export` and `audioconvert` refuse an existing destination unless
`--overwrite` is the last argument. A collision or write failure returns 2;
output is published only after the new file is written. Keep output outside
the game folder.

## Desktop diagnostics

Settings and caches live under `%LOCALAPPDATA%\APTStudio`. Malformed settings
are preserved beside the original file if they can be quarantined.

```powershell
AptStudio.Desktop.exe --poseshot pose.png --game "<game-folder>" --skin "<hash>"
```

This captures a diagnostic skin pose, with a `.log` sidecar. The older
`--shot`, `--skeletonshot` and `--animskinshot` switches are unsupported.
