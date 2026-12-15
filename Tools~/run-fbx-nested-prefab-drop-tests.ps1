#requires -Version 7.0
<#
.SYNOPSIS
Run the implicit nested-prefab deletion regressions in an isolated Unity 6000.2.6f2 project.
.DESCRIPTION
Creates an empty template and delegates package copying, Unity execution, timeout
and project cleanup to run-editmode-tests.ps1. No game project or Assets are used.
Both FbxNestedPrefabDropTests cases must pass; absent, skipped or inconclusive
cases and any other Unity version fail the run. Requires an activated editor and
package registry access or cached packages.
.PARAMETER Root
UnityMeshLab checkout containing the regression fixture. Defaults to this checkout.
.PARAMETER UnityPath
Path to the Unity 6000.2.6f2 editor executable.
.PARAMETER Output
Parent directory for a new GUID-named result directory. XML, Unity log, run
metadata and fixture diagnostic YAML are retained there, including on failure.
.EXAMPLE
pwsh -NoProfile -File 'Tools~/run-fbx-nested-prefab-drop-tests.ps1' -UnityPath 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' -Output 'C:\Temp\MeshLab-PR900'
#>
[CmdletBinding()]
param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [Parameter(Mandatory)][string]$UnityPath,
    [Parameter(Mandatory)][string]$Output,
    [ValidateRange(60, 7200)][int]$TimeoutSeconds = 1800
)

$ErrorActionPreference = 'Stop'
$dropRoot = (Resolve-Path -LiteralPath $Root).ProviderPath
$dropUnity = (Resolve-Path -LiteralPath $UnityPath).ProviderPath
if (!(Test-Path -LiteralPath $dropUnity -PathType Leaf)) { throw "Unity executable missing: $dropUnity" }
$dropHelper = Join-Path $dropRoot 'Tools~/run-editmode-tests.ps1'
$dropFixtureFile = Join-Path $dropRoot 'Tests/Editor/FbxNestedPrefabDropTests.cs'
foreach ($dropRequired in @($dropHelper, $dropFixtureFile)) {
    if (!(Test-Path -LiteralPath $dropRequired -PathType Leaf)) { throw "Required regression file missing: $dropRequired" }
}
$dropPackage = Get-Content -LiteralPath (Join-Path $dropRoot 'package.json') -Raw | ConvertFrom-Json
if ($dropPackage.name -ne 'com.sasharx.unitymeshlab') { throw 'Root must point to UnityMeshLab.' }
if ($dropPackage.dependencies.'com.unity.formats.fbx' -ne '5.1.5') {
    throw 'This reproduction pins FBX Exporter 5.1.5, matching the reviewed package; review the manifest pins before running another version.'
}

$dropRunId = [Guid]::NewGuid().ToString('N')
$dropTemporary = Join-Path ([IO.Path]::GetTempPath()) ('UnityMeshLab-FbxNestedDrop-' + $dropRunId)
$dropTemplate = Join-Path $dropTemporary 'template'
$dropResults = Join-Path ([IO.Path]::GetFullPath($Output)) ('FbxNestedPrefabDrop-' + $dropRunId)
$dropDiagnostics = Join-Path $dropResults 'diagnostics'
$dropFixture = 'SashaRX.UnityMeshLab.Tests.FbxNestedPrefabDropTests'
$dropMethod = $dropFixture + '.RemovingNestedInstancePreservesLiveReferencesAndNeighbors'
$dropExpectedCases = @("$dropMethod(False)", "$dropMethod(True)")

