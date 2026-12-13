#requires -Version 5.1
<#
.SYNOPSIS
Run the Bakery probe regressions with actual installed Bakery components in a new Unity 6000.2.6f2 project.
.PARAMETER BakeryAssetsPath
One or more installed Bakery directories beneath a Unity project's Assets directory.
Their relative Assets paths are preserved in the temporary project. Supply all vendor
directories required by that installation; the source project is never opened or edited.
Bakery is proprietary and must already be installed by the caller. It is not downloaded.
.PARAMETER PackagePath
Local UnityMeshLab checkout containing the regression patch. It is copied to a local package snapshot.
.PARAMETER UnityEditor
Activated Unity editor executable. Defaults to UNITY_EDITOR_PATH or the Windows Hub 6000.2.6f2 install.
.PARAMETER ArtifactsPath
Parent of a new GUID-named result directory. Existing result files are never overwritten.
.EXAMPLE
& .\Tools~\run-probe-bakery-tests.ps1 -BakeryAssetsPath 'D:\BakeryTest\Assets\Plugins\ftLightmaps' -ArtifactsPath 'C:\Temp\MeshLab-Bakery'
.NOTES
Requires the actual Bakery installation and its dependencies, plus registry access or cached
Unity packages. The minimal test project, source snapshots, hashes, XML and log are retained.
The strict gate rejects missing fixtures, missing cases, skips, inconclusive outcomes,
nonzero Unity exits, a different Unity version, or missing actual-component provenance.
This verifies component capture and probe integration, not a Bakery light bake on a level.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateNotNullOrEmpty()][string[]]$BakeryAssetsPath,
    [string]$PackagePath = (Split-Path -Parent $PSScriptRoot),
    [string]$UnityEditor = $(if ($env:UNITY_EDITOR_PATH) { $env:UNITY_EDITOR_PATH } else { "$env:ProgramFiles\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe" }),
    [string]$ArtifactsPath,
    [ValidateRange(60, 7200)][int]$TimeoutSeconds = 1800
)

$ErrorActionPreference = 'Stop'
$bakeryPackage = (Resolve-Path -LiteralPath $PackagePath).Path
$bakeryUnity = (Resolve-Path -LiteralPath $UnityEditor).Path
$bakeryPackageInfo = Get-Content -LiteralPath (Join-Path $bakeryPackage 'package.json') -Raw | ConvertFrom-Json
if ($bakeryPackageInfo.name -ne 'com.sasharx.unitymeshlab') { throw 'PackagePath must point to a UnityMeshLab checkout.' }
$bakeryExpected = [ordered]@{
    'SashaRX.UnityMeshLab.Tests.ProbeBakeryLightsTests' = 13
    'SashaRX.UnityMeshLab.Tests.ProbeBakeryHierarchyTests' = 31
    'SashaRX.UnityMeshLab.Tests.ProbeBakeryIntegrationTests' = 19
}
foreach ($bakeryFixture in $bakeryExpected.Keys) {
    $bakeryFile = $bakeryFixture.Split('.')[-1] + '.cs'
    if (!(Test-Path -LiteralPath (Join-Path $bakeryPackage "Tests/Editor/$bakeryFile"))) {
        throw "PackagePath lacks $bakeryFile. Apply the complete regression patch before running."
    }
}

