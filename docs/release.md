# Build and release guide

## Development

Install .NET SDK 10.0.400 or a later patch in the same feature band, as
specified by `global.json`. Build and test on Windows:

```powershell
dotnet restore APTStudio.slnx
dotnet build APTStudio.slnx -c Release --no-restore
dotnet test APTStudio.slnx -c Release --no-build
```

The Desktop executable is under
`src/AptStudio.Desktop/bin/Release/net10.0-windows/`. The CLI executable is
under `src/AptStudio.Cli/bin/Release/net10.0/`.

The two Windows CI jobs build and test the solution and the Core project
independently. Both validate test results; the full solution job also audits
packages and publishes hashed artifacts. A passing local build does not
establish that hosted CI has passed. Core tests currently include
Windows-specific junction tests, so Linux execution is not verified.

Package references use exact direct versions, but transitive versions are not
locked. The package audit checks the resolved graph against current advisories:

```powershell
dotnet list APTStudio.slnx package --include-transitive --vulnerable --format json --no-restore
```

## Diagnostics

Set `APTSTUDIO_TIMING=1` to enable timing logs. The default location is the
user's temporary directory; `APTSTUDIO_TIMING_FILE` accepts an absolute path
outside the game folder. The log is rate limited, capped at 4 MiB and retains
one previous generation. Failures are reported through `System.Diagnostics.Trace`.

Settings and caches live under `%LOCALAPPDATA%\APTStudio`. Settings access
is coordinated by a per-file mutex within the Windows session. Malformed
settings are preserved beside the original file when quarantine succeeds;
a failed quarantine prevents the write.

The Desktop diagnostic command `--poseshot [output.png] --game "<game-folder>"
--skin <hash>` captures a skin pose. The retired `--shot`, `--skeletonshot`
and `--animskinshot` switches exit with code 2 when supplied as the first
argument, with a diagnostic on stderr (or an interactive dialog if stderr
is unavailable).

## Packaging

```powershell
dotnet restore APTStudio.slnx
dotnet build APTStudio.slnx -c Release --no-restore -p:ContinuousIntegrationBuild=true
dotnet test APTStudio.slnx -c Release --no-build
dotnet publish src/AptStudio.Desktop/AptStudio.Desktop.csproj -c Release --no-build -o artifacts/desktop
dotnet publish src/AptStudio.Cli/AptStudio.Cli.csproj -c Release --no-build -o artifacts/cli
pwsh ./scripts/stage-release.ps1 -ArtifactRoot artifacts
```

The outputs are framework-dependent, unsigned and have no installer. Desktop
requires the .NET 10 Desktop Runtime; CLI requires the .NET 10 Runtime.
The staging script copies license notices, records package versions, hashes and
license metadata, and produces `package-manifest.json` and `SHA256SUMS.txt`.
It does not publish or upload anything. Deterministic compiler options are
enabled, but identical outputs across different SDK patches and machines have
not been established. The package manifest is not a standard SBOM.

## Before distributing a release

The following checks are separate from automated tests:

| Area | Verification |
|---|---|
| GUI and DPI | Exercise archive switching, navigation, previews, animation, resizing, export cancellation and closing during background work. Repeat open/close at least 20 times and check handle and memory growth. |
| Audio | Exercise playback, seek, pause, rapid restarts, stop, device errors and disposal on actual WinMM hardware. |
| Game corpus | Preview and export representative supported assets; verify output independently where possible. Record load times and peak memory, with host and game-build details. |
| Filesystem | Verify read-only installation behavior, export collisions, cancellation cleanup and sharing-denied writes. Test path aliases and document limitations. |
| CI | Record actual workflow results and check branch protection before public release. |

Keep the exact commit/tree, SDK, build commands, test results and hashes with
the release artifacts. Generate an SPDX or CycloneDX SBOM from the resolved
dependency graph, retain package licenses and verify the notices.

APTStudio is GPL-3.0-or-later. A binary distribution must satisfy the applicable
corresponding-source requirements for the exact build, including relevant build
scripts and dependency information. Retain the source archive or applicable
source-availability record and its hash with the artifact.

The exact bff upstream revision and comparison scope remain unresolved.
Verify that provenance and any required permissions before distribution.
Only include screenshots and other media for which distribution rights are
established. These checks are release requirements, not legal clearance.

Physical GUI/DPI, audio-device, corpus, performance and hosted CI verification
remain separate activities; passing unit tests alone does not establish release
readiness.
