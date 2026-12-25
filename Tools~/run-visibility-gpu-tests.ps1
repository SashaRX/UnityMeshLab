#requires -Version 5.1
<#
.SYNOPSIS
Run Visibility GPU-result regressions in a new Unity 6000.2.6f2 project.
.PARAMETER Mode
Headless runs the deterministic triangle/BVH and supplied GPU-result tests.
Gpu adds actual VisibilityRaster rendering and readback; a missing GPU, shader
or compute capability fails the run instead of accepting a skipped test.
.PARAMETER ForceD3D11
Use Direct3D 11 for the Gpu run, for example on a GTX 980 Ti workstation.
.PARAMETER PackagePath
UnityMeshLab checkout containing this patch. The package is copied into a new
temporary project; no existing Unity project or game assets are opened.
.PARAMETER UnityEditor
Activated Unity 6000.2.6f2 executable. Defaults to UNITY_EDITOR_PATH, otherwise
the standard Windows Unity Hub installation.
.PARAMETER ArtifactsPath
Parent of a new GUID-named results folder. Defaults to the temporary project.
.PARAMETER CaptureProfile
Record the Unity CPU timeline in profile.raw and memory statistics in unity.log.
This includes project import. Use a separate run for unprofiled timings.
.PARAMETER TimeoutSeconds
Maximum time for import, compilation and tests.
.EXAMPLE
& '.\Tools~\run-visibility-gpu-tests.ps1' -Mode Headless
.EXAMPLE
& '.\Tools~\run-visibility-gpu-tests.ps1' -Mode Gpu -ForceD3D11 -ArtifactsPath 'C:\Temp\MeshLab-Visibility-GPU'
.NOTES
Requires package registry access or cached packages. The temporary project,
package snapshot, NUnit XML, log, source hashes and per-case output are retained.
#>
[CmdletBinding()]
param(
    [ValidateSet('Headless', 'Gpu')][string]$Mode = 'Headless',
    [switch]$ForceD3D11,
    [string]$PackagePath = (Split-Path -Parent $PSScriptRoot),
    [string]$UnityEditor = $(if ($env:UNITY_EDITOR_PATH) { $env:UNITY_EDITOR_PATH } else { "$env:ProgramFiles\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe" }),
    [string]$ArtifactsPath,
    [ValidateRange(60, 7200)][int]$TimeoutSeconds = 1200,
    [switch]$CaptureProfile
)

$ErrorActionPreference = 'Stop'
if ($Mode -eq 'Headless' -and $ForceD3D11) { throw '-ForceD3D11 requires -Mode Gpu.' }
$visPackage = (Resolve-Path -LiteralPath $PackagePath).Path
$visUnity = (Resolve-Path -LiteralPath $UnityEditor).Path
$visPackageInfo = Get-Content -LiteralPath (Join-Path $visPackage 'package.json') -Raw | ConvertFrom-Json
if ($visPackageInfo.name -ne 'com.sasharx.unitymeshlab') { throw 'PackagePath must point to UnityMeshLab.' }
foreach ($visFile in @('VisibilityAnalysisTests.cs', 'VisibilityGpuVerificationTests.cs', 'VisibilityGpuVerificationTests.cs.meta',
    'VisibilityTurnOffTests.cs', 'VisibilityTurnOffTests.cs.meta')) {
    if (!(Test-Path -LiteralPath (Join-Path $visPackage "Tests/Editor/$visFile"))) {
        throw "PackagePath does not contain $visFile; apply the complete regression patch first."
    }
}
$visExpectedCases = [ordered]@{
    'SashaRX.MeshLab.Tests.VisibilityAnalysisTests' = 28
    'SashaRX.MeshLab.Tests.VisibilityGpuVerificationTests' = 18
    'SashaRX.MeshLab.Tests.VisibilityTurnOffTests' = 30
}
if ($Mode -eq 'Gpu') {
    $visExpectedCases['SashaRX.MeshLab.Tests.VisibilityRasterVerificationTests'] = 6
}

