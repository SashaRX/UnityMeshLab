#requires -Version 7.0
<#
.SYNOPSIS
Run the PR 943 scene-reference regressions in a new Unity 6000.2.6f2 project.
.DESCRIPTION
Builds an empty template and uses run-editmode-tests.ps1 to copy the package
into a separate generated project. No existing Unity project is opened or
modified. Tests create their own temporary FBX, sidecar, prefab and scene assets.

The run requires every selected case and every named regression to pass. Missing
fixtures, skipped cases, an empty run, another Unity version, compile failures
and a missing result file fail the command. XML, the editor log, exact dependency
pins, source hashes and run metadata remain in a new output directory on failure.
Requires PowerShell 7 and an activated Unity 6000.2.6f2 editor; UPM packages must
be cached or available from the Unity registry.
.PARAMETER Root
UnityMeshLab checkout with the complete regression patch applied.
.PARAMETER ExpectedHead
Optional exact commit check; local uncommitted changes are included and hashed.
.PARAMETER Output
Parent of a fresh GUID-named result directory, outside the source checkout.
.EXAMPLE
pwsh -NoProfile -File 'Tools~/run-fbx-scene-reference-tests.ps1' -UnityPath 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' -Output 'C:\Temp\MeshLab-PR943'
#>
[CmdletBinding()]
param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [Parameter(Mandatory)][string]$UnityPath,
    [Parameter(Mandatory)][string]$Output,
    [string]$ExpectedHead,
    [ValidateRange(60, 7200)][int]$TimeoutSeconds = 1800
)

$ErrorActionPreference = 'Stop'
$referenceRoot = (Resolve-Path -LiteralPath $Root).ProviderPath
$referenceUnity = (Resolve-Path -LiteralPath $UnityPath).ProviderPath
if (!(Test-Path -LiteralPath $referenceUnity -PathType Leaf)) { throw "Unity executable missing: $referenceUnity" }
$referenceHelper = Join-Path $referenceRoot 'Tools~/run-editmode-tests.ps1'
$referenceFiles = @(
    'package.json',
    'Editor/Assets/FbxNodeRename.cs',
    'Editor/Tools/PivotTool.cs',
    'Tests/Editor/FbxNodeRenameTests.cs',
    'Tests/Editor/FbxNodeRenameReferenceTests.cs',
    'Tests/Editor/FbxNodeRenameReferenceTests.cs.meta',
    'Tests/Fixtures/FbxReferenceFixture.cs',
    'Tests/Fixtures/FbxReferenceFixture.cs.meta',
    'Tests/Editor/PivotHierarchyOfferTests.cs',
    'Tests/Editor/FbxSceneGenerationTests.cs',
    'Tests/Editor/FbxSceneGenerationTests.cs.meta',
    'Tools~/run-editmode-tests.ps1',
    'Tools~/run-fbx-scene-reference-tests.ps1'
)
$referenceHashes = [ordered]@{}
foreach ($referenceFile in $referenceFiles) {
    $referencePath = Join-Path $referenceRoot $referenceFile
    if (!(Test-Path -LiteralPath $referencePath -PathType Leaf)) {
        throw "Required file missing: $referenceFile. Apply the complete patch before running."
    }
    $referenceHashes[$referenceFile] = (Get-FileHash -LiteralPath $referencePath -Algorithm SHA256).Hash
}
$referencePackage = Get-Content -LiteralPath (Join-Path $referenceRoot 'package.json') -Raw | ConvertFrom-Json
if ($referencePackage.name -ne 'com.sasharx.unitymeshlab') { throw 'Root must point to the UnityMeshLab package.' }
if ($referencePackage.dependencies.'com.unity.formats.fbx' -ne '5.1.5') {
    throw 'This reproduction expects FBX Exporter 5.1.5. Review the dependency pins for another package version.'
}
$referenceHead = $null
if (Get-Command git -ErrorAction SilentlyContinue) {
    $referenceHead = (& git -C $referenceRoot rev-parse HEAD 2>$null | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) { $referenceHead = $null }
}
if ($ExpectedHead -and $referenceHead -ne $ExpectedHead) {
    throw "Expected HEAD $ExpectedHead, found '$referenceHead'."
}

