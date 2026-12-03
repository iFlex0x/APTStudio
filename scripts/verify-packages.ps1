# Copyright (c) 2026 iFlex0x
# SPDX-License-Identifier: GPL-3.0-or-later

<#
.SYNOPSIS
Validates a `dotnet list package --vulnerable` JSON report.

.DESCRIPTION
The report must be valid JSON with no problems, must contain each expected
project basename exactly once, and must contain no vulnerability records.
Projects in a vulnerable-only report legitimately omit `frameworks`; an absent
package array is not treated as a resolved package set.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$JsonPath,

    [Parameter(Mandatory)]
    [string[]]$ExpectedProjects
)

$ErrorActionPreference = 'Stop'

$fullPath = [System.IO.Path]::GetFullPath($JsonPath)
if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
    throw "Package audit JSON not found: $fullPath"
}

if ($null -eq $ExpectedProjects -or $ExpectedProjects.Count -eq 0) {
    throw 'ExpectedProjects must contain at least one project file name.'
}

$expected = [System.Collections.Generic.HashSet[string]]::new(
    [System.StringComparer]::OrdinalIgnoreCase)
foreach ($name in $ExpectedProjects) {
    if ([string]::IsNullOrWhiteSpace($name) -or
        $name -ne [System.IO.Path]::GetFileName($name)) {
        throw "Expected project '$name' is not a plain file name."
    }

    if (-not $expected.Add($name)) {
        throw "ExpectedProjects contains duplicate '$name'."
    }
}

try {
    $report = Get-Content -LiteralPath $fullPath -Raw | ConvertFrom-Json
}
catch {
    throw "Package audit JSON is invalid: ${fullPath}: $($_.Exception.Message)"
}

if ($null -eq $report) {
    throw "Package audit JSON is empty: $fullPath"
}

if ($null -ne $report.problems) {
    $problems = @($report.problems)
    if ($problems.Count -gt 0) {
        throw "Package audit reported problems: $($problems -join '; ')"
    }
}

if ($null -eq $report.projects) {
    throw "Package audit JSON has no projects array: $fullPath"
}

$projects = @($report.projects)
if ($projects.Count -ne $expected.Count) {
    throw "Package audit reported $($projects.Count) projects; expected $($expected.Count)."
}

$seen = [System.Collections.Generic.HashSet[string]]::new(
    [System.StringComparer]::OrdinalIgnoreCase)
foreach ($project in $projects) {
    if ($null -eq $project) {
        throw 'Package audit contains a null project entry.'
    }

    $path = $project.path
    if ([string]::IsNullOrWhiteSpace($path)) {
        throw 'Package audit contains a project with no path.'
    }

    $name = [System.IO.Path]::GetFileName($path)
    if ([string]::IsNullOrWhiteSpace($name) -or -not $expected.Contains($name)) {
        throw "Package audit contains unexpected project '$name' (path '$path')."
    }

    if (-not $seen.Add($name)) {
        throw "Package audit contains duplicate project '$name'."
    }
}

$missing = @($expected | Where-Object { -not $seen.Contains($_) } | Sort-Object)
if ($missing.Count -gt 0) {
    throw "Package audit is missing expected project(s): $($missing -join ', ')."
}

$vulnerable = [System.Collections.Generic.List[string]]::new()
foreach ($project in $projects) {
    foreach ($framework in @($project.frameworks)) {
        if ($null -eq $framework) {
            continue
        }

        $packages = @(
            $framework.topLevelPackages
            $framework.transitivePackages
        )
        foreach ($package in $packages) {
            if ($null -eq $package.vulnerabilities) {
                continue
            }

            foreach ($advisory in @($package.vulnerabilities)) {
                if ($null -eq $advisory) {
                    continue
                }

                $detail = "$($project.path): $($package.id) $($package.resolvedVersion): " +
                    "$($advisory.severity) $($advisory.advisoryurl)"
                $vulnerable.Add($detail)
            }
        }
    }
}

if ($vulnerable.Count -gt 0) {
    $separator = [Environment]::NewLine
    throw "Package audit reported vulnerable packages:$separator$($vulnerable -join $separator)"
}

Write-Host "Package audit verified: $($expected.Count) projects, no vulnerable packages."
