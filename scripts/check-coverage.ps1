<#
.SYNOPSIS
    Enforces the repo's coverage floors (docs/design.md §10 - Ashley testing
    standards v2.0.0) over the UNION of the cobertura reports produced by the
    XPlat Code Coverage collector.

.DESCRIPTION
    `dotnet test --collect:"XPlat Code Coverage"` writes one cobertura report
    per test project. The suites overlap (Portal.Api.Tests drives Portal.Api,
    Portal.Core AND Portal.Modules.Weather end to end through the host), so a
    per-report threshold double-counts obligations and mis-states coverage.
    This script unions the reports at line/branch/method granularity and
    checks the FLOORS once, repo-wide:

      statements (coverlet "line")  >= 80%
      branches                      >= 75%
      functions (coverlet "method") >= 80%

    Mapping note: coverlet/cobertura expose line/branch/method; the testing
    standard's "statements" is coverlet's line metric and "functions" its
    method metric. Coverlet itself supports only ONE threshold value applied
    to every listed ThresholdType, and evaluates it per test-host run - so
    per-type floors and repo-wide totals can only be enforced here.

    Per-class coverage of the CRITICAL surfaces (permission resolution, auth
    policies - the standard's 95% targets) is printed for visibility; the 95%
    target is a target, not a CI gate (see docs/decision-log-addendum.md).

.PARAMETER ReportsPath
    A directory (searched recursively) or a glob pattern for the
    coverage.cobertura.xml files. RELATIVE paths resolve against the
    repository root (the parent of this script's scripts/ directory), so the
    script behaves identically from any working directory; absolute paths
    pass through unchanged.

.PARAMETER MinLines
    Floor for statements/lines. Default 80.

.PARAMETER MinBranches
    Floor for branches. Default 75.

.PARAMETER MinFunctions
    Floor for functions/methods. Default 80.

.EXAMPLE
    pwsh scripts/check-coverage.ps1 -ReportsPath backend/TestResults
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ReportsPath,

    [double]$MinLines = 80,
    [double]$MinBranches = 75,
    [double]$MinFunctions = 80,

    # Critical surfaces per design §10 - reported every run, not enforced.
    [string[]]$CriticalPatterns = @(
        'Portal.Core.Permissions.RoleResolver*',
        'Portal.Api.Auth.*'
    )
)

# Resolve a RELATIVE -ReportsPath against the repo root (the parent of this
# script's scripts/ directory), not the caller's current directory - CI and
# local invocations may start anywhere. Absolute paths pass through unchanged.
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not [System.IO.Path]::IsPathRooted($ReportsPath)) {
    $ReportsPath = Join-Path $repoRoot $ReportsPath
}

$ErrorActionPreference = 'Stop'

if (Test-Path $ReportsPath -PathType Container) {
    $reports = Get-ChildItem $ReportsPath -Recurse -Filter 'coverage.cobertura.xml' -File
}
else {
    $reports = Get-ChildItem $ReportsPath -File -ErrorAction SilentlyContinue
}

if (-not $reports -or @($reports).Count -eq 0) {
    # -ErrorAction Continue is an explicit per-cmdlet override of the
    # script-wide 'Stop' preference: with plain Write-Error the script would
    # terminate (empirically exit 1) BEFORE the exit below ran, and the
    # misconfiguration contract could never hold. Exit-code contract:
    # 0 = floors met, 1 = a floor was missed, 2 = misconfiguration/no reports.
    Write-Error "No coverage.cobertura.xml reports found under '$ReportsPath'." -ErrorAction Continue
    exit 2
}

Write-Host "Union of $(@($reports).Count) cobertura report(s):"

# ---- union the reports -----------------------------------------------------
# Keyed by class name + line number. A line/branch/method counts as covered
# when ANY report shows it covered; validity (the denominator) is identical
# across reports because they instrument the same assemblies.
$lineState = @{}      # key -> @{ Covered = bool }
$branchState = @{}    # key -> @{ CoveredConds = int; TotalConds = int }
$methodState = @{}    # key -> @{ Covered = bool }
$classNames = New-Object System.Collections.Generic.HashSet[string]

