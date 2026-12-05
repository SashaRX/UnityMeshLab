#requires -Version 5.1
<#
.SYNOPSIS
Run the targeted FBX channel-write EditMode regressions in a new, isolated Unity project.
.PARAMETER PackagePath
Local UnityMeshLab checkout containing the tests. Defaults to this script's package.
Only the package's code, plugins and shaders are copied; the checkout is not modified.
.PARAMETER UnityEditor
Unity 6000.2.6f2 editor executable. Override if Unity Hub uses another install directory.
.PARAMETER ArtifactsPath
Parent directory for a new GUID-named results folder. Defaults to the temporary
project's Results folder. Existing XML/log files are never overwritten.
.PARAMETER TimeoutSeconds
Maximum time for package import, compilation and the tests, in seconds.
.EXAMPLE
& .\Tools~\run-fbx-channel-write-tests.ps1 -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' -ArtifactsPath 'C:\Temp\MeshLab-tests'
.NOTES
Requires an activated Unity 6000.2.6f2 installation and package registry access (or
cached packages). The temporary project and its results are retained for diagnosis.
No game project, game FBX, Git branch or remote is modified.
#>
[CmdletBinding()]
param(
    [string]$PackagePath = (Split-Path -Parent $PSScriptRoot),
    [string]$UnityEditor = "$env:ProgramFiles\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe",
    [string]$ArtifactsPath,
    [ValidateRange(60, 7200)][int]$TimeoutSeconds = 1200
)

$ErrorActionPreference = 'Stop'
$fbxPackage = (Resolve-Path -LiteralPath $PackagePath).Path
$fbxUnity = (Resolve-Path -LiteralPath $UnityEditor).Path
$fbxPackageInfo = Get-Content -LiteralPath (Join-Path $fbxPackage 'package.json') -Raw | ConvertFrom-Json
if ($fbxPackageInfo.name -ne 'com.sasharx.unitymeshlab') { throw 'PackagePath must point to UnityMeshLab.' }
if (!(Test-Path -LiteralPath (Join-Path $fbxPackage 'Tests/Editor/FbxChannelWriteTests.cs'))) {
    throw 'PackagePath does not contain FbxChannelWriteTests.cs; apply the regression patch first.'
}
if (!(Select-String -LiteralPath (Join-Path $fbxPackage 'Tests/Editor/FbxChannelWriteTests.cs') -Pattern 'VertexAo_ApplySaveProjectExportReimportPreservesChannels' -Quiet)) {
    throw 'PackagePath does not contain the PR #508 AO regressions; apply the regression patch first.'
}

$fbxRunName = 'UnityMeshLab-FbxChannelWrite-' + [Guid]::NewGuid().ToString('N')
$fbxProject = Join-Path ([IO.Path]::GetTempPath()) $fbxRunName
$fbxSnapshot = Join-Path $fbxProject 'LocalPackages/com.sasharx.unitymeshlab'
$fbxResults = if ($ArtifactsPath) {
    Join-Path ([IO.Path]::GetFullPath($ArtifactsPath)) $fbxRunName
} else {
    Join-Path $fbxProject 'Results'
}
foreach ($fbxDirectory in @('Assets', 'Packages', 'ProjectSettings', 'LocalPackages/com.sasharx.unitymeshlab')) {
    New-Item -ItemType Directory -Path (Join-Path $fbxProject $fbxDirectory) -Force | Out-Null
}
New-Item -ItemType Directory -Path $fbxResults -Force | Out-Null
foreach ($fbxFolder in @('Editor', 'Tests', 'Runtime', 'Plugins', 'Shaders')) {
    $fbxSource = Join-Path $fbxPackage $fbxFolder
    if (Test-Path -LiteralPath $fbxSource) { Copy-Item -LiteralPath $fbxSource -Destination $fbxSnapshot -Recurse }
    if (Test-Path -LiteralPath ($fbxSource + '.meta')) { Copy-Item -LiteralPath ($fbxSource + '.meta') -Destination $fbxSnapshot }
}
Copy-Item -LiteralPath (Join-Path $fbxPackage 'package.json') -Destination $fbxSnapshot

