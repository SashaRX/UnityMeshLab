#requires -Version 5.1
<#
.SYNOPSIS
Run the Visibility/NavMesh, Walk into rooms and walking cache regressions in a new, isolated Unity 6000.2.6f2 project.
.PARAMETER PackagePath
UnityMeshLab checkout containing the patch. Defaults to this script's package.
The code, fixtures, plugins and shaders are copied to the temporary project.
.PARAMETER UnityEditor
Unity editor executable. Defaults to UNITY_EDITOR_PATH when set, otherwise the
standard Unity Hub installation of Unity 6000.2.6f2 on Windows.
.PARAMETER ArtifactsPath
Parent directory for a new GUID-named results folder. Defaults to the temporary
project's Results directory. Existing files are never overwritten.
.PARAMETER CaptureProfile
Record the Unity CPU timeline in profile.raw and memory statistics in unity.log.
This includes project import. Use a separate run for unprofiled timings.
.PARAMETER TimeoutSeconds
Maximum time for package import, compilation and tests, in seconds.
.EXAMPLE
& .\Tools~\run-visibility-navmesh-tests.ps1 -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' -ArtifactsPath 'C:\Temp\MeshLab-Visibility-Tests'
.NOTES
Requires an activated Unity installation and package registry access or cached
packages. The temporary project, package snapshot, XML and logs are retained.
No game project is opened; tests create and remove their own additive scenes.
Native physics and NavMesh tests are required: missing, skipped or inconclusive
cases fail the run, including a missing MESHLAB_AI_MODULE test fixture.
#>
[CmdletBinding()]
param(
    [string]$PackagePath = (Split-Path -Parent $PSScriptRoot),
    [string]$UnityEditor = $(if ($env:UNITY_EDITOR_PATH) { $env:UNITY_EDITOR_PATH } else { "$env:ProgramFiles\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe" }),
    [string]$ArtifactsPath,
    [ValidateRange(60, 7200)][int]$TimeoutSeconds = 1200,
    [switch]$CaptureProfile
)

$ErrorActionPreference = 'Stop'
$navPackage = (Resolve-Path -LiteralPath $PackagePath).Path
$navUnity = (Resolve-Path -LiteralPath $UnityEditor).Path
$navPackageInfo = Get-Content -LiteralPath (Join-Path $navPackage 'package.json') -Raw | ConvertFrom-Json
if ($navPackageInfo.name -ne 'com.sasharx.unitymeshlab') { throw 'PackagePath must point to UnityMeshLab.' }
$navExpectedCases = [ordered]@{
    'SashaRX.MeshLab.Tests.VisibilityNavMeshTests' = 11
    'SashaRX.MeshLab.Tests.ProbeNavMeshCaptureTests' = 13
    'SashaRX.MeshLab.Tests.VisibilityAnalysisTests' = 29
    'SashaRX.MeshLab.Tests.VisibilityRoomWalkTests' = 10
    'SashaRX.MeshLab.Tests.VisibilityRoomWalkPhysicsTests' = 12
    'SashaRX.MeshLab.Tests.VisibilityParkourTests' = 15
    'SashaRX.MeshLab.Tests.VisibilityWalkingReadTests' = 10
    'SashaRX.MeshLab.Tests.VisibilityWallsTests' = 4
    'SashaRX.MeshLab.Tests.VisibilityIncrementalTests' = 9
    'SashaRX.MeshLab.Tests.VisibilityCacheIntegrationTests' = 6
}
foreach ($navFixture in $navExpectedCases.Keys) {
    $navName = $navFixture.Split('.')[-1]
    if (!(Test-Path -LiteralPath (Join-Path $navPackage "Tests/Editor/$navName.cs"))) {
        throw "PackagePath does not contain $navName.cs; apply the regression patch first."
    }
}
$navTestAssembly = Get-Content -LiteralPath (Join-Path $navPackage 'Tests/Editor/SashaRX.UnityMeshLab.Tests.Editor.asmdef') -Raw | ConvertFrom-Json
if (@($navTestAssembly.versionDefines | Where-Object { $_.name -eq 'com.unity.modules.ai' -and $_.define -eq 'MESHLAB_AI_MODULE' }).Count -eq 0) {
    throw 'The test assembly must define MESHLAB_AI_MODULE for com.unity.modules.ai; apply the complete patch.'
}

$navRunName = 'UnityMeshLab-VisibilityNavMesh-' + [Guid]::NewGuid().ToString('N')
$navProject = Join-Path ([IO.Path]::GetTempPath()) $navRunName
$navSnapshot = Join-Path $navProject 'LocalPackages/com.sasharx.unitymeshlab'
$navResults = if ($ArtifactsPath) {
    Join-Path ([IO.Path]::GetFullPath($ArtifactsPath)) $navRunName
} else {
    Join-Path $navProject 'Results'
}
if ((Test-Path -LiteralPath $navProject) -or (Test-Path -LiteralPath $navResults)) {
    throw 'The generated run directory already exists. Run the script again to obtain a fresh directory.'
}
foreach ($navDirectory in @('Assets', 'Packages', 'ProjectSettings', 'LocalPackages/com.sasharx.unitymeshlab')) {
    New-Item -ItemType Directory -Path (Join-Path $navProject $navDirectory) -Force | Out-Null
}
New-Item -ItemType Directory -Path $navResults -Force | Out-Null
foreach ($navFolder in @('Editor', 'Tests', 'Runtime', 'Plugins', 'Shaders')) {
    $navSource = Join-Path $navPackage $navFolder
    if (Test-Path -LiteralPath $navSource) { Copy-Item -LiteralPath $navSource -Destination $navSnapshot -Recurse }
    if (Test-Path -LiteralPath ($navSource + '.meta')) { Copy-Item -LiteralPath ($navSource + '.meta') -Destination $navSnapshot }
}
Copy-Item -LiteralPath (Join-Path $navPackage 'package.json') -Destination $navSnapshot

