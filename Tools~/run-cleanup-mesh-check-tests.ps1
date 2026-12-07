#requires -Version 5.1
<#
.SYNOPSIS
Run the Cleanup mesh-row regressions in a new, isolated Unity project.
.PARAMETER PackagePath
Local UnityMeshLab checkout containing the regression patch. Defaults to this
script's package. The package is copied; its working tree is not modified.
.PARAMETER UnityEditor
Unity editor executable. Defaults to UNITY_EDITOR_PATH when set, otherwise the
standard Unity Hub installation of Unity 6000.2.6f2 on Windows.
.PARAMETER ArtifactsPath
Parent directory for a new GUID-named results folder. Defaults to the temporary
project's Results directory. Existing files are never overwritten.
.PARAMETER TimeoutSeconds
Maximum time for package import, compilation and the tests, in seconds.
.EXAMPLE
& .\Tools~\run-cleanup-mesh-check-tests.ps1 -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' -ArtifactsPath 'C:\Temp\MeshLab-Cleanup-Tests'
.NOTES
Requires an activated Unity installation and package registry access or cached
packages. The temporary project, copied package, test XML and logs are retained.
Tests use generated meshes and temporary test assets; no game project is opened.
#>
[CmdletBinding()]
param(
    [string]$PackagePath = (Split-Path -Parent $PSScriptRoot),
    [string]$UnityEditor = $(if ($env:UNITY_EDITOR_PATH) { $env:UNITY_EDITOR_PATH } else { "$env:ProgramFiles\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe" }),
    [string]$ArtifactsPath,
    [ValidateRange(60, 7200)][int]$TimeoutSeconds = 1200
)

$ErrorActionPreference = 'Stop'
$cleanupPackage = (Resolve-Path -LiteralPath $PackagePath).Path
$cleanupUnity = (Resolve-Path -LiteralPath $UnityEditor).Path
$cleanupPackageInfo = Get-Content -LiteralPath (Join-Path $cleanupPackage 'package.json') -Raw | ConvertFrom-Json
if ($cleanupPackageInfo.name -ne 'com.sasharx.unitymeshlab') { throw 'PackagePath must point to UnityMeshLab.' }
$cleanupFixtureNames = @('CleanupMeshCheckTests', 'CleanupMeshCheckHighlightTests', 'CleanupMeshCheckUndoTests', 'CleanupMeshDefectRowTests', 'MeshDefectsTests')
$cleanupExpectedCases = @{
    'SashaRX.UnityMeshLab.Tests.CleanupMeshCheckTests' = 24
    'SashaRX.UnityMeshLab.Tests.CleanupMeshCheckHighlightTests' = 16
    'SashaRX.UnityMeshLab.Tests.CleanupMeshCheckUndoTests' = 4
    'SashaRX.UnityMeshLab.Tests.CleanupMeshDefectRowTests' = 13
    'SashaRX.UnityMeshLab.Tests.MeshDefectsTests' = 13
}
foreach ($cleanupName in $cleanupFixtureNames) {
    if (!(Test-Path -LiteralPath (Join-Path $cleanupPackage "Tests/Editor/$cleanupName.cs"))) {
        throw "PackagePath does not contain $cleanupName.cs; apply the regression patch first."
    }
}

$cleanupRunName = 'UnityMeshLab-CleanupMeshChecks-' + [Guid]::NewGuid().ToString('N')
$cleanupProject = Join-Path ([IO.Path]::GetTempPath()) $cleanupRunName
$cleanupSnapshot = Join-Path $cleanupProject 'LocalPackages/com.sasharx.unitymeshlab'
$cleanupResults = if ($ArtifactsPath) {
    Join-Path ([IO.Path]::GetFullPath($ArtifactsPath)) $cleanupRunName
} else {
    Join-Path $cleanupProject 'Results'
}
foreach ($cleanupDirectory in @('Assets', 'Packages', 'ProjectSettings', 'LocalPackages/com.sasharx.unitymeshlab')) {
    New-Item -ItemType Directory -Path (Join-Path $cleanupProject $cleanupDirectory) -Force | Out-Null
}
New-Item -ItemType Directory -Path $cleanupResults -Force | Out-Null
foreach ($cleanupFolder in @('Editor', 'Tests', 'Runtime', 'Plugins', 'Shaders')) {
    $cleanupSource = Join-Path $cleanupPackage $cleanupFolder
    if (Test-Path -LiteralPath $cleanupSource) { Copy-Item -LiteralPath $cleanupSource -Destination $cleanupSnapshot -Recurse }
    if (Test-Path -LiteralPath ($cleanupSource + '.meta')) { Copy-Item -LiteralPath ($cleanupSource + '.meta') -Destination $cleanupSnapshot }
}
Copy-Item -LiteralPath (Join-Path $cleanupPackage 'package.json') -Destination $cleanupSnapshot

