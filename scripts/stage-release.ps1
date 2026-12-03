# Copyright (c) 2026 iFlex0x
# SPDX-License-Identifier: GPL-3.0-or-later

<#
.SYNOPSIS
Stages an already-published release artifact with notices and a deterministic
package manifest.

.DESCRIPTION
This does not build, publish, download, upload or distribute anything. Run it
after the CI publish steps have created artifacts/desktop and artifacts/cli. It
copies LICENSE and THIRD-PARTY-NOTICES.md into the artifact root, resolves the
direct and transitive package graph from obj/project.assets.json, records the
runtime DLLs that came from each package, and writes package-manifest.json plus
SHA256SUMS.txt. The output is a local evidence artifact, not a legal clearance.
#>
[CmdletBinding()]
param(
    [string]$ArtifactRoot = 'artifacts',
    [string]$RepoRoot = (Get-Location).Path
)

$ErrorActionPreference = 'Stop'
$repo = [System.IO.Path]::GetFullPath($RepoRoot)
$root = if ([System.IO.Path]::IsPathRooted($ArtifactRoot)) {
    [System.IO.Path]::GetFullPath($ArtifactRoot)
}
else {
    [System.IO.Path]::GetFullPath((Join-Path $repo $ArtifactRoot))
}
$projects = @(
    'src/AptStudio.Core/AptStudio.Core.csproj',
    'src/AptStudio.Desktop/AptStudio.Desktop.csproj',
    'src/AptStudio.Cli/AptStudio.Cli.csproj',
    'tests/AptStudio.Core.Tests/AptStudio.Core.Tests.csproj',
    'tests/AptStudio.Desktop.Tests/AptStudio.Desktop.Tests.csproj'
)
$runtimeProjects = @(
    'src/AptStudio.Core/AptStudio.Core.csproj',
    'src/AptStudio.Desktop/AptStudio.Desktop.csproj',
    'src/AptStudio.Cli/AptStudio.Cli.csproj'
)

function Write-Utf8([string]$path, [string]$text) {
    $parent = Split-Path -Parent $path
    if ($parent) { New-Item -ItemType Directory -Force $parent | Out-Null }
    [System.IO.File]::WriteAllText($path, $text, [System.Text.UTF8Encoding]::new($false))
}

function Get-Sha256([string]$path) {
    return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-Relative([string]$base, [string]$path) {
    return [System.IO.Path]::GetRelativePath($base, $path).Replace('\', '/')
}

if (-not (Test-Path -LiteralPath $root -PathType Container)) {
    throw "Artifact root not found: $root"
}
foreach ($name in @('desktop', 'cli')) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $name) -PathType Container)) {
        throw "Missing published output: $(Join-Path $root $name)"
    }
}