# Compile the complete Editor assembly. The AI versionDefine must be enabled
# in both Editor and Tests; otherwise the native NavMesh regressions disappear.
$navManifest = @{
    dependencies = [ordered]@{
        'com.sasharx.unitymeshlab' = 'file:' + $navSnapshot.Replace('\', '/')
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
$navManifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $navProject 'Packages/manifest.json') -Encoding UTF8
'm_EditorVersion: 6000.2.6f2' | Set-Content -LiteralPath (Join-Path $navProject 'ProjectSettings/ProjectVersion.txt') -Encoding UTF8
$navXmlPath = Join-Path $navResults 'tests.xml'
$navLogPath = Join-Path $navResults 'unity.log'
$navFilter = $navExpectedCases.Keys -join ';'
@{
    package = $navPackage
    packageVersion = $navPackageInfo.version
    snapshot = $navSnapshot
    unityEditor = $navUnity
    requiredUnityVersion = '6000.2.6f2'
    testFilter = $navFilter
    captureProfile = [bool]$CaptureProfile
    expectedCases = $navExpectedCases
} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $navResults 'run-info.json') -Encoding UTF8
$navHashes = @(Get-ChildItem -LiteralPath $navSnapshot -Recurse -File | Where-Object {
    $_.Extension -eq '.cs' -or $_.Extension -eq '.asmdef' -or $_.Name -eq 'package.json'
} | ForEach-Object {
    @{ path = $_.FullName.Substring($navSnapshot.Length + 1).Replace('\', '/'); sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
})
$navHashes | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $navResults 'source-sha256.json') -Encoding UTF8
Write-Output "Temporary Unity project: $navProject"
Write-Output "Results: $navResults"

# Test Runner exits itself. -quit can stop the editor before results are written;
# -runSynchronously omits coroutine tests. Neither flag is used here.
$navArguments = @('-batchmode', '-nographics', '-projectPath', $navProject,
    '-runTests', '-testPlatform', 'EditMode', '-testFilter', $navFilter,
    '-testResults', $navXmlPath, '-logFile', $navLogPath)
if ($CaptureProfile) {
    $navProfile = Join-Path $navResults 'profile.raw'
    $navArguments += @('-profiler-enable', '-profiler-log-file', $navProfile, '-log-memory-performance-stats')
}
$navStart = New-Object Diagnostics.ProcessStartInfo
$navStart.FileName = $navUnity
$navStart.UseShellExecute = $false
$navStart.CreateNoWindow = $true
# Windows PowerShell 5.1 has no ProcessStartInfo.ArgumentList. Each argument is
# a fixed flag or a complete path; no argument ends with a directory separator.
$navStart.Arguments = ($navArguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
$navProcess = $null
try {
    $navProcess = [Diagnostics.Process]::Start($navStart)
    if (!$navProcess.WaitForExit($TimeoutSeconds * 1000)) {
        throw "Unity timed out after $TimeoutSeconds seconds. Inspect $navLogPath"
    }
    $navExitCode = $navProcess.ExitCode
} finally {
    if ($navProcess) {
        if (!$navProcess.HasExited) { $navProcess.Kill(); $navProcess.WaitForExit() }
        $navProcess.Dispose()
    }
}

if (!(Test-Path -LiteralPath $navXmlPath)) {
    throw "Unity produced no test XML (exit $navExitCode). Inspect $navLogPath"
}
if (!(Test-Path -LiteralPath $navLogPath) -or !(Select-String -LiteralPath $navLogPath -Pattern '^Initialize engine version:\s*6000\.2\.6f2(?:\s|$)' -Quiet)) {
    throw "The run did not confirm Unity 6000.2.6f2. Inspect $navLogPath"
}
[xml]$navXml = Get-Content -LiteralPath $navXmlPath -Raw
$navCases = @()
foreach ($navFixture in $navExpectedCases.Keys) {
    $navFixtureCases = @($navXml.SelectNodes("//test-case[starts-with(@fullname,'$navFixture.')]"))
    if ($navFixtureCases.Count -lt $navExpectedCases[$navFixture]) {
        throw "Expected at least $($navExpectedCases[$navFixture]) cases in $navFixture, found $($navFixtureCases.Count). Inspect $navXmlPath and $navLogPath"
    }
    $navCases += $navFixtureCases
    Write-Output "$navFixture : $($navFixtureCases.Count) case(s)"
}
$navNotPassed = @($navCases | Where-Object { $_.result -ne 'Passed' })
foreach ($navCase in $navNotPassed) { Write-Output "$($navCase.result): $($navCase.fullname) $($navCase.InnerText.Trim())" }
if ($navExitCode -ne 0 -or $navXml.'test-run'.result -ne 'Passed' -or $navNotPassed.Count -ne 0) {
    throw "Visibility/NavMesh regressions failed, skipped or were inconclusive (Unity exit $navExitCode). Results: $navResults"
}
if ($CaptureProfile -and (!(Test-Path -LiteralPath $navProfile) -or (Get-Item -LiteralPath $navProfile).Length -eq 0)) {
    throw "Missing Unity profile. Inspect $navLogPath"
}
Write-Output "Passed all $($navCases.Count) Visibility/NavMesh cases on Unity 6000.2.6f2. XML: $navXmlPath"