$referenceFixtures = @(
    'SashaRX.UnityMeshLab.Tests.FbxNodeRenameTests',
    'SashaRX.UnityMeshLab.Tests.PivotHierarchyOfferTests',
    'SashaRX.UnityMeshLab.Tests.FbxSceneGenerationTests'
)
$referenceFixture = $referenceFixtures[0]
# Require the new regressions themselves, including their exact case counts.
# Merely executing an older version of FbxNodeRenameTests cannot pass this gate.
$referenceRequiredCases = [ordered]@{
    "$referenceFixture.APropertyReferenceAddedAfterTheSceneWalkIsFoundForMeshFilter" = 1
    "$referenceFixture.APropertyReferenceAddedAfterTheSceneWalkIsFoundForMeshCollider" = 1
    "$referenceFixture.APropertyReferenceAddedAfterTheSceneWalkIsFoundForSkinnedMeshRenderer" = 1
    "$referenceFixture.APropertyReferenceAddedAfterTheSceneWalkIsFoundInsideSerializedData" = 1
    "$referenceFixture.APropertyReferenceAddedBeforeCommitIsFoundForMeshFilter" = 1
    "$referenceFixture.APropertyReferenceAddedBeforeCommitIsFoundForMeshCollider" = 1
    "$referenceFixture.APropertyReferenceAddedBeforeCommitIsFoundForSkinnedMeshRenderer" = 1
    "$referenceFixture.APropertyReferenceAddedBeforeCommitIsFoundInsideSerializedData" = 1
    "$referenceFixture.RemovingTheLastReferenceDoesNotRefuseApply" = 1
    "$referenceFixture.AReferenceRemovedOnlyInMemoryStillAsksToSaveTheSceneWhoseFileNamesTheModel" = 1
    "$referenceFixture.RemovingOneReferenceDoesNotHideAnotherReference" = 1
    "$referenceFixture.AnAnswerAskedInOneCallNeverWalksTheWholeScene" = 1
    "$referenceFixture.ARecordedReferenceAssignedImmediatelyBeforeCommitIsFoundWithoutAnEditorUpdate" = 1
    "$referenceFixture.AReferenceAddedByTheFinalAssetSaveKeepsTheSceneSaveContinuationAndFiles" = 1
    "$referenceFixture.UndoAndRedoRefreshTheSceneAnswerBeforeTheNextEditorUpdate" = 1
    "$referenceFixture.MoreThan256UnrelatedPropertyChangesDoNotRestartSceneWalks" = 1
    "$referenceFixture.LateSidecarEntriesAreRemovedWithoutChangingKeptEntriesAndPrefabReferences" = 1
    "$referenceFixture.LateSidecarEntriesStillRefuseWhenDroppingUsesWasNotRequested" = 1
    "$referenceFixture.RemovingOneNodeKeepsSidecarForAMeshStillUsedByAnotherNode" = 1
    'SashaRX.UnityMeshLab.Tests.PivotHierarchyOfferTests.ClosingTheWindowRevokesItsAlreadyQueuedAutomaticSceneSave' = 1
    'SashaRX.UnityMeshLab.Tests.FbxSceneGenerationTests.AnAssetChangeCannotReuseTheGenerationOfAnEarlierSceneChange' = 1
    'SashaRX.UnityMeshLab.Tests.FbxSceneGenerationTests.GlobalInvalidationPreservesEveryScenesLocalGeneration' = 1
    'SashaRX.UnityMeshLab.Tests.FbxSceneGenerationTests.ALocalStructureChangeInvalidatesOnlyItsOwnScene' = 1
    'SashaRX.UnityMeshLab.Tests.FbxSceneGenerationTests.AMoveBetweenScenesInvalidatesBothSceneAnswers' = 1
    'SashaRX.UnityMeshLab.Tests.FbxSceneGenerationTests.AChangedSerializedArrayRetiresOnlyItsActiveIterator' = 1
    'SashaRX.UnityMeshLab.Tests.FbxSceneGenerationTests.AnUnrelatedPropertyChangeDoesNotRetireTheActiveSerializedIterator' = 1
}