$assets = [System.Collections.Generic.List[object]]::new()
$packageMap = @{}
$directByProject = @{}
foreach ($project in $projects) {
    $projectPath = Join-Path $repo $project
    $assetsPath = Join-Path (Split-Path -Parent $projectPath) 'obj/project.assets.json'
    if (-not (Test-Path -LiteralPath $assetsPath -PathType Leaf)) {
        throw "Restore output not found for ${project}: $assetsPath. Run dotnet restore first."
    }
    $json = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json
    $assets.Add([ordered]@{
        project = $project
        path = Get-Relative $repo $assetsPath
        sha256 = Get-Sha256 $assetsPath
    })
    $projectName = [System.IO.Path]::GetFileNameWithoutExtension($project)
    $directByProject[$projectName] = @()

    $frameworkDependencies = @()
    foreach ($framework in $json.project.frameworks.PSObject.Properties) {
        foreach ($dependency in $framework.Value.dependencies.PSObject.Properties) {
            if ($dependency.Value.target -ne 'Package') { continue }
            $directByProject[$projectName] += $dependency.Name
            $frameworkDependencies += $dependency.Name
        }
    }
    $directByProject[$projectName] = @($directByProject[$projectName] | Sort-Object -Unique)

    $packageFolder = @($json.packageFolders.PSObject.Properties.Name |
        Where-Object { Test-Path -LiteralPath $_ -PathType Container } |
        Select-Object -First 1)
    if ($packageFolder.Count -eq 0) {
        throw "No package folder recorded by restore for $project"
    }
    $packageFolder = $packageFolder[0]

    foreach ($library in $json.libraries.PSObject.Properties) {
        if ($library.Value.type -ne 'package') { continue }
        $key = $library.Name
        $slash = $key.LastIndexOf('/')
        if ($slash -lt 1) { throw "Unexpected package library key: $key" }
        $id = $key.Substring(0, $slash)
        $version = $key.Substring($slash + 1)
        $mapKey = "$id|$version"
        if (-not $packageMap.ContainsKey($mapKey)) {
            $pkgDir = Join-Path $packageFolder $library.Value.path
            $nuspec = @(Get-ChildItem -LiteralPath $pkgDir -Filter '*.nuspec' -File | Select-Object -First 1)
            if ($nuspec.Count -eq 0) { throw "Package nuspec not found for $id $version" }
            $nuspecXml = [xml](Get-Content -LiteralPath $nuspec[0].FullName -Raw)
            $metadata = $nuspecXml.package.metadata
            $licenseExpression = ''
            $licenseFile = ''
            if ($null -ne $metadata.license) {
                if ($metadata.license.type -eq 'expression') { $licenseExpression = "$($metadata.license.'#text')".Trim() }
                elseif ($metadata.license.type -eq 'file') { $licenseFile = "$($metadata.license.'#text')".Trim() }
            }
            $nupkg = @(Get-ChildItem -LiteralPath $pkgDir -Filter '*.nupkg' -File | Select-Object -First 1)
            if ($nupkg.Count -eq 0) { throw "Package nupkg not found for $id $version" }
            $licenseFilePath = if ($licenseFile) { Join-Path $pkgDir $licenseFile } else { '' }
            $packageMap[$mapKey] = [ordered]@{
                id = $id
                version = $version
                direct_in = @()
                assets_projects = @()
                sha512 = "$($library.Value.sha512)"
                package_path = "$($library.Value.path)".Replace('\', '/')
                nupkg = $nupkg[0].Name
                nupkg_sha256 = Get-Sha256 $nupkg[0].FullName
                nupkg_size = $nupkg[0].Length
                license_expression = $licenseExpression
                license_file = $licenseFile.Replace('\', '/')
                license_file_sha256 = if ($licenseFilePath -and (Test-Path -LiteralPath $licenseFilePath -PathType Leaf)) { Get-Sha256 $licenseFilePath } else { '' }
                copyright = "$($metadata.copyright)".Trim()
                license_url = "$($metadata.licenseUrl)".Trim()
                runtime_files = @()
            }
        }
        $entry = $packageMap[$mapKey]
        $entry.assets_projects = @($entry.assets_projects + $projectName | Sort-Object -Unique)
        if ($directByProject[$projectName] -contains $id) {
            $entry.direct_in = @($entry.direct_in + $projectName | Sort-Object -Unique)
        }

        $runtimeFiles = @()
        foreach ($target in $json.targets.PSObject.Properties) {
            $targetPackage = $target.Value.PSObject.Properties[$key]
            if ($null -eq $targetPackage) { continue }
            foreach ($runtimeKind in @('runtime', 'native')) {
                $runtime = $targetPackage.Value.PSObject.Properties[$runtimeKind]
                if ($null -eq $runtime) { continue }
                foreach ($runtimeFile in $runtime.Value.PSObject.Properties) {
                    $runtimeFiles += [System.IO.Path]::GetFileName($runtimeFile.Name)
                }
            }
        }
        $entry.runtime_files = @($entry.runtime_files + $runtimeFiles | Sort-Object -Unique)
    }
}

# Copy the required notices into the artifact root before hashing.
foreach ($notice in @('LICENSE', 'THIRD-PARTY-NOTICES.md')) {
    $source = Join-Path $repo $notice
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Notice file not found: $source" }
    Copy-Item -LiteralPath $source -Destination (Join-Path $root $notice) -Force
}

$firstParty = @('AptStudio.Core.dll', 'AptStudio.Desktop.dll', 'aptstudio.dll')
$knownPackageDlls = @{}
foreach ($entry in $packageMap.Values) {
    foreach ($file in $entry.runtime_files) { $knownPackageDlls[$file] = $true }
}
$artifactFiles = @(Get-ChildItem -LiteralPath $root -Recurse -File |
    Where-Object { $_.Name -notin @('SHA256SUMS.txt', 'package-manifest.json') } |
    Sort-Object FullName)
$unaccounted = @()
$artifactManifest = @()
foreach ($file in $artifactFiles) {
    $relative = Get-Relative $root $file.FullName
    $hash = Get-Sha256 $file.FullName
    $artifactManifest += [ordered]@{
        path = $relative
        size = $file.Length
        sha256 = $hash
    }
    if ($file.Extension -eq '.dll' -and $file.Name -notin $firstParty -and -not $knownPackageDlls.ContainsKey($file.Name)) {
        $unaccounted += $relative
    }
}
if ($unaccounted.Count -gt 0) {
    throw "Artifact DLLs not mapped to a resolved package: $($unaccounted -join ', ')"
}

$gitHead = ''
$gitTree = ''
$gitBranch = ''
try {
    $gitBranch = (git -C $repo rev-parse --abbrev-ref HEAD 2>$null).Trim()
    $gitHead = (git -C $repo rev-parse HEAD 2>$null).Trim()
    $gitTree = (git -C $repo rev-parse 'HEAD^{tree}' 2>$null).Trim()
}
catch {
    # A source archive without .git is still stageable; leave identity empty.
}
$sdkVersion = ''
try { $sdkVersion = (dotnet --version 2>$null).Trim() } catch { }

$runtimeProjectNames = @('AptStudio.Core', 'AptStudio.Desktop', 'AptStudio.Cli')
foreach ($entry in $packageMap.Values) {
    $entry.runtime_project = @($entry.assets_projects | Where-Object { $runtimeProjectNames -contains $_ }).Count -gt 0
    $entry.development_only = -not $entry.runtime_project
}
$packages = @($packageMap.Values | Sort-Object { $_.id }, { $_.version })
$manifest = [ordered]@{
    schema = 'aptstudio-release-manifest/1'
    source = [ordered]@{
        branch = $gitBranch
        head = $gitHead
        tree = $gitTree
        sdk = $sdkVersion
        assets = @($assets)
    }
    packages = $packages
    artifact = [ordered]@{
        root = Split-Path -Leaf $root
        files = $artifactManifest
    }
    notices = @(
        [ordered]@{ path = 'LICENSE'; sha256 = Get-Sha256 (Join-Path $root 'LICENSE') },
        [ordered]@{ path = 'THIRD-PARTY-NOTICES.md'; sha256 = Get-Sha256 (Join-Path $root 'THIRD-PARTY-NOTICES.md') }
    )
    bff = [ordered]@{
        status = 'UNRESOLVED'
        reason = 'The repository records bff attribution but no exact upstream revision, comparison scope or permission record. This manifest does not invent one.'
    }
    legal_clearance = $false
    release_authorization = $false
}
$json = $manifest | ConvertTo-Json -Depth 12
Write-Utf8 (Join-Path $root 'package-manifest.json') (($json -replace "`r`n", "`n") + "`n")

$hashLines = @()
foreach ($file in @(Get-ChildItem -LiteralPath $root -Recurse -File | Sort-Object FullName)) {
    if ($file.Name -eq 'SHA256SUMS.txt') { continue }
    $hashLines += "$(Get-Sha256 $file.FullName)  $(Get-Relative $root $file.FullName)"
}
Write-Utf8 (Join-Path $root 'SHA256SUMS.txt') (($hashLines -join "`n") + "`n")

$runtimePackageCount = @($packages | Where-Object { @($_.runtime_files).Count -gt 0 }).Count
Write-Host "Release staged: $root"
Write-Host "Packages: $($packages.Count) total, $runtimePackageCount with runtime files"
Write-Host "Artifact files hashed: $($hashLines.Count)"
Write-Host "Manifest and SHA256SUMS.txt written; no publication or upload performed."
