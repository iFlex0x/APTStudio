# Copyright (c) 2026 iFlex0x
# SPDX-License-Identifier: GPL-3.0-or-later

<#
.SYNOPSIS
Checks that a TRX file records a complete passing run of one test assembly.

.DESCRIPTION
Every required Counters attribute must be present, every test must execute and
pass, the result records must match the counters, execution ids must be unique,
every result must resolve to a definition, and all TestDefinitions codeBase
values must name the expected assembly and resolve to exactly one distinct path.
A shared testId is allowed; the execution count, not the definition count, is the
identity check.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [Alias('LiteralPath')]
    [string]$Path,

    [Parameter(Mandatory)]
    [string]$ExpectedAssembly,

    [int]$MinimumTotal = 1
)

$ErrorActionPreference = 'Stop'

$fullPath = [System.IO.Path]::GetFullPath($Path)
if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
    throw "TRX file not found: $fullPath"
}

if ([string]::IsNullOrWhiteSpace($ExpectedAssembly) -or
    $ExpectedAssembly -ne [System.IO.Path]::GetFileName($ExpectedAssembly)) {
    throw "ExpectedAssembly must be a plain file name: '$ExpectedAssembly'"
}

$document = [System.Xml.XmlDocument]::new()
$readerSettings = [System.Xml.XmlReaderSettings]::new()
$readerSettings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
$readerSettings.XmlResolver = $null
$reader = $null
try {
    $reader = [System.Xml.XmlReader]::Create($fullPath, $readerSettings)
    $document.Load($reader)
}
catch {
    throw "TRX file is not readable XML: ${fullPath}: $($_.Exception.Message)"
}
finally {
    if ($null -ne $reader) {
        $reader.Dispose()
    }
}

$counterNames = @(
    'total',
    'executed',
    'passed',
    'failed',
    'notExecuted',
    'error',
    'timeout',
    'aborted',
    'inconclusive'
)

$counters = $document.SelectSingleNode('//*[local-name()="Counters"]')
if ($null -eq $counters) {
    throw "TRX has no Counters element: $fullPath"
}

$values = @{}
foreach ($name in $counterNames) {
    if (-not $counters.HasAttribute($name)) {
        throw "TRX Counters is missing '$name': $fullPath"
    }

    [int]$value = 0
    $parsed = [int]::TryParse(
        $counters.GetAttribute($name),
        [System.Globalization.NumberStyles]::Integer,
        [System.Globalization.CultureInfo]::InvariantCulture,
        [ref]$value)
    if (-not $parsed) {
        throw "TRX Counters '$name' is not an integer: $fullPath"
    }

    $values[$name] = $value
}

$total = $values['total']
$executed = $values['executed']
$passed = $values['passed']
if ($total -le 0 -or $total -lt $MinimumTotal -or
    $executed -ne $total -or
    $passed -ne $executed -or
    $values['failed'] -ne 0 -or
    $values['notExecuted'] -ne 0 -or
    $values['error'] -ne 0 -or
    $values['timeout'] -ne 0 -or
    $values['aborted'] -ne 0 -or
    $values['inconclusive'] -ne 0) {
    $summary = ($counterNames | ForEach-Object { "$_=$($values[$_])" }) -join ' '
    throw "TRX run is incomplete or failing: ${fullPath}: $summary"
}

$resultNodes = @($document.SelectNodes(
    '//*[local-name()="Results"]/*[local-name()="UnitTestResult"]'))
if ($resultNodes.Count -ne $total) {
    throw "TRX result records do not match total: ${fullPath}: records=$($resultNodes.Count) total=$total"
}

$executionIds = [System.Collections.Generic.HashSet[string]]::new(
    [System.StringComparer]::Ordinal)
$resultTestIds = [System.Collections.Generic.HashSet[string]]::new(
    [System.StringComparer]::Ordinal)
$passedRecords = 0
foreach ($result in $resultNodes) {
    $executionId = $result.GetAttribute('executionId')
    $testId = $result.GetAttribute('testId')
    if ([string]::IsNullOrWhiteSpace($executionId)) {
        throw "TRX UnitTestResult has an empty executionId: $fullPath"
    }
    if ([string]::IsNullOrWhiteSpace($testId)) {
        throw "TRX UnitTestResult has an empty testId: $fullPath"
    }
    if (-not $executionIds.Add($executionId)) {
        throw "TRX has a duplicate executionId: ${fullPath}: $executionId"
    }
    [void]$resultTestIds.Add($testId)
    if ($result.GetAttribute('outcome') -eq 'Passed') { $passedRecords++ }
}
if ($passedRecords -ne $passed) {
    throw "TRX passed result records do not match the counter: ${fullPath}: records=$passedRecords passed=$passed"
}

$definitionNodes = @($document.SelectNodes(
    '//*[local-name()="TestDefinitions"]/*[local-name()="UnitTest"]'))
if ($definitionNodes.Count -eq 0) {
    throw "TRX has no TestDefinitions/UnitTest entries: $fullPath"
}
$definitionIds = [System.Collections.Generic.HashSet[string]]::new(
    [System.StringComparer]::Ordinal)
foreach ($definition in $definitionNodes) {
    $testId = $definition.GetAttribute('id')
    if ([string]::IsNullOrWhiteSpace($testId)) {
        throw "TRX UnitTest definition has an empty id: $fullPath"
    }
    [void]$definitionIds.Add($testId)
}
$orphanTestIds = @($resultTestIds | Where-Object { -not $definitionIds.Contains($_) })
if ($orphanTestIds.Count -ne 0) {
    throw "TRX results reference undefined test ids: ${fullPath}: $($orphanTestIds -join ',')"
}

$methods = [System.Collections.Generic.List[object]]::new()
foreach ($definition in $definitionNodes) {
    $testId = $definition.GetAttribute('id')
    $definitionMethods = @($definition.SelectNodes('*[local-name()="TestMethod"]'))
    if ($definitionMethods.Count -ne 1) {
        throw "TRX UnitTest definition must have exactly one TestMethod: ${fullPath}: id=$testId count=$($definitionMethods.Count)"
    }
    $codeBase = $definitionMethods[0].GetAttribute('codeBase')
    if ([string]::IsNullOrWhiteSpace($codeBase)) {
        throw "TRX TestMethod has an empty codeBase: ${fullPath}: id=$testId"
    }
    $methods.Add($definitionMethods[0])
}

$assemblies = [System.Collections.Generic.HashSet[string]]::new(
    [System.StringComparer]::OrdinalIgnoreCase)
$expectedSuffix = '\' + $ExpectedAssembly
foreach ($method in $methods) {
    $codeBase = $method.GetAttribute('codeBase')
    if ([string]::IsNullOrWhiteSpace($codeBase)) {
        throw "TRX TestMethod has an empty codeBase: $fullPath"
    }

    $normalized = $codeBase.Replace('/', '\')
    if (-not $normalized.EndsWith($expectedSuffix, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "TRX test assembly does not match ${ExpectedAssembly}: $codeBase"
    }

    [void]$assemblies.Add($normalized)
}

if ($assemblies.Count -ne 1) {
    $found = @($assemblies | Sort-Object) -join '; '
    throw "TRX must record exactly one test assembly; found $($assemblies.Count): $found"
}

$assembly = @($assemblies)[0]
Write-Host "TRX verified: $fullPath total=$total passed=$passed assembly=$assembly"