$visRunName = "UnityMeshLab-Visibility-$Mode-" + [Guid]::NewGuid().ToString('N')
$visProject = Join-Path ([IO.Path]::GetTempPath()) $visRunName
$visSnapshot = Join-Path $visProject 'LocalPackages/com.sasharx.unitymeshlab'
$visResults = if ($ArtifactsPath) {
    Join-Path ([IO.Path]::GetFullPath($ArtifactsPath)) $visRunName
} else { Join-Path $visProject 'Results' }
if ((Test-Path -LiteralPath $visProject) -or (Test-Path -LiteralPath $visResults)) {
    throw 'The generated run directory already exists. Run again to obtain a fresh directory.'
}
foreach ($visDirectory in @('Assets', 'Packages', 'ProjectSettings', 'LocalPackages/com.sasharx.unitymeshlab')) {
    New-Item -ItemType Directory -Path (Join-Path $visProject $visDirectory) -Force | Out-Null
}
New-Item -ItemType Directory -Path $visResults -Force | Out-Null
foreach ($visFolder in @('Editor', 'Tests', 'Runtime', 'Plugins', 'Shaders')) {
    $visSource = Join-Path $visPackage $visFolder
    if (Test-Path -LiteralPath $visSource) { Copy-Item -LiteralPath $visSource -Destination $visSnapshot -Recurse }
    if (Test-Path -LiteralPath ($visSource + '.meta')) { Copy-Item -LiteralPath ($visSource + '.meta') -Destination $visSnapshot }
}
Copy-Item -LiteralPath (Join-Path $visPackage 'package.json') -Destination $visSnapshot
$visManifest = @{
    dependencies = [ordered]@{
        'com.sasharx.unitymeshlab' = 'file:' + $visSnapshot.Replace('\', '/')
        'com.unity.test-framework' = '1.6.0'
        'com.unity.formats.fbx' = '5.1.5'
        'com.unity.modules.ai' = '1.0.0'
        'com.unity.modules.physics' = '1.0.0'
        'com.unity.modules.terrain' = '1.0.0'
        'com.unity.modules.terrainphysics' = '1.0.0'
        'com.unity.modules.imgui' = '1.0.0'
        'com.unity.modules.ui' = '1.0.0'
        'com.unity.modules.uielements' = '1.0.0'
        'com.unity.modules.jsonserialize' = '1.0.0'
        'com.unity.modules.imageconversion' = '1.0.0'
        'com.unity.modules.animation' = '1.0.0'
        'com.unity.modules.audio' = '1.0.0'
        'com.unity.modules.assetbundle' = '1.0.0'
        'com.unity.modules.unitywebrequest' = '1.0.0'
        'com.unity.modules.unitywebrequesttexture' = '1.0.0'
    }
    testables = @('com.sasharx.unitymeshlab')
}
$visManifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $visProject 'Packages/manifest.json') -Encoding UTF8
'm_EditorVersion: 6000.2.6f2' | Set-Content -LiteralPath (Join-Path $visProject 'ProjectSettings/ProjectVersion.txt') -Encoding UTF8
$visXmlPath = Join-Path $visResults 'tests.xml'
$visLogPath = Join-Path $visResults 'unity.log'
$visFilter = $visExpectedCases.Keys -join ';'
$visArguments = @('-batchmode', '-projectPath', $visProject,
    '-runTests', '-testPlatform', 'EditMode', '-testFilter', $visFilter,
    '-testResults', $visXmlPath, '-logFile', $visLogPath)
