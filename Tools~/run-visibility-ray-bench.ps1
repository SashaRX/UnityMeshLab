#requires -Version 7.0
<#
.SYNOPSIS
A/B of the Visibility analysis over its ray paths (Embree, Burst, C#) on COPIES
of real levels, in Unity batch mode.
.DESCRIPTION
For each scene set (the scenes of one level, the first opened Single, the rest
Additive) the scenes are copied, .unity files only (new GUIDs; lighting, NavMesh
and every asset they use are referenced, not copied), into
Assets/MeshLabBench_<stamp>/<n>/ of the project, and Unity runs
SashaRX.UnityMeshLab.VisibilityRayBench.RunBatch on the copies: one capture,
then the same eyes, points and settings on every path, a warm-up round and
-Repeat measured rounds. Per set, report.json, objects.csv and unity.log land in
Output/<n>-<first scene name>/.

The originals are hashed before and after: the run fails if any changed. The
copies are deleted at the end (with their .meta) unless -KeepCopies. Nothing is
saved by the bench. Close the project in the editor first: batch mode cannot
open a project another editor holds.

A path that falls back (Embree asked, plugin missing; Burst asked, kernel not
compiled) makes the bench exit 1 and the report say why: a fallback never
counts as a result. Exit code: 0 when every set's every run was valid.
.EXAMPLE
pwsh -File Tools~/run-visibility-ray-bench.ps1 -ProjectPath C:\LostInExtraction\fps-project `
  -UnityPath 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -SceneSet 'Assets/Levels/Level_Plan.unity', 'Assets/Levels/PoliceStation.unity;Assets/Levels/PoliceStation_Interior.unity' `
  -Output D:\Temp\VisibilityRayBench
#>
param(
    [Parameter(Mandatory)][string]$ProjectPath,
    [Parameter(Mandatory)][string]$UnityPath,
    # One entry per level: 'Assets/a.unity;Assets/b.unity' (paths under the project, first Single, rest Additive).
    [Parameter(Mandatory)][string[]]$SceneSet,
    [Parameter(Mandatory)][string]$Output,
    [string]$Modes = 'embree,burst,managed',
    [int]$Repeat = 3,
    # VisibilitySettings as JsonUtility writes them; default: the tab's defaults. render is forced off (rays only).
    [string]$SettingsJson,
    [int]$TimeoutSeconds = 7200,
    [switch]$KeepCopies
)
$ErrorActionPreference = 'Stop'
$ProjectPath = (Resolve-Path -LiteralPath $ProjectPath).ProviderPath
if (!(Test-Path -LiteralPath $UnityPath -PathType Leaf)) { throw "Unity executable missing: $UnityPath" }
if (!(Test-Path -LiteralPath (Join-Path $ProjectPath 'Assets') -PathType Container)) { throw "Not a Unity project: $ProjectPath" }
if (Test-Path -LiteralPath (Join-Path $ProjectPath 'Temp/UnityLockfile')) {
    Write-Warning 'Temp/UnityLockfile exists: if the project is open in the editor, close it first.'
}
if ($SettingsJson) { $SettingsJson = (Resolve-Path -LiteralPath $SettingsJson).ProviderPath }
New-Item -ItemType Directory -Force -Path $Output | Out-Null
$Output = (Resolve-Path -LiteralPath $Output).ProviderPath

$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$copyRootAsset = "Assets/MeshLabBench_$stamp"
$copyRoot = Join-Path $ProjectPath $copyRootAsset

# The originals, read only: hashed before and after the run.
$sets = @()
foreach ($set in $SceneSet) {
    $scenes = @($set.Split(';') | ForEach-Object { $_.Trim().Replace('\', '/') } | Where-Object { $_ })
    if ($scenes.Count -eq 0) { throw "Empty scene set '$set'" }
    foreach ($scene in $scenes) {
        if (!$scene.StartsWith('Assets/', [StringComparison]::OrdinalIgnoreCase) -or !$scene.EndsWith('.unity', [StringComparison]::OrdinalIgnoreCase)) {
            throw "Scene '$scene': give a path under Assets/ ending in .unity"
        }
        if (!(Test-Path -LiteralPath (Join-Path $ProjectPath $scene) -PathType Leaf)) { throw "Scene missing: $scene" }
    }
    $sets += , $scenes
}
$originals = @{}
foreach ($scenes in $sets) { foreach ($scene in $scenes) {
    $full = Join-Path $ProjectPath $scene
    $originals[$full] = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash
} }

$failed = 0
try {
    for ($n = 0; $n -lt $sets.Count; $n++) {
        $scenes = $sets[$n]
        $folderAsset = "$copyRootAsset/$n"
        $folder = Join-Path $ProjectPath $folderAsset
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        $copies = @()
        foreach ($scene in $scenes) {
            $name = [IO.Path]::GetFileName($scene)
            if ($copies -contains "$folderAsset/$name") { throw "Two scenes named $name in one set" }
            Copy-Item -LiteralPath (Join-Path $ProjectPath $scene) -Destination (Join-Path $folder $name)
            $copies += "$folderAsset/$name"
        }
        $label = "$n-" + [IO.Path]::GetFileNameWithoutExtension($scenes[0])
        $setOut = Join-Path $Output $label
        if (Test-Path -LiteralPath $setOut) { Remove-Item -LiteralPath $setOut -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $setOut | Out-Null
        $log = Join-Path $setOut 'unity.log'

        # No -quit and no -nographics: the bench advances from the editor update and exits itself.
        $arguments = @('-batchmode', '-projectPath', $ProjectPath, '-logFile', $log,
            '-executeMethod', 'SashaRX.UnityMeshLab.VisibilityRayBench.RunBatch',
            '-rayBenchScenes', ($copies -join ';'), '-rayBenchOut', $setOut,
            '-rayBenchModes', $Modes, '-rayBenchRepeat', $Repeat)
        if ($SettingsJson) { $arguments += @('-rayBenchSettings', $SettingsJson) }
        Write-Host "[$label] $($scenes -join ' + ') -> copies in $folderAsset"
        $quoted = $arguments | ForEach-Object { if ($_ -match '[\s;"]') { '"' + ($_ -replace '"', '\"') + '"' } else { "$_" } }
        $process = Start-Process -FilePath $UnityPath -ArgumentList $quoted -PassThru -NoNewWindow
        if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
            $process.Kill($true)
            Write-Warning "[$label] timed out after $TimeoutSeconds s"
            $failed++
            continue
        }
        $report = Join-Path $setOut 'report.json'
        if (!(Test-Path -LiteralPath $report)) {
            Write-Warning "[$label] no report.json (exit $($process.ExitCode)); see $log"
            $failed++
            continue
        }
        $json = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
        if ($json.error) { Write-Warning "[$label] $($json.error)"; $failed++; continue }
        if ($process.ExitCode -ne 0 -or !$json.valid) { Write-Warning "[$label] a run did not take its path (exit $($process.ExitCode)); see report.json"; $failed++ }
        foreach ($path in $json.paths.PSObject.Properties) {
            $p = $path.Value
            if ($null -eq $p) { Write-Host "[$label] $($path.Name): no valid run"; continue }
            Write-Host ("[{0}] {1,-8} BVH {2,8:N1} ms  rays {3,9:N1} ms  total {4,9:N1} ms  peak +{5,6:N0} MB  {6}" -f `
                $label, $path.Name, $p.medianBuildMs, $p.medianCastMs, $p.medianTotalMs, $p.medianPeakPrivateMB, ($p.classes | ConvertTo-Json -Compress))
        }
        foreach ($c in $json.comparisons) {
            $na = $c.PSObject.Properties["falseNeverSeenIn$($c.a)"].Value
            $nb = $c.PSObject.Properties["falseNeverSeenIn$($c.b)"].Value
            Write-Host ("[{0}] {1} vs {2}: {3} objects differ; false Never seen: {4} in {1}, {5} in {2}" -f $label, $c.a, $c.b, $c.differ, $na, $nb)
        }
    }
}
finally {
    if (!$KeepCopies -and (Test-Path -LiteralPath $copyRoot)) {
        Remove-Item -LiteralPath $copyRoot -Recurse -Force
        if (Test-Path -LiteralPath "$copyRoot.meta") { Remove-Item -LiteralPath "$copyRoot.meta" -Force }
    }
    foreach ($full in $originals.Keys) {
        if ((Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash -ne $originals[$full]) {
            Write-Error "ORIGINAL SCENE CHANGED: $full" -ErrorAction Continue
            $failed++
        }
    }
}
Write-Host "Reports: $Output"
exit $(if ($failed -eq 0) { 0 } else { 1 })
