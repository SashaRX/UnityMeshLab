#requires -Version 7.0
<#
.SYNOPSIS
Run the pinned UnityMeshLab PR904 A/B package on DESKTOP-SASHA and analyze its evidence.
.DESCRIPTION
Use the delivered benchmark bundle. The exact baseline-to-head CandidatePatch is
applied only in disposable directories. The production package is never patched
with diagnostic changes. The same enhanced replay measures both arms.

BigBuildingsRoot selects a directory containing the real FBX/OBJ sources. If it
is omitted, exactly one directory named BigBuildings beneath GameAssetsRoot is
required. BigBuildingsAssets can instead select an explicit list of models.
All selected models must have their original .meta files. No game scene is opened.

Default: 28 cases, 2 AB/BA rounds, 30 seconds in each of four post-operation phases.
This is at least 3 h 44 min of post-operation observations, plus imports/builds/tests.
Exit 0 = sampled comparison accepted; 2 = failed run/candidate/invariant; 3 = inconclusive.
Read comparison.md even when the command exits nonzero: a nonreproducing baseline
must not be reported as proof that the original pauses disappeared.
.EXAMPLE
pwsh -NoProfile -File .\Run-UnityMeshLab-PR904-AB.ps1 `
  -BigBuildingsRoot 'C:\LostInExtraction\fps-project\Assets\Models\BigBuildings'
.EXAMPLE
pwsh -NoProfile -File .\Run-UnityMeshLab-PR904-AB.ps1 -SyntheticOnly
#>
[CmdletBinding()]
param(
    [string]$BundleRoot = $PSScriptRoot,
    [string]$BigBuildingsRoot,
    [string[]]$BigBuildingsAssets = @(),
    [string]$GameAssetsRoot = 'C:/LostInExtraction/fps-project/Assets',
    [switch]$SyntheticOnly,
    [string]$SourceRepo,
    [string]$UnityPath = 'C:/Program Files/Unity/Hub/Editor/6000.2.6f2/Editor/Unity.exe',
    [string]$TemplateProject = 'D:/Temp/UnityMeshLab-CI/coverage-template',
    [string]$Output = ('D:/Temp/UnityMeshLab-PR904-AB-' + (Get-Date -Format 'yyyyMMdd-HHmmss')),
    [string]$WorkRoot = 'D:/Temp/UnityMeshLab-PR904-Work',
    [ValidateRange(2,4)][int]$Rounds = 2,
    [ValidateRange(10,60)][double]$PostSeconds = 30,
    [ValidateRange(300,14400)][int]$TimeoutSeconds = 14400,
    [ValidateRange(30,1800)][int]$PhaseTimeoutSeconds = 600,
    [switch]$KeepProjects
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ([Environment]::MachineName -ine 'DESKTOP-SASHA') { throw 'Run this benchmark on DESKTOP-SASHA.' }
$Output = [IO.Path]::GetFullPath($Output)
if ((Test-Path -LiteralPath $Output) -and @(Get-ChildItem -LiteralPath $Output -Force).Count -ne 0) {
    throw 'Output must be empty or new; a refused run must never analyze or overwrite an older experiment.'
}
if ($Rounds % 2 -ne 0) { throw 'Use two or four rounds so AB and BA orders are balanced.' }
if ($SyntheticOnly -and ($BigBuildingsRoot -or $BigBuildingsAssets.Count)) { throw 'Choose either SyntheticOnly or BigBuildings inputs.' }
if ($BigBuildingsRoot -and $BigBuildingsAssets.Count) { throw 'Choose BigBuildingsRoot or explicit BigBuildingsAssets, not both.' }
$BundleRoot = (Resolve-Path -LiteralPath $BundleRoot).ProviderPath
$manifestPath = Join-Path $BundleRoot 'benchmark-manifest.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($manifest.baselineSha -ne '312c3a03fd6acd83428cd7df1f8e683494312d2c' -or
    $manifest.candidateSha -ne '851cadcfba6284f55a86fc8296b8806e5766c2eb') { throw 'This launcher requires the pinned PR904 source identities.' }
foreach ($file in $manifest.bundleFiles) {
    $path = [IO.Path]::GetFullPath((Join-Path $BundleRoot $file.path))
    if (!$path.StartsWith($BundleRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Invalid benchmark bundle path.'
    }
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $file.sha256) {
        throw "Missing or changed benchmark file: $($file.path)"
    }
}
if (!(Test-Path -LiteralPath $UnityPath -PathType Leaf)) { throw "Unity 6000.2.6f2 executable missing: $UnityPath" }
foreach ($required in @('Assets','ProjectSettings','Packages/manifest.json')) {
    if (!(Test-Path -LiteralPath (Join-Path $TemplateProject $required))) { throw "EditMode template is incomplete: $TemplateProject/$required" }
}
if (@(Get-Process Unity -ErrorAction SilentlyContinue).Count -gt 0) {
    throw 'Close other Unity editors before measuring to avoid interference. This script does not close them.'
}
if (!$SyntheticOnly -and !$BigBuildingsRoot -and !$BigBuildingsAssets.Count) {
    if (!(Test-Path -LiteralPath $GameAssetsRoot -PathType Container)) { throw 'Supply BigBuildingsRoot or explicit BigBuildingsAssets; automatic GameAssetsRoot does not exist.' }
    $matches = @(Get-ChildItem -LiteralPath $GameAssetsRoot -Directory -Recurse | Where-Object { $_.Name -match '^Big[_ -]?Buildings$' })
    if ($matches.Count -ne 1) {
        throw "Found $($matches.Count) BigBuildings directories. Supply -BigBuildingsRoot with the intended FBX/OBJ directory; synthetic-only data cannot complete the requested check."
    }
    $BigBuildingsRoot = $matches[0].FullName
}
if ($BigBuildingsRoot) {
    $BigBuildingsRoot = (Resolve-Path -LiteralPath $BigBuildingsRoot).ProviderPath
    $BigBuildingsAssets = @(Get-ChildItem -LiteralPath $BigBuildingsRoot -Recurse -File | Where-Object {
        $_.Extension.ToLowerInvariant() -in @('.fbx','.obj')
    } | ForEach-Object { $_.FullName } | Sort-Object -Unique)
}
if (!$SyntheticOnly -and !$BigBuildingsAssets.Count) { throw 'No BigBuildings FBX/OBJ models were selected.' }
Write-Host ('Baseline {0}; candidate {1}; BigBuildings model files: {2}.' -f $manifest.baselineSha,$manifest.candidateSha,$BigBuildingsAssets.Count)
Write-Host 'Candidate is the complete baseline-to-head delta. Diagnostic replay changes are identical for both arms.'
$arguments = @{
    CandidatePatch = Join-Path $BundleRoot 'UnityMeshLab_PR904_Candidate.patch'
    CandidateSha = $manifest.candidateSha
    ExpectedCandidateManifest = Join-Path $BundleRoot 'UnityMeshLab_PR904_expected-head.json'
    ExpectedCandidatePatchSha256 = $manifest.candidatePatchSha256
    Output = $Output; WorkRoot = $WorkRoot; UnityPath = $UnityPath
    TemplateProject = $TemplateProject; RunEditModeTests = $true
    IncludeUnreadable = $true; BigBuildingsAssets = $BigBuildingsAssets
    Rounds = $Rounds; PostSeconds = $PostSeconds
    TimeoutSeconds = $TimeoutSeconds; PhaseTimeoutSeconds = $PhaseTimeoutSeconds
    ExpectedMachine = 'DESKTOP-SASHA'; KeepProjects = [bool]$KeepProjects
}
if ($SourceRepo) { $arguments.SourceRepo = $SourceRepo }
$runError = $null
try { & (Join-Path $BundleRoot 'run-preview-memory-replay.ps1') @arguments }
catch { $runError = $_.Exception.Message; Write-Warning $runError }
$analysisExit = 3
if (Test-Path -LiteralPath (Join-Path $Output 'experiment.json') -PathType Leaf) {
    # A child process isolates the analyzer's documented exit code from this wrapper.
    $pwsh = (Get-Process -Id $PID).Path
    & $pwsh -NoProfile -File (Join-Path $BundleRoot 'compare-preview-memory-replay.ps1') `
        -Output $Output -ExpectedCandidateSha $manifest.candidateSha
    $analysisExit = $LASTEXITCODE
    $analysisRawExit = $analysisExit
    if ($analysisExit -notin @(0,2,3)) {
        $runError = "Result analyzer exited unexpectedly with code $analysisExit. Inspect the console and preserved raw evidence."
        Write-Warning $runError
        $analysisExit = 2
    }
    [ordered]@{
        launcherStatus=$(if ($runError) { 'failed' } else { 'completed' })
        launcherError=$runError; analysisExitCode=$analysisExit; analysisRawExitCode=$analysisRawExit
        syntheticOnly=[bool]$SyntheticOnly; candidateSha=$manifest.candidateSha
        finishedUtc=[DateTime]::UtcNow.ToString('o')
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Output 'command-status.json') -Encoding utf8NoBOM
    Write-Host "Evidence and comparison: $Output"
}
if ($runError) { exit 2 }
exit $analysisExit