# Match the existing isolated consumer in prepare-transfer-benchmark.ps1; include
# AI and texture download modules because the complete Editor assembly compiles.
$fbxManifest = @{
    dependencies = @{
        'com.sasharx.unitymeshlab' = 'file:' + $fbxSnapshot.Replace('\', '/')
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
$fbxManifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $fbxProject 'Packages/manifest.json') -Encoding UTF8
'm_EditorVersion: 6000.2.6f2' | Set-Content -LiteralPath (Join-Path $fbxProject 'ProjectSettings/ProjectVersion.txt') -Encoding UTF8
$fbxXmlPath = Join-Path $fbxResults 'tests.xml'
$fbxLogPath = Join-Path $fbxResults 'unity.log'
$fbxFixture = 'SashaRX.UnityMeshLab.Tests.FbxChannelWriteTests'
# The full fixture also contains optional real-model tests. Restrict this run to
# the 16 AO cases and 9 existing controls, all using temporary or in-memory data.
$fbxFilter = @("$fbxFixture.VertexAo_",
    "$fbxFixture.DocumentWriteDetectsTransferGeometryWithoutEnablingReadWrite",
    "$fbxFixture.Save_TakesAChannelTheToolWroteEvenWhenTheImportedMeshHoldsItToo") -join ';'
Write-Output "Temporary Unity project: $fbxProject"
Write-Output "Results: $fbxResults"

# -quit exits before the Test Runner finishes; -runSynchronously filters out
# coroutine tests. Neither belongs in this command. Test Runner exits itself.
$fbxArguments = @('-batchmode', '-nographics', '-projectPath', $fbxProject,
    '-runTests', '-testPlatform', 'EditMode', '-testFilter', $fbxFilter,
    '-testResults', $fbxXmlPath, '-logFile', $fbxLogPath)
$fbxStart = New-Object Diagnostics.ProcessStartInfo
$fbxStart.FileName = $fbxUnity
$fbxStart.UseShellExecute = $false
$fbxStart.CreateNoWindow = $true
# All values are fixed flags or complete file paths (none end in a separator).
# Explicit quoting also works with Windows PowerShell 5.1 / .NET Framework.
$fbxStart.Arguments = ($fbxArguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
$fbxProcess = $null
try {
    $fbxProcess = [Diagnostics.Process]::Start($fbxStart)
    if (!$fbxProcess.WaitForExit($TimeoutSeconds * 1000)) {
        throw "Unity timed out after $TimeoutSeconds seconds. Inspect $fbxLogPath"
    }
    $fbxExitCode = $fbxProcess.ExitCode
} finally {
    if ($fbxProcess) {
        if (!$fbxProcess.HasExited) { $fbxProcess.Kill(); $fbxProcess.WaitForExit() }
        $fbxProcess.Dispose()
    }
}

if (!(Test-Path -LiteralPath $fbxXmlPath)) {
    throw "Unity produced no test XML (exit $fbxExitCode). Inspect $fbxLogPath"
}
[xml]$fbxXml = Get-Content -LiteralPath $fbxXmlPath -Raw
$fbxCases = @($fbxXml.SelectNodes("//test-case[starts-with(@fullname,'$fbxFixture.')]"))
if ($fbxCases.Count -eq 0) { throw "The regression fixture did not execute. Inspect $fbxXmlPath and $fbxLogPath" }
$fbxAoCases = @($fbxXml.SelectNodes("//test-case[starts-with(@fullname,'$fbxFixture.VertexAo_')]"))
if ($fbxAoCases.Count -ne 16) {
    throw "Expected all 16 PR #508 AO regression cases, found $($fbxAoCases.Count). Check FBX Exporter, test compilation and $fbxXmlPath"
}
$fbxTransferCases = @($fbxXml.SelectNodes("//test-case[starts-with(@fullname,'$fbxFixture.DocumentWriteDetectsTransferGeometryWithoutEnablingReadWrite')]"))
$fbxMarkerCases = @($fbxXml.SelectNodes("//test-case[@fullname='$fbxFixture.Save_TakesAChannelTheToolWroteEvenWhenTheImportedMeshHoldsItToo']"))
if ($fbxTransferCases.Count -ne 8 -or $fbxMarkerCases.Count -ne 1 -or $fbxCases.Count -ne 25) {
    throw "Expected 25 cases: 16 AO, 8 transfer and 1 written-channel control. Found $($fbxCases.Count) total, $($fbxTransferCases.Count) transfer and $($fbxMarkerCases.Count) marker. Inspect $fbxXmlPath"
}
$fbxNotPassed = @($fbxCases | Where-Object { $_.result -ne 'Passed' })
foreach ($fbxCase in $fbxNotPassed) { Write-Output "$($fbxCase.result): $($fbxCase.fullname) $($fbxCase.InnerText.Trim())" }
if ($fbxExitCode -ne 0 -or $fbxXml.'test-run'.result -ne 'Passed' -or $fbxNotPassed.Count -ne 0) {
    throw "FBX channel-write regressions failed, skipped or were inconclusive (Unity exit $fbxExitCode). Results: $fbxResults"
}
Write-Output "Passed $($fbxCases.Count) FBX channel-write cases, including all $($fbxAoCases.Count) PR #508 AO regressions. XML: $fbxXmlPath"