function Test-ReferencePathOverlap([string]$a, [string]$b) {
    $separator = [IO.Path]::DirectorySeparatorChar
    $a = [IO.Path]::GetFullPath($a).TrimEnd('\', '/') + $separator
    $b = [IO.Path]::GetFullPath($b).TrimEnd('\', '/') + $separator
    return $a.StartsWith($b, [StringComparison]::OrdinalIgnoreCase) -or $b.StartsWith($a, [StringComparison]::OrdinalIgnoreCase)
}

$referenceRunId = [Guid]::NewGuid().ToString('N')
$referenceTemporary = Join-Path ([IO.Path]::GetTempPath()) ('UnityMeshLab-SceneReferences-' + $referenceRunId)
$referenceTemplate = Join-Path $referenceTemporary 'template'
$referenceResults = Join-Path ([IO.Path]::GetFullPath($Output)) ('FbxSceneReferences-' + $referenceRunId)
if ((Test-ReferencePathOverlap $referenceResults $referenceRoot) -or
    (Test-ReferencePathOverlap $referenceTemporary $referenceRoot) -or
    (Test-ReferencePathOverlap $referenceResults $referenceTemporary)) {
    throw 'Generated project, results and source checkout must be separate directories.'
}
if ((Test-Path -LiteralPath $referenceTemporary) -or (Test-Path -LiteralPath $referenceResults)) {
    throw 'Generated run directory already exists; retry to obtain a fresh run ID.'
}

$referenceCreatedTemporary = $false
$referenceCreatedResults = $false
$referenceStatus = [ordered]@{
    status = 'started'
    startedUtc = [DateTime]::UtcNow.ToString('o')
    finishedUtc = $null
    error = $null
    total = 0
    passed = 0
    requiredRegressionCases = 0
}
try {
    New-Item -ItemType Directory -Path $referenceTemporary | Out-Null
    $referenceCreatedTemporary = $true
    foreach ($referenceFolder in @('Assets', 'Packages', 'ProjectSettings')) {
        New-Item -ItemType Directory -Path (Join-Path $referenceTemplate $referenceFolder) -Force | Out-Null
    }
    New-Item -ItemType Directory -Path $referenceResults -Force | Out-Null
    $referenceCreatedResults = $true
    # Exporter is the package.json dependency; Autodesk/Timeline are its pinned
    # dependencies in the existing FBX reproduction runner. Burst/Collections
    # match the 6000.2.6f2 combination in Documentation~/Dev/Transfer/PERFORMANCE.md.
    $referenceManifest = @{
        dependencies = [ordered]@{
            'com.unity.test-framework' = '1.6.0'
            'com.unity.formats.fbx' = $referencePackage.dependencies.'com.unity.formats.fbx'
            'com.autodesk.fbx' = '5.1.1'
            'com.unity.timeline' = '1.7.1'
            'com.unity.burst' = '1.8.28'
            'com.unity.collections' = '2.5.7'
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
    $referenceManifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $referenceTemplate 'Packages/manifest.json') -Encoding utf8
    Copy-Item -LiteralPath (Join-Path $referenceTemplate 'Packages/manifest.json') -Destination (Join-Path $referenceResults 'template-manifest.json')
    'm_EditorVersion: 6000.2.6f2' | Set-Content -LiteralPath (Join-Path $referenceTemplate 'ProjectSettings/ProjectVersion.txt') -Encoding utf8
    [ordered]@{
        startedUtc = $referenceStatus.startedUtc
        packageRoot = $referenceRoot
        packageHead = $referenceHead
        packageVersion = $referencePackage.version
        sourceSha256 = $referenceHashes
        unityPath = $referenceUnity
        requiredUnityVersion = '6000.2.6f2'
        testFilter = $referenceFixtures -join ';'
        requiredCases = $referenceRequiredCases
        timeoutSeconds = $TimeoutSeconds
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $referenceResults 'run-info.json') -Encoding utf8
    Write-Output "Results: $referenceResults"
    # The helper passes -runTests without -quit: Test Runner owns editor shutdown.
    & $referenceHelper -Root $referenceRoot -TemplateProject $referenceTemplate -UnityPath $referenceUnity -Output $referenceResults `
        -TestFilter ($referenceFixtures -join ';') -TimeoutSeconds $TimeoutSeconds -WorkRoot (Join-Path $referenceTemporary 'work')

    $referenceXmlPath = Join-Path $referenceResults 'tests.xml'
    $referenceLogPath = Join-Path $referenceResults 'unity.log'
    if (!(Test-Path -LiteralPath $referenceXmlPath -PathType Leaf)) { throw "Unity wrote no tests.xml; see $referenceLogPath" }
    if (!(Test-Path -LiteralPath $referenceLogPath -PathType Leaf)) { throw 'Unity log is missing; the required editor version cannot be verified.' }
    $referenceVersion = [regex]::Match((Get-Content -LiteralPath $referenceLogPath -Raw), '(?m)^Initialize engine version:\s*(\S+)')
    if (!$referenceVersion.Success -or $referenceVersion.Groups[1].Value -ne '6000.2.6f2') {
        throw "Expected Unity 6000.2.6f2, log reports '$($referenceVersion.Groups[1].Value)'; see $referenceLogPath"
    }
    $referenceXml = [xml]::new()
    $referenceXml.Load($referenceXmlPath)
    $referenceSummary = $referenceXml.DocumentElement
    if ($referenceSummary.LocalName -ne 'test-run') { throw 'tests.xml has no NUnit test-run root.' }
    $referenceCases = @($referenceXml.SelectNodes('//test-case'))
    if ($referenceCases.Count -eq 0) { throw 'No test case ran.' }
    if ($referenceSummary.GetAttribute('result') -ne 'Passed' -or
        $referenceSummary.GetAttribute('total') -ne [string]$referenceCases.Count -or
        $referenceSummary.GetAttribute('passed') -ne [string]$referenceCases.Count -or
        $referenceSummary.GetAttribute('failed') -ne '0' -or $referenceSummary.GetAttribute('skipped') -ne '0' -or
        $referenceSummary.GetAttribute('inconclusive') -ne '0' -or
        @($referenceCases | Where-Object { $_.GetAttribute('result') -ne 'Passed' }).Count -ne 0) {
        throw "Scene-reference regression run failed, skipped or was incomplete; see $referenceXmlPath"
    }
    foreach ($referenceSelectedFixture in $referenceFixtures) {
        $referenceMatches = @($referenceCases | Where-Object {
            $_.GetAttribute('fullname').StartsWith($referenceSelectedFixture + '.', [StringComparison]::Ordinal)
        })
        if ($referenceMatches.Count -eq 0) { throw "Fixture did not run: $referenceSelectedFixture" }
    }
    foreach ($referenceRequired in $referenceRequiredCases.Keys) {
        $referenceMatches = @($referenceCases | Where-Object {
            $referenceFullName = $_.GetAttribute('fullname')
            $referenceFullName -eq $referenceRequired -or $referenceFullName.StartsWith($referenceRequired + '(', [StringComparison]::Ordinal)
        })
        if ($referenceMatches.Count -ne $referenceRequiredCases[$referenceRequired]) {
            throw "Expected $($referenceRequiredCases[$referenceRequired]) cases for $referenceRequired, found $($referenceMatches.Count)."
        }
        $referenceStatus.requiredRegressionCases += $referenceMatches.Count
    }
    foreach ($referenceFile in $referenceFiles) {
        if ((Get-FileHash -LiteralPath (Join-Path $referenceRoot $referenceFile) -Algorithm SHA256).Hash -ne $referenceHashes[$referenceFile]) {
            throw "Source file changed during the run: $referenceFile. Rerun from a stable checkout."
        }
    }
    $referenceStatus.total = $referenceCases.Count
    $referenceStatus.passed = $referenceCases.Count
    $referenceStatus.status = 'passed'
    Write-Output "Passed $($referenceCases.Count) tests, including $($referenceStatus.requiredRegressionCases) required regression cases, on Unity 6000.2.6f2. XML: $referenceXmlPath"
} catch {
    $referenceStatus.status = 'failed'
    $referenceStatus.error = $_.Exception.Message
    throw
} finally {
    $referenceStatus.finishedUtc = [DateTime]::UtcNow.ToString('o')
    if ($referenceCreatedResults) {
        $referenceStatus | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $referenceResults 'validation.json') -Encoding utf8
    }
    # The helper copies XML/log before cleaning its own generated project. Only
    # this run's template/work tree is temporary; output survives every outcome.
    if ($referenceCreatedTemporary -and (Test-Path -LiteralPath $referenceTemporary)) {
        try { Remove-Item -LiteralPath $referenceTemporary -Recurse -Force }
        catch { Write-Warning "Generated template cleanup failed: $($_.Exception.Message)" }
    }
    Write-Output "Artifacts retained at: $referenceResults"
}