# Refuse output/source overlap before creating anything. The helper also checks
# its own generated project and result paths before copying or clearing files.
function Test-DropPathOverlap([string]$a, [string]$b) {
    $separator = [IO.Path]::DirectorySeparatorChar
    $a = [IO.Path]::GetFullPath($a).TrimEnd('\', '/') + $separator
    $b = [IO.Path]::GetFullPath($b).TrimEnd('\', '/') + $separator
    return $a.StartsWith($b, [StringComparison]::OrdinalIgnoreCase) -or $b.StartsWith($a, [StringComparison]::OrdinalIgnoreCase)
}
if ((Test-DropPathOverlap $dropResults $dropRoot) -or
    (Test-DropPathOverlap $dropTemporary $dropRoot) -or
    (Test-DropPathOverlap $dropResults $dropTemporary)) {
    throw 'The generated project and output must be outside the checkout and separate from one another.'
}
if ((Test-Path -LiteralPath $dropTemporary) -or (Test-Path -LiteralPath $dropResults)) {
    throw 'Generated run directory already exists; retry to obtain a fresh run ID.'
}

$dropPreviousArtifacts = [Environment]::GetEnvironmentVariable('MESHLAB_NESTED_DROP_ARTIFACTS', 'Process')
try {
    foreach ($dropFolder in @('Assets', 'Packages', 'ProjectSettings')) {
        New-Item -ItemType Directory -Path (Join-Path $dropTemplate $dropFolder) -Force | Out-Null
    }
    New-Item -ItemType Directory -Path $dropDiagnostics -Force | Out-Null
    # Match the existing isolated runners. ParticleSystem is needed by the
    # current FbxNodeRenameTests even though this run filters to the new fixture.
    # Exporter 5.1.5 declares Autodesk 5.1.1 and Timeline 1.7.1; pin both here.
    $dropManifest = @{
        dependencies = [ordered]@{
            'com.unity.test-framework' = '1.6.0'
            'com.unity.formats.fbx' = '5.1.5'
            'com.autodesk.fbx' = '5.1.1'
            'com.unity.timeline' = '1.7.1'
            'com.unity.modules.ai' = '1.0.0'
            'com.unity.modules.physics' = '1.0.0'
            'com.unity.modules.terrain' = '1.0.0'
            'com.unity.modules.terrainphysics' = '1.0.0'
            'com.unity.modules.particlesystem' = '1.0.0'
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
    $dropManifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $dropTemplate 'Packages/manifest.json') -Encoding utf8
    Copy-Item -LiteralPath (Join-Path $dropTemplate 'Packages/manifest.json') -Destination (Join-Path $dropResults 'template-manifest.json')
    'm_EditorVersion: 6000.2.6f2' | Set-Content -LiteralPath (Join-Path $dropTemplate 'ProjectSettings/ProjectVersion.txt') -Encoding utf8
    @{
        startedUtc = [DateTime]::UtcNow.ToString('o')
        packageRoot = $dropRoot
        packageVersion = $dropPackage.version
        packageSha256 = (Get-FileHash -LiteralPath (Join-Path $dropRoot 'package.json') -Algorithm SHA256).Hash
        fixtureSha256 = (Get-FileHash -LiteralPath $dropFixtureFile -Algorithm SHA256).Hash
        helperSha256 = (Get-FileHash -LiteralPath $dropHelper -Algorithm SHA256).Hash
        unityPath = $dropUnity
        requiredUnityVersion = '6000.2.6f2'
        testFilter = $dropFixture
        expectedCases = $dropExpectedCases
        diagnostics = $dropDiagnostics
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $dropResults 'run-info.json') -Encoding utf8
    [Environment]::SetEnvironmentVariable('MESHLAB_NESTED_DROP_ARTIFACTS', $dropDiagnostics, 'Process')
    Write-Output "Results: $dropResults"
    & $dropHelper -Root $dropRoot -TemplateProject $dropTemplate -UnityPath $dropUnity -Output $dropResults `
        -TestFilter $dropFixture -TimeoutSeconds $TimeoutSeconds -WorkRoot (Join-Path $dropTemporary 'work')

    $dropXmlPath = Join-Path $dropResults 'tests.xml'
    $dropLogPath = Join-Path $dropResults 'unity.log'
    if (!(Test-Path -LiteralPath $dropXmlPath -PathType Leaf)) { throw "Unity wrote no tests.xml; see $dropLogPath" }
    if (!(Test-Path -LiteralPath $dropLogPath -PathType Leaf)) { throw 'Unity log is missing; the required editor version cannot be verified.' }
    $dropVersion = [regex]::Match((Get-Content -LiteralPath $dropLogPath -Raw), '(?m)^Initialize engine version:\s*(\S+)')
    if (!$dropVersion.Success -or $dropVersion.Groups[1].Value -ne '6000.2.6f2') {
        throw "Expected Unity 6000.2.6f2, log reports '$($dropVersion.Groups[1].Value)'; see $dropLogPath"
    }
    $dropXml = [xml]::new()
    $dropXml.Load($dropXmlPath)
    $dropSummary = $dropXml.DocumentElement
    if ($dropSummary.LocalName -ne 'test-run') { throw 'tests.xml has no NUnit test-run root.' }
    $dropCases = @($dropXml.SelectNodes('//test-case'))
    $dropCaseNames = @($dropCases | ForEach-Object { $_.GetAttribute('fullname') })
    if ($dropCases.Count -ne $dropExpectedCases.Count -or
        @($dropExpectedCases | Where-Object { $_ -notin $dropCaseNames }).Count -ne 0) {
        throw "Expected both cleanup=False/True regression cases, found $($dropCases.Count); check FBX Exporter/test defines and $dropXmlPath"
    }
    if ($dropSummary.GetAttribute('result') -ne 'Passed' -or
        $dropSummary.GetAttribute('total') -ne '2' -or $dropSummary.GetAttribute('passed') -ne '2' -or
        $dropSummary.GetAttribute('failed') -ne '0' -or $dropSummary.GetAttribute('skipped') -ne '0' -or
        $dropSummary.GetAttribute('inconclusive') -ne '0' -or
        @($dropCases | Where-Object { $_.GetAttribute('result') -ne 'Passed' }).Count -ne 0) {
        throw "Nested-prefab regressions failed, skipped or were inconclusive; see $dropXmlPath"
    }
    Write-Output "Passed both nested-prefab deletion cases on Unity 6000.2.6f2. XML: $dropXmlPath"
} finally {
    [Environment]::SetEnvironmentVariable('MESHLAB_NESTED_DROP_ARTIFACTS', $dropPreviousArtifacts, 'Process')
    # Only our GUID-named template/work tree is temporary; diagnostic YAML and
    # the helper's copied XML/log live outside it and survive failed assertions.
    if (Test-Path -LiteralPath $dropTemporary) {
        try { Remove-Item -LiteralPath $dropTemporary -Recurse -Force }
        catch { Write-Warning "Generated template cleanup failed: $($_.Exception.Message)" }
    }
    Write-Output "Artifacts retained at: $dropResults"
}