foreach ($report in $reports) {
    [xml]$xml = Get-Content $report.FullName -Raw
    foreach ($class in $xml.coverage.packages.package.classes.class) {
        [void]$classNames.Add($class.name)
        foreach ($line in $class.lines.line) {
            $lineKey = "$($class.name)@$($line.number)"
            if (-not $lineState.Contains($lineKey)) {
                $lineState[$lineKey] = @{ Covered = $false }
            }
            if ([int]$line.hits -gt 0) {
                $lineState[$lineKey].Covered = $true
            }
            if ($line.branch -eq 'True') {
                if (-not $branchState.Contains($lineKey)) {
                    $branchState[$lineKey] = @{ CoveredConds = 0; TotalConds = 0 }
                }
                if ($line.'condition-coverage' -match '\((\d+)/(\d+)\)') {
                    $branchState[$lineKey].CoveredConds = [Math]::Max(
                        $branchState[$lineKey].CoveredConds, [int]$Matches[1])
                    $branchState[$lineKey].TotalConds = [Math]::Max(
                        $branchState[$lineKey].TotalConds, [int]$Matches[2])
                }
                else {
                    $branchState[$lineKey].TotalConds = [Math]::Max(
                        1, $branchState[$lineKey].TotalConds)
                }
            }
        }
        foreach ($method in $class.methods.method) {
            $methodKey = "$($class.name)#$($method.name)($($method.signature))"
            if (-not $methodState.Contains($methodKey)) {
                $methodState[$methodKey] = @{ Covered = $false }
            }
            foreach ($line in $method.lines.line) {
                if ([int]$line.hits -gt 0) {
                    $methodState[$methodKey].Covered = $true
                }
            }
        }
    }
}

# ---- aggregate + check ------------------------------------------------------
$linesValid = $lineState.Count
$linesCovered = @($lineState.Values | Where-Object { $_.Covered }).Count
$branchesValid = ($branchState.Values | Measure-Object -Property TotalConds -Sum).Sum
if ($null -eq $branchesValid) { $branchesValid = 0 }
$branchesCovered = ($branchState.Values | Measure-Object -Property CoveredConds -Sum).Sum
if ($null -eq $branchesCovered) { $branchesCovered = 0 }
$methodsValid = $methodState.Count
$methodsCovered = @($methodState.Values | Where-Object { $_.Covered }).Count

$pctLines = 100 * $linesCovered / $linesValid
$pctBranches = if ($branchesValid -gt 0) { 100 * $branchesCovered / $branchesValid } else { 100 }
$pctMethods = 100 * $methodsCovered / $methodsValid

$rowFormat = '  {0,-14} {1,7:F1}%  ({2}/{3})'
$fmtLines = [Math]::Round($pctLines, 1)
$fmtBranches = [Math]::Round($pctBranches, 1)
$fmtMethods = [Math]::Round($pctMethods, 1)
Write-Host ("Statements (line):   " + ($rowFormat -f '', $fmtLines, $linesCovered, $linesValid))
Write-Host ("Branches:            " + ($rowFormat -f '', $fmtBranches, $branchesCovered, $branchesValid))
Write-Host ("Functions (method):  " + ($rowFormat -f '', $fmtMethods, $methodsCovered, $methodsValid))

# ---- critical surfaces (visibility) ----------------------------------------
Write-Host 'Critical surfaces (95% targets - reported, not gated):'
foreach ($class in ($classNames | Sort-Object)) {
    $hit = $false
    foreach ($pattern in $CriticalPatterns) {
        if ($class -like $pattern) { $hit = $true; break }
    }
    if (-not $hit) { continue }

    $cLines = @($lineState.GetEnumerator() | Where-Object { $_.Key -like "$class@*" })
    $cValid = $cLines.Count
    $cCovered = @($cLines | Where-Object { $_.Value.Covered }).Count
    $cBranches = @($branchState.GetEnumerator() | Where-Object { $_.Key -like "$class@*" })
    $cBV = @($cBranches | ForEach-Object { $_.Value.TotalConds } | Measure-Object -Sum).Sum
    if ($null -eq $cBV) { $cBV = 0 }
    $cBC = @($cBranches | ForEach-Object { $_.Value.CoveredConds } | Measure-Object -Sum).Sum
    if ($null -eq $cBC) { $cBC = 0 }
    $pctL = if ($cValid -gt 0) { [Math]::Round(100 * $cCovered / $cValid, 1) } else { 100.0 }
    $pctB = if ($cBV -gt 0) { [Math]::Round(100 * $cBC / $cBV, 1) } else { 100.0 }
    Write-Host ("  {0,-55} lines {1,5}%   branches {2,5}%  ({3}/{4} lines, {5}/{6} branches)" -f `
        $class, $pctL, $pctB, $cCovered, $cValid, $cBC, $cBV)
}

# ---- gate -------------------------------------------------------------------
$failures = @()
if ($pctLines -lt $MinLines) {
    $failures += "statements/lines $([Math]::Round($pctLines, 2))% < floor $MinLines%"
}
if ($pctBranches -lt $MinBranches) {
    $failures += "branches $([Math]::Round($pctBranches, 2))% < floor $MinBranches%"
}
if ($pctMethods -lt $MinFunctions) {
    $failures += "functions/methods $([Math]::Round($pctMethods, 2))% < floor $MinFunctions%"
}

if ($failures.Count -gt 0) {
    Write-Host ''
    Write-Host 'COVERAGE GATE FAILED:' -ForegroundColor Red
    foreach ($failure in $failures) {
        Write-Host "  - $failure" -ForegroundColor Red
    }
    exit 1
}

Write-Host ''
Write-Host "Coverage gate PASSED (floors: lines $MinLines%, branches $MinBranches%, functions $MinFunctions%)." -ForegroundColor Green
exit 0