# Keep vendor paths relative to Assets, because Bakery may locate its own files by that path.
$bakeryMappings = @()
foreach ($bakeryInput in $BakeryAssetsPath) {
    $bakerySource = Get-Item -LiteralPath (Resolve-Path -LiteralPath $bakeryInput).Path
    if (!$bakerySource.PSIsContainer -or $bakerySource.Name -eq 'Assets') {
        throw 'BakeryAssetsPath must name a vendor subdirectory beneath Assets, not the whole Assets directory.'
    }
    $bakeryAssetsRoot = $bakerySource.Parent
    while ($bakeryAssetsRoot -and $bakeryAssetsRoot.Name -ne 'Assets') { $bakeryAssetsRoot = $bakeryAssetsRoot.Parent }
    if (!$bakeryAssetsRoot) { throw "No Assets ancestor found for $bakeryInput. Pass the installed Bakery asset directory." }
    $bakeryRelative = $bakerySource.FullName.Substring($bakeryAssetsRoot.FullName.Length + 1)
    foreach ($bakeryPrior in $bakeryMappings) {
        $bakeryA = $bakeryRelative.Replace('\', '/').TrimEnd('/') + '/'
        $bakeryB = $bakeryPrior.relative.Replace('\', '/').TrimEnd('/') + '/'
        if ($bakeryA.StartsWith($bakeryB, [StringComparison]::OrdinalIgnoreCase) -or $bakeryB.StartsWith($bakeryA, [StringComparison]::OrdinalIgnoreCase)) {
            throw "BakeryAssetsPath entries overlap or collide under Assets: $bakeryRelative and $($bakeryPrior.relative)."
        }
    }
    $bakeryMappings += @{ source = $bakerySource.FullName; relative = $bakeryRelative }
}

$bakeryRun = 'UnityMeshLab-Bakery-' + [Guid]::NewGuid().ToString('N')
$bakeryProject = Join-Path ([IO.Path]::GetTempPath()) $bakeryRun
$bakerySnapshot = Join-Path $bakeryProject 'LocalPackages/com.sasharx.unitymeshlab'
$bakeryResults = if ($ArtifactsPath) { Join-Path ([IO.Path]::GetFullPath($ArtifactsPath)) $bakeryRun } else { Join-Path $bakeryProject 'Results' }
if ((Test-Path -LiteralPath $bakeryProject) -or (Test-Path -LiteralPath $bakeryResults)) { throw 'Generated run path already exists; run again to obtain a fresh path.' }
foreach ($bakeryDirectory in @('Assets', 'Packages', 'ProjectSettings', 'LocalPackages/com.sasharx.unitymeshlab')) {
    New-Item -ItemType Directory -Path (Join-Path $bakeryProject $bakeryDirectory) -Force | Out-Null
}
New-Item -ItemType Directory -Path $bakeryResults -Force | Out-Null
foreach ($bakeryFolder in @('Editor', 'Tests', 'Runtime', 'Plugins', 'Shaders')) {
    $bakerySource = Join-Path $bakeryPackage $bakeryFolder
    if (Test-Path -LiteralPath $bakerySource) { Copy-Item -LiteralPath $bakerySource -Destination $bakerySnapshot -Recurse }
    if (Test-Path -LiteralPath ($bakerySource + '.meta')) { Copy-Item -LiteralPath ($bakerySource + '.meta') -Destination $bakerySnapshot }
}
Copy-Item -LiteralPath (Join-Path $bakeryPackage 'package.json') -Destination $bakerySnapshot
foreach ($bakeryMapping in $bakeryMappings) {
    $bakeryDestination = Join-Path (Join-Path $bakeryProject 'Assets') $bakeryMapping.relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $bakeryDestination) -Force | Out-Null
    Copy-Item -LiteralPath $bakeryMapping.source -Destination $bakeryDestination -Recurse
    if (Test-Path -LiteralPath ($bakeryMapping.source + '.meta')) {
        Copy-Item -LiteralPath ($bakeryMapping.source + '.meta') -Destination ($bakeryDestination + '.meta')
    }
}

$bakeryManifest = @{
    dependencies = [ordered]@{
        'com.sasharx.unitymeshlab' = 'file:' + $bakerySnapshot.Replace('\', '/')
        'com.unity.test-framework' = '1.6.0'
        'com.unity.formats.fbx' = '5.1.5'
        'com.unity.modules.ai' = '1.0.0'
        'com.unity.modules.physics' = '1.0.0'
        'com.unity.modules.particlesystem' = '1.0.0'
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
$bakeryManifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $bakeryProject 'Packages/manifest.json') -Encoding UTF8
'm_EditorVersion: 6000.2.6f2' | Set-Content -LiteralPath (Join-Path $bakeryProject 'ProjectSettings/ProjectVersion.txt') -Encoding UTF8
$bakeryXmlPath = Join-Path $bakeryResults 'tests.xml'
$bakeryLogPath = Join-Path $bakeryResults 'unity.log'
$bakeryFilter = $bakeryExpected.Keys -join ';'
@{
    package = $bakeryPackage
    packageVersion = $bakeryPackageInfo.version
    packageSnapshot = $bakerySnapshot
    bakerySources = $bakeryMappings
    project = $bakeryProject
    unityEditor = $bakeryUnity
    requiredUnityVersion = '6000.2.6f2'
    expectedCases = $bakeryExpected
    testFilter = $bakeryFilter
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $bakeryResults 'run-info.json') -Encoding UTF8
$bakeryHashes = @(foreach ($bakeryRoot in @($bakerySnapshot, (Join-Path $bakeryProject 'Assets'))) {
    Get-ChildItem -LiteralPath $bakeryRoot -Recurse -File | Where-Object {
        $_.Extension -in @('.cs', '.asmdef', '.dll', '.meta') -or $_.Name -eq 'package.json'
    } | ForEach-Object {
        @{ path = $_.FullName.Substring($bakeryProject.Length + 1).Replace('\', '/'); sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
    }
})
$bakeryHashes | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $bakeryResults 'source-sha256.json') -Encoding UTF8
Write-Output "Temporary test project: $bakeryProject"
Write-Output "Results: $bakeryResults"

# The Test Runner exits itself. -quit and -runSynchronously can terminate/omit tests.
$bakeryArguments = @('-batchmode', '-nographics', '-projectPath', $bakeryProject, '-runTests', '-testPlatform', 'EditMode',
    '-testFilter', $bakeryFilter, '-testResults', $bakeryXmlPath, '-logFile', $bakeryLogPath)
$bakeryStart = New-Object Diagnostics.ProcessStartInfo
$bakeryStart.FileName = $bakeryUnity
$bakeryStart.UseShellExecute = $false
$bakeryStart.CreateNoWindow = $true
$bakeryStart.WorkingDirectory = $bakeryProject
# Each argument is a fixed flag or a complete path without a trailing separator.
$bakeryStart.Arguments = ($bakeryArguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
$bakeryProcess = $null
try {
    $bakeryProcess = [Diagnostics.Process]::Start($bakeryStart)
    if (!$bakeryProcess.WaitForExit($TimeoutSeconds * 1000)) { throw "Unity timed out after $TimeoutSeconds seconds. Inspect $bakeryLogPath" }
    $bakeryExit = $bakeryProcess.ExitCode
} finally {
    if ($bakeryProcess) {
        if (!$bakeryProcess.HasExited) { $bakeryProcess.Kill(); $bakeryProcess.WaitForExit() }
        $bakeryProcess.Dispose()
    }
}

if (!(Test-Path -LiteralPath $bakeryXmlPath)) { throw "Unity produced no test XML (exit $bakeryExit). Inspect $bakeryLogPath" }
if (!(Test-Path -LiteralPath $bakeryLogPath) -or !(Select-String -LiteralPath $bakeryLogPath -Pattern '^Initialize engine version:\s*6000\.2\.6f2(?:\s|$)' -Quiet)) {
    throw "The run did not confirm Unity 6000.2.6f2. Inspect $bakeryLogPath"
}
[xml]$bakeryXml = Get-Content -LiteralPath $bakeryXmlPath -Raw
$bakeryCases = @()
foreach ($bakeryFixture in $bakeryExpected.Keys) {
    $bakeryFixtureCases = @($bakeryXml.SelectNodes("//test-case[starts-with(@fullname,'$bakeryFixture.')]"))
    if ($bakeryFixtureCases.Count -ne $bakeryExpected[$bakeryFixture]) {
        throw "Expected $($bakeryExpected[$bakeryFixture]) cases in $bakeryFixture, found $($bakeryFixtureCases.Count). Inspect $bakeryXmlPath"
    }
    $bakeryCases += $bakeryFixtureCases
}
$bakeryNotPassed = @($bakeryCases | Where-Object { $_.result -ne 'Passed' })
foreach ($bakeryCase in $bakeryNotPassed) { Write-Output "$($bakeryCase.result): $($bakeryCase.fullname) $($bakeryCase.InnerText.Trim())" }
if ($bakeryExit -ne 0 -or $bakeryXml.'test-run'.result -ne 'Passed' -or $bakeryNotPassed.Count -ne 0) {
    throw "Bakery regressions failed, skipped or were inconclusive (Unity exit $bakeryExit). Results: $bakeryResults"
}
$bakeryOutput = ($bakeryXml.SelectNodes('//output') | ForEach-Object { $_.InnerText }) -join "`n"
if ($bakeryOutput -notmatch 'BAKERY_UNITY_VERSION\|6000\.2\.6f2(?:\s|$)') { throw 'The actual-component fixture did not record Unity 6000.2.6f2.' }
foreach ($bakeryType in @('BakeryPointLight', 'BakeryLightMesh', 'BakeryDirectLight', 'BakerySkyLight')) {
    if ($bakeryOutput -notmatch ("BAKERY_COMPONENT\|name=" + $bakeryType + '\|assembly=.+\|script=.+\|sha256=[0-9a-f]{64}')) {
        throw "No actual-component provenance/hash was recorded for $bakeryType. Inspect $bakeryXmlPath"
    }
}
$bakeryOutput | Set-Content -LiteralPath (Join-Path $bakeryResults 'component-provenance.txt') -Encoding UTF8
Write-Output "Passed all $($bakeryCases.Count) Bakery cases with actual installed components on Unity 6000.2.6f2. XML: $bakeryXmlPath"