if ($Mode -eq 'Headless') { $visArguments += '-nographics' }
elseif ($ForceD3D11) { $visArguments += '-force-d3d11' }
if ($CaptureProfile) {
    $visProfile = Join-Path $visResults 'profile.raw'
    $visArguments += @('-profiler-enable', '-profiler-log-file', $visProfile, '-log-memory-performance-stats')
}
@{
    mode = $Mode
    package = $visPackage
    packageVersion = $visPackageInfo.version
    snapshot = $visSnapshot
    unityEditor = $visUnity
    requiredUnityVersion = '6000.2.6f2'
    arguments = $visArguments
    captureProfile = [bool]$CaptureProfile
    expectedCases = $visExpectedCases
} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $visResults 'run-info.json') -Encoding UTF8
# Include shaders, compute kernels, plugins and metadata as well as C# sources:
# a GPU comparison must identify the complete package it actually rendered.
$visHashes = @(Get-ChildItem -LiteralPath $visSnapshot -Recurse -File | Sort-Object FullName | ForEach-Object {
    @{ path = $_.FullName.Substring($visSnapshot.Length + 1).Replace('\', '/'); sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
})
$visHashes | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $visResults 'source-sha256.json') -Encoding UTF8
Write-Output "Temporary Unity project: $visProject"
Write-Output "Results: $visResults"

# Test Runner exits after writing XML. -quit can interrupt this, and
# -runSynchronously can omit coroutine tests; neither flag is used.
$visStart = New-Object Diagnostics.ProcessStartInfo
$visStart.FileName = $visUnity
$visStart.UseShellExecute = $false
$visStart.CreateNoWindow = $true
# Windows PowerShell 5.1 has no ArgumentList; each value is a complete flag,
# fixed test filter or path with no trailing directory separator.
$visStart.Arguments = ($visArguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
$visProcess = $null
try {
    $visProcess = [Diagnostics.Process]::Start($visStart)
    if (!$visProcess.WaitForExit($TimeoutSeconds * 1000)) {
        throw "Unity timed out after $TimeoutSeconds seconds. Inspect $visLogPath"
    }
    $visExitCode = $visProcess.ExitCode
} finally {
    if ($visProcess) {
        if (!$visProcess.HasExited) { $visProcess.Kill(); $visProcess.WaitForExit() }
        $visProcess.Dispose()
    }
}

if (!(Test-Path -LiteralPath $visXmlPath)) { throw "Unity produced no test XML (exit $visExitCode). Inspect $visLogPath" }
if (!(Test-Path -LiteralPath $visLogPath) -or !(Select-String -LiteralPath $visLogPath -Pattern '^Initialize engine version:\s*6000\.2\.6f2(?:\s|$)' -Quiet)) {
    throw "The run did not confirm Unity 6000.2.6f2. Inspect $visLogPath"
}
[xml]$visXml = Get-Content -LiteralPath $visXmlPath -Raw
$visCases = @()
foreach ($visFixture in $visExpectedCases.Keys) {
    $visFixtureCases = @($visXml.SelectNodes("//test-case[starts-with(@fullname,'$visFixture.')]"))
    if ($visExpectedCases[$visFixture] -le 0 -or $visFixtureCases.Count -lt $visExpectedCases[$visFixture]) {
        throw "Expected at least $($visExpectedCases[$visFixture]) cases in $visFixture, found $($visFixtureCases.Count). Inspect $visXmlPath"
    }
    $visCases += $visFixtureCases
    Write-Output "$visFixture : $($visFixtureCases.Count) case(s)"
}
if (@($visXml.SelectNodes('//test-case')).Count -ne $visCases.Count) {
    throw "Unity ran an unexpected set of test cases. Inspect $visXmlPath"
}
$visCaseSummary = @($visCases | ForEach-Object {
    @{ name = $_.fullname; result = $_.result; duration = $_.duration; output = $_.output; failure = $_.failure.InnerText }
})
$visCaseSummary | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $visResults 'case-results.json') -Encoding UTF8
@($visCases | ForEach-Object {
    if ($_.output) { "$($_.fullname)`r`n$($_.output)" }
}) | Set-Content -LiteralPath (Join-Path $visResults 'measurements.txt') -Encoding UTF8
$visNotPassed = @($visCases | Where-Object { $_.result -ne 'Passed' })
foreach ($visCase in $visNotPassed) { Write-Output "$($visCase.result): $($visCase.fullname) $($visCase.InnerText.Trim())" }
if ($visExitCode -ne 0 -or $visXml.'test-run'.result -ne 'Passed' -or $visNotPassed.Count -ne 0) {
    throw "Visibility regressions failed, skipped or were inconclusive (Unity exit $visExitCode). Results: $visResults"
}
if ($CaptureProfile -and (!(Test-Path -LiteralPath $visProfile) -or (Get-Item -LiteralPath $visProfile).Length -eq 0)) {
    throw "Missing Unity profile. Inspect $visLogPath"
}
Write-Output "Passed all $($visCases.Count) Visibility $Mode cases on Unity 6000.2.6f2. XML: $visXmlPath"