# The full Editor assembly compiles in this consumer, including the FBX and
# texture download code. Keep its module set aligned with the existing runner.
$cleanupManifest = @{
    dependencies = @{
        'com.sasharx.unitymeshlab' = 'file:' + $cleanupSnapshot.Replace('\', '/')
        'com.unity.test-framework' = '1.6.0'
        'com.unity.formats.fbx' = '5.1.5'
        'com.unity.modules.ai' = '1.0.0'
        'com.unity.modules.physics' = '1.0.0'
        'com.unity.modules.imgui' = '1.0.0'
        'com.unity.modules.ui' = '1.0.0'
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
$cleanupManifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $cleanupProject 'Packages/manifest.json') -Encoding UTF8
'm_EditorVersion: 6000.2.6f2' | Set-Content -LiteralPath (Join-Path $cleanupProject 'ProjectSettings/ProjectVersion.txt') -Encoding UTF8
$cleanupXmlPath = Join-Path $cleanupResults 'tests.xml'
$cleanupLogPath = Join-Path $cleanupResults 'unity.log'
$cleanupFixtures = @($cleanupFixtureNames | ForEach-Object { "SashaRX.UnityMeshLab.Tests.$_" })
$cleanupFilter = $cleanupFixtures -join ';'
@{
    package = $cleanupPackage
    packageVersion = $cleanupPackageInfo.version
    snapshot = $cleanupSnapshot
    unityEditor = $cleanupUnity
    testFilter = $cleanupFilter
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $cleanupResults 'run-info.json') -Encoding UTF8
Write-Output "Temporary Unity project: $cleanupProject"
Write-Output "Results: $cleanupResults"

# Test Runner exits itself. -quit can exit before results are written, and
# -runSynchronously filters out coroutine tests; neither is used here.
$cleanupArguments = @('-batchmode', '-nographics', '-projectPath', $cleanupProject,
    '-runTests', '-testPlatform', 'EditMode', '-testFilter', $cleanupFilter,
    '-testResults', $cleanupXmlPath, '-logFile', $cleanupLogPath)
$cleanupStart = New-Object Diagnostics.ProcessStartInfo
$cleanupStart.FileName = $cleanupUnity
$cleanupStart.UseShellExecute = $false
$cleanupStart.CreateNoWindow = $true
# Windows PowerShell 5.1 has no ProcessStartInfo.ArgumentList. These arguments
# are fixed flags or complete file paths, with no trailing directory separator.
$cleanupStart.Arguments = ($cleanupArguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
$cleanupProcess = $null
try {
    $cleanupProcess = [Diagnostics.Process]::Start($cleanupStart)
    if (!$cleanupProcess.WaitForExit($TimeoutSeconds * 1000)) {
        throw "Unity timed out after $TimeoutSeconds seconds. Inspect $cleanupLogPath"
    }
    $cleanupExitCode = $cleanupProcess.ExitCode
} finally {
    if ($cleanupProcess) {
        if (!$cleanupProcess.HasExited) { $cleanupProcess.Kill(); $cleanupProcess.WaitForExit() }
        $cleanupProcess.Dispose()
    }
}

if (!(Test-Path -LiteralPath $cleanupXmlPath)) {
    throw "Unity produced no test XML (exit $cleanupExitCode). Inspect $cleanupLogPath"
}
[xml]$cleanupXml = Get-Content -LiteralPath $cleanupXmlPath -Raw
$cleanupCases = @()
foreach ($cleanupFixture in $cleanupFixtures) {
    $cleanupFixtureCases = @($cleanupXml.SelectNodes("//test-case[starts-with(@fullname,'$cleanupFixture.')]"))
    if ($cleanupFixtureCases.Count -ne $cleanupExpectedCases[$cleanupFixture]) {
        throw "Expected $($cleanupExpectedCases[$cleanupFixture]) cases in $cleanupFixture, found $($cleanupFixtureCases.Count). Inspect $cleanupXmlPath and $cleanupLogPath"
    }
    $cleanupCases += $cleanupFixtureCases
    Write-Output "$cleanupFixture : $($cleanupFixtureCases.Count) case(s)"
}
$cleanupNotPassed = @($cleanupCases | Where-Object { $_.result -ne 'Passed' })
foreach ($cleanupCase in $cleanupNotPassed) { Write-Output "$($cleanupCase.result): $($cleanupCase.fullname) $($cleanupCase.InnerText.Trim())" }
if ($cleanupExitCode -ne 0 -or $cleanupXml.'test-run'.result -ne 'Passed' -or $cleanupNotPassed.Count -ne 0) {
    throw "Cleanup mesh-check regressions failed, skipped or were inconclusive (Unity exit $cleanupExitCode). Results: $cleanupResults"
}
Write-Output "Passed $($cleanupCases.Count) Cleanup mesh-check cases. XML: $cleanupXmlPath"
