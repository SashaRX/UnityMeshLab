#requires -Version 7.0
<#
.SYNOPSIS
Compare the fixed preview baseline with a candidate in disposable Unity 6000.2.6f2 projects.
.DESCRIPTION
No scene, existing checkout, existing branch or remote is changed. The fixed
baseline is fetched into an isolated repository, or exported from -SourceRepo
when supplied. Supply either a patch against that SHA or a
candidate checkout at that SHA with uncommitted changes. Both package snapshots
are hashed. The same standalone graphical replay runs against both snapshots.

The original matrix is Foliage/Remesh x shared/unique readable meshes x 8000/12000/20000
renderers. IncludeUnreadable adds the same matrix with CPU data released. Explicit
BigBuildingsAssets add four controlled imported-mesh cases, without opening game
scenes. Each case covers build, refresh, cancel and close with at least ten seconds of
post-operation frames. CSV files distinguish editor-update gaps, callback spans,
GUI submission, GC, memory and queues. These are diagnostics, not FPS claims.

The default two rounds use baseline/candidate then candidate/baseline order.
Only the Unity processes started here are stopped by the watchdog. Other running
Unity processes are recorded as possible measurement interference.

With -RunEditModeTests the unchanged baseline EditMode driver first runs the
candidate's focused regression suites in its own disposable project, using the
licensed host's CI template. The template stays untouched; a failing regression
stops the experiment and preserves the XML/log in candidate-editmode.
.EXAMPLE
pwsh -NoProfile -File .\Tools~\run-preview-memory-replay.ps1 `
  -CandidatePatch C:\Temp\UnityMeshLab_PR897_preview.patch `
  -Output D:\Temp\UnityMeshLab-PR897-preview-20261214
.EXAMPLE
pwsh -NoProfile -File .\Tools~\run-preview-memory-replay.ps1 `
  -SourceRepo C:\Code\UnityMeshLab -CandidateRoot C:\Code\UnityMeshLab `
  -Output D:\Temp\UnityMeshLab-PR897-preview-20261214
#>
[CmdletBinding(DefaultParameterSetName='Patch')]
param(
    [string]$SourceRepo,
    [Parameter(Mandatory,ParameterSetName='Patch')][string]$CandidatePatch,
    [Parameter(Mandatory,ParameterSetName='Checkout')][string]$CandidateRoot,
    [Parameter(ParameterSetName='Patch')][ValidatePattern('^[0-9a-f]{40}$')][string]$CandidateSha,
    [Parameter(ParameterSetName='Patch')][string]$ExpectedCandidateManifest,
    [Parameter(ParameterSetName='Patch')][string]$ExpectedCandidatePatchSha256,
    [Parameter(Mandatory)][string]$Output,
    [string]$UnityPath = 'C:/Program Files/Unity/Hub/Editor/6000.2.6f2/Editor/Unity.exe',
    [string]$ExpectedMachine = 'DESKTOP-SASHA',
    [ValidateRange(1,4)][int]$Rounds = 2,
    [ValidateRange(10,60)][double]$PostSeconds = 10,
    [ValidateRange(2,32)][int]$GridSide = 8,
    [ValidateRange(300,14400)][int]$TimeoutSeconds = 5400,
    [ValidateRange(30,1800)][int]$PhaseTimeoutSeconds = 300,
    [string]$WorkRoot = 'D:/Temp/UnityMeshLab-PreviewReplay',
    [switch]$RunEditModeTests,
    [string]$TemplateProject = 'D:/Temp/UnityMeshLab-CI/coverage-template',
    [switch]$IncludeUnreadable,
    [string[]]$BigBuildingsAssets = @(),
    [switch]$KeepProjects
)
$ErrorActionPreference = 'Stop'
$baselineSha = '312c3a03fd6acd83428cd7df1f8e683494312d2c'
$counts = @(8000,12000,20000)
if ($SourceRepo) { $SourceRepo = (Resolve-Path -LiteralPath $SourceRepo).ProviderPath }
$UnityPath = (Resolve-Path -LiteralPath $UnityPath).ProviderPath
if ($CandidatePatch) { $CandidatePatch = (Resolve-Path -LiteralPath $CandidatePatch).ProviderPath }
if ($CandidateRoot) { $CandidateRoot = (Resolve-Path -LiteralPath $CandidateRoot).ProviderPath }
if ($ExpectedCandidateManifest) { $ExpectedCandidateManifest = (Resolve-Path -LiteralPath $ExpectedCandidateManifest).ProviderPath }
if ($ExpectedCandidateManifest -and !$CandidateSha) { throw 'ExpectedCandidateManifest requires CandidateSha.' }
if ($ExpectedCandidatePatchSha256 -and (Get-FileHash -LiteralPath $CandidatePatch -Algorithm SHA256).Hash -ine $ExpectedCandidatePatchSha256) {
    throw 'CandidatePatch SHA256 does not match the pinned benchmark manifest.'
}
$BigBuildingsAssets = @($BigBuildingsAssets | ForEach-Object { (Resolve-Path -LiteralPath $_).ProviderPath } | Sort-Object -Unique)
foreach ($asset in $BigBuildingsAssets) {
    if ([IO.Path]::GetExtension($asset).ToLowerInvariant() -notin @('.fbx','.obj') -or !(Test-Path -LiteralPath $asset -PathType Leaf)) {
        throw "BigBuildingsAssets accepts explicit FBX/OBJ files only: $asset"
    }
    if (!(Test-Path -LiteralPath ($asset + '.meta') -PathType Leaf)) { throw "Missing source importer metadata: $asset.meta" }
}
if ($RunEditModeTests) { $TemplateProject = (Resolve-Path -LiteralPath $TemplateProject).ProviderPath }
$Output = [IO.Path]::GetFullPath($Output)
$WorkRoot = [IO.Path]::GetFullPath($WorkRoot)
if (![string]::Equals([Environment]::MachineName,$ExpectedMachine,[StringComparison]::OrdinalIgnoreCase)) {
    throw "Expected machine '$ExpectedMachine'; this process is on '$([Environment]::MachineName)'."
}
function Test-Overlap([string]$first,[string]$second) {
    $a = [IO.Path]::GetFullPath($first).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    $b = [IO.Path]::GetFullPath($second).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    return $a.StartsWith($b,[StringComparison]::OrdinalIgnoreCase) -or $b.StartsWith($a,[StringComparison]::OrdinalIgnoreCase)
}
$protected = @($SourceRepo,$CandidateRoot)
$protected += @($BigBuildingsAssets | ForEach-Object { [IO.Path]::GetDirectoryName($_) })
if ($RunEditModeTests) { $protected += $TemplateProject }
foreach ($source in $protected | Where-Object { $_ }) {
    if ((Test-Overlap $source $Output) -or (Test-Overlap $source $WorkRoot)) {
        throw "Output/WorkRoot must be separate from the source checkout '$source'."
    }
}
if (Test-Overlap $Output $WorkRoot) { throw 'Output and WorkRoot must not overlap.' }
if ((Test-Path -LiteralPath $Output) -and @(Get-ChildItem -LiteralPath $Output -Force).Count -ne 0) {
    throw 'Output must be empty or new; previous results are never reused or deleted.'
}
$replay = Join-Path $PSScriptRoot 'PreviewMemoryReplay.cs'
if (!(Test-Path -LiteralPath $replay -PathType Leaf)) { throw "Missing replay source: $replay" }

function Invoke-Git([string]$at,[string[]]$arguments) {
    $lines = & git -C $at @arguments 2>&1
    if ($LASTEXITCODE -ne 0) { throw "git $($arguments[0]) failed: $($lines -join [Environment]::NewLine)" }
    return $lines
}
if ($SourceRepo) { [void](Invoke-Git $SourceRepo @('cat-file','-e',"${baselineSha}^{commit}")) }
if ($CandidateRoot) {
    $candidateHead = (Invoke-Git $CandidateRoot @('rev-parse','HEAD') | Out-String).Trim()
    if ($candidateHead -ne $baselineSha) {
        throw "CandidateRoot HEAD is '$candidateHead', expected '$baselineSha'. Use a separate checkout based on the measured PR head."
    }
}

function Copy-Package([string]$from,[string]$to) {
    New-Item -ItemType Directory -Path $to -Force | Out-Null
    foreach ($name in @('Editor','Runtime','Plugins','Shaders','package.json','README.md','CHANGELOG.md','LICENSE')) {
        $item = Join-Path $from $name
        if (Test-Path -LiteralPath $item) { Copy-Item -LiteralPath $item -Destination $to -Recurse }
        if (Test-Path -LiteralPath ($item + '.meta')) { Copy-Item -LiteralPath ($item + '.meta') -Destination $to }
    }
    if (!(Test-Path -LiteralPath (Join-Path $to 'Editor/SashaRX.UnityMeshLab.Editor.asmdef'))) { throw 'Package copy is incomplete.' }
}

function Get-PackageFingerprint([string]$path,[string]$manifestFile) {
    $files = @(Get-ChildItem -LiteralPath $path -Recurse -File | Sort-Object { $_.FullName })
    $records = [Collections.Generic.List[object]]::new()
    foreach ($file in $files) {
        $records.Add([ordered]@{
            path = [IO.Path]::GetRelativePath($path,$file.FullName).Replace('\','/')
            sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        })
    }
    $text = ($records | ForEach-Object { "$($_.path)`t$($_.sha256)" }) -join "`n"
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { $digest = [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))).Replace('-','').ToLowerInvariant() }
    finally { $algorithm.Dispose() }
    if ($manifestFile) {
        [ordered]@{ aggregateSha256=$digest; files=$records } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestFile -Encoding utf8NoBOM
    }
    return $digest
}

function Confirm-CandidateSnapshot([string]$path) {
    if (!$ExpectedCandidateManifest) { return $null }
    $expected = Get-Content -LiteralPath $ExpectedCandidateManifest -Raw | ConvertFrom-Json
    if ($expected.candidateSha -ne $CandidateSha -or $expected.baselineSha -ne $baselineSha) { throw 'Candidate manifest SHA mismatch.' }
    $actual = @(Get-ChildItem -LiteralPath $path -Recurse -File -Force | Where-Object {
        ![IO.Path]::GetRelativePath($path,$_.FullName).Replace('\','/').StartsWith('.git/',[StringComparison]::Ordinal)
    })
    if ($actual.Count -ne @($expected.files).Count) { throw 'Applied candidate file count differs from the exact head manifest.' }
    foreach ($file in $expected.files) {
        $full = [IO.Path]::GetFullPath((Join-Path $path $file.path))
        if (!$full.StartsWith($path.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid candidate manifest path.' }
        if (!(Test-Path -LiteralPath $full -PathType Leaf) -or
            (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash -ine $file.sha256) {
            throw "Applied candidate differs from pinned head: $($file.path)"
        }
    }
    return $expected.candidateTree
}

function Confirm-FixtureSources {
    foreach ($asset in $fixtureManifest) {
        if ((Get-FileHash -LiteralPath $asset.source -Algorithm SHA256).Hash -ine $asset.sha256 -or
            (Get-FileHash -LiteralPath ($asset.source + '.meta') -Algorithm SHA256).Hash -ine $asset.metaSha256) {
            throw "BigBuildings source changed during the experiment: $($asset.source)"
        }
    }
}

function New-Consumer([string]$consumer,[string]$package) {
    New-Item -ItemType Directory -Force -Path (Join-Path $consumer 'Assets/Editor'),(Join-Path $consumer 'Packages'),(Join-Path $consumer 'ProjectSettings') | Out-Null
    Copy-Item -LiteralPath $replay -Destination (Join-Path $consumer 'Assets/Editor/PreviewMemoryReplay.cs')
    foreach ($asset in $fixtureManifest) {
        $destination = Join-Path $consumer $asset.assetPath
        New-Item -ItemType Directory -Force -Path ([IO.Path]::GetDirectoryName($destination)) | Out-Null
        Copy-Item -LiteralPath $asset.source -Destination $destination
        Copy-Item -LiteralPath ($asset.source + '.meta') -Destination ($destination + '.meta')
        if ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -ine $asset.sha256 -or
            (Get-FileHash -LiteralPath ($destination + '.meta') -Algorithm SHA256).Hash -ine $asset.metaSha256) {
            throw 'BigBuildings copy did not match the frozen source inventory.'
        }
    }
    Set-Content -LiteralPath (Join-Path $consumer '.preview-replay-disposable') -Value $runId -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path $consumer 'ProjectSettings/ProjectVersion.txt') -Value 'm_EditorVersion: 6000.2.6f2' -Encoding utf8NoBOM
    # Only a package and standard Unity modules. No Assets, scenes, settings or
    # project scripts are copied from the user's game or the CI template.
    $dependencies = [ordered]@{ 'com.sasharx.unitymeshlab' = 'file:' + $package.Replace('\','/') }
    foreach ($module in @('ai','animation','assetbundle','audio','imageconversion','imgui','jsonserialize','particlesystem','physics','physics2d','terrain','terrainphysics','ui','uielements','unitywebrequest','unitywebrequestassetbundle','unitywebrequesttexture')) {
        $dependencies["com.unity.modules.$module"] = '1.0.0'
    }
    [ordered]@{ dependencies=$dependencies } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $consumer 'Packages/manifest.json') -Encoding utf8NoBOM
}

function Run-Variant([string]$variant,[int]$round,[string]$consumer,[string]$fingerprint) {
    $runOutput = Join-Path $Output ("round-{0}-{1}" -f $round,$variant)
    New-Item -ItemType Directory -Path $runOutput | Out-Null
    $sourceSha = if ($variant -eq 'baseline') { $baselineSha } elseif ($CandidateSha) { $CandidateSha } else { 'uncommitted' }
    $configuration = [ordered]@{
        output=$runOutput; variant=$variant; sourceSha=$sourceSha; sourceFingerprint=$fingerprint
        expectedMachine=$ExpectedMachine; rendererCounts=$counts; gridSide=$GridSide
        postSeconds=$PostSeconds; phaseTimeoutSeconds=$PhaseTimeoutSeconds
        includeUnreadable=[bool]$IncludeUnreadable; bigBuildingsAssets=@($fixtureManifest | ForEach-Object { $_.assetPath })
    }
    $configurationFile = Join-Path $runOutput 'configuration.json'
    $configuration | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $configurationFile -Encoding utf8NoBOM
    $log = Join-Path $runOutput 'unity.log'
    $arguments = @('-batchmode','-force-d3d11','-projectPath',$consumer,
        '-executeMethod','PreviewMemoryReplay.Run','-previewConfig',$configurationFile,'-logFile',$log)
    # No -quit: the asynchronous replay exits only after all measurements were
    # validated and written. No -nographics: the viewport must actually render.
    $start = [Diagnostics.ProcessStartInfo]::new($UnityPath)
    $start.UseShellExecute = $false
    foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
    $before = @(Get-Process Unity -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
    $record = [ordered]@{
        variant=$variant; round=$round; output=$runOutput; status='starting'; exitCode=$null
        sourceSha=$sourceSha; sourceFingerprint=$fingerprint; otherUnityProcessIds=$before
        startedUtc=[DateTime]::UtcNow.ToString('o'); command=@($UnityPath)+$arguments
    }
    $record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $runOutput 'launch.json') -Encoding utf8NoBOM
    $unity = $null
    try {
        Write-Host "Running $variant round $round on $ExpectedMachine; results: $runOutput"
        $unity = [Diagnostics.Process]::Start($start)
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $nextHeartbeat = 30
        while (!$unity.WaitForExit(1000)) {
            if ($clock.Elapsed.TotalSeconds -ge $TimeoutSeconds) { throw "Replay timed out after $TimeoutSeconds seconds." }
            if ($clock.Elapsed.TotalSeconds -ge $nextHeartbeat) {
                Write-Host ("{0} round {1}: Unity running for {2:N0} s" -f $variant,$round,$clock.Elapsed.TotalSeconds)
                $nextHeartbeat += 30
            }
        }
        $record.exitCode = $unity.ExitCode
        $summaryFile = Join-Path $runOutput 'summary.json'
        if (!(Test-Path -LiteralPath $summaryFile -PathType Leaf)) { throw "Unity exited $($unity.ExitCode) without summary.json; inspect unity.log." }
        $summary = Get-Content -LiteralPath $summaryFile -Raw | ConvertFrom-Json
        if ($unity.ExitCode -ne 0 -or $summary.status -ne 'completed') { throw "Replay failed: exit $($unity.ExitCode), status '$($summary.status)', $($summary.error)" }
        if ($summary.unityVersion -ne '6000.2.6f2' -or $summary.machine -ine $ExpectedMachine) { throw 'Runtime identity mismatch.' }
        if ($summary.configuration.sourceFingerprint -ne $fingerprint -or $summary.configuration.sourceSha -ne $sourceSha) { throw 'Result source fingerprint mismatch.' }
        $expectedCases = $counts.Count * 4 * $(if ($IncludeUnreadable) { 2 } else { 1 }) + $(if ($fixtureManifest.Count -gt 0) { 4 } else { 0 })
        if (@($summary.cases).Count -ne $expectedCases) { throw "The replay did not complete all $expectedCases scenarios." }
        foreach ($case in $summary.cases) {
            if (!$case.cancelWasPending -or !$case.closeWasPending -or !$case.queuesDrained -or !$case.sourceReferencesUnchanged -or
                !$case.sourceReadabilityUnchanged -or !$case.resourceAuditPassed -or $case.remainingPreviewMeshes -ne 0) {
                throw "Incomplete lifecycle/invariant evidence: $($case.id)"
            }
            if ($case.postBuildSeconds -lt $PostSeconds -or $case.postRebuildSeconds -lt $PostSeconds -or
                $case.postCancelSeconds -lt $PostSeconds -or $case.postCloseSeconds -lt $PostSeconds) {
                throw "Post-operation measurement was too short: $($case.id)"
            }
            $csv = Join-Path $runOutput $case.csv
            if (!(Test-Path -LiteralPath $csv -PathType Leaf) -or $case.samples -le 0) { throw "Missing samples: $($case.id)" }
            # Streaming count avoids loading hundreds of thousands of rows as objects.
            $lineCount = 0
            foreach ($line in [IO.File]::ReadLines($csv)) { $lineCount++ }
            if ($lineCount -ne [int]$case.samples + 1) { throw "CSV row count mismatch: $($case.id)" }
        }
        $record.status = 'completed'
    }
    catch {
        $record.status = 'failed'; $record['error'] = $_.Exception.Message
        Write-Warning "$variant round ${round}: $($_.Exception.Message)"
    }
    finally {
        if ($unity -and !$unity.HasExited) { $unity.Kill($true); [void]$unity.WaitForExit(30000) }
        if ($unity) { $unity.Dispose() }
        $record['finishedUtc'] = [DateTime]::UtcNow.ToString('o')
        $record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $runOutput 'launch.json') -Encoding utf8NoBOM
    }
    return $record
}

$runId = [Guid]::NewGuid().ToString('N')
$owned = Join-Path $WorkRoot $runId
$baselineSource = Join-Path $owned 'baseline-source'
$candidateSource = Join-Path $owned 'candidate-source'
$baselinePackage = Join-Path $owned 'baseline-package'
$candidatePackage = Join-Path $owned 'candidate-package'
$baselineConsumer = Join-Path $owned 'baseline-project'
$candidateConsumer = Join-Path $owned 'candidate-project'
$runs = [Collections.Generic.List[object]]::new()
$fixtureManifest = [Collections.Generic.List[object]]::new()
$fixtureGuids = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
for ($index = 0; $index -lt $BigBuildingsAssets.Count; $index++) {
    $source = $BigBuildingsAssets[$index]
    $metadata = Get-Content -LiteralPath ($source + '.meta') -Raw
    $guid = [regex]::Match($metadata,'(?m)^guid:\s*([0-9a-fA-F]{32})\s*$').Groups[1].Value
    if (!$guid -or !$fixtureGuids.Add($guid)) { throw "Missing or duplicate BigBuildings asset GUID: $source" }
    $fixtureManifest.Add([ordered]@{
        source=$source; guid=$guid
        assetPath=('Assets/BigBuildingsFixture/{0:D4}/{1}' -f $index,[IO.Path]::GetFileName($source))
        sha256=(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
        metaSha256=(Get-FileHash -LiteralPath ($source + '.meta') -Algorithm SHA256).Hash.ToLowerInvariant()
    })
}
New-Item -ItemType Directory -Force -Path $Output,$owned | Out-Null
Set-Content -LiteralPath (Join-Path $owned '.preview-replay-owner') -Value $runId -Encoding utf8NoBOM
try {
    ConvertTo-Json -InputObject @($fixtureManifest.ToArray()) -Depth 8 | Set-Content -LiteralPath (Join-Path $Output 'bigbuildings-source-files.json') -Encoding utf8NoBOM
    $baselineObtainedBy = 'local_git_object'
    if (!$SourceRepo) {
        $SourceRepo = Join-Path $owned 'baseline-git'
        New-Item -ItemType Directory -Path $SourceRepo | Out-Null
        [void](Invoke-Git $SourceRepo @('init','--quiet'))
        [void](Invoke-Git $SourceRepo @('-c','http.lowSpeedLimit=1024','-c','http.lowSpeedTime=60',
            'fetch','--depth=1','https://github.com/SashaRX/UnityMeshLab.git',$baselineSha))
        $fetched = (Invoke-Git $SourceRepo @('rev-parse','FETCH_HEAD^{commit}') | Out-String).Trim()
        if ($fetched -ne $baselineSha) { throw "Fetched '$fetched' instead of the fixed baseline '$baselineSha'." }
        $baselineObtainedBy = 'isolated_public_sha_fetch'
    }
    $archive = Join-Path $owned 'baseline.zip'
    [void](Invoke-Git $SourceRepo @('archive','--format=zip','-o',$archive,$baselineSha))
    Expand-Archive -LiteralPath $archive -DestinationPath $baselineSource
    Copy-Package $baselineSource $baselinePackage
    if ($CandidatePatch) {
        Expand-Archive -LiteralPath $archive -DestinationPath $candidateSource
        [void](Invoke-Git $candidateSource @('init','--quiet'))
        [void](Invoke-Git $candidateSource @('config','core.autocrlf','false'))
        [void](Invoke-Git $candidateSource @('apply','--check',$CandidatePatch))
        [void](Invoke-Git $candidateSource @('apply',$CandidatePatch))
        $candidateTree = Confirm-CandidateSnapshot $candidateSource
        Copy-Package $candidateSource $candidatePackage
        $candidateTestRoot = $candidateSource
        Copy-Item -LiteralPath $CandidatePatch -Destination (Join-Path $Output 'candidate.patch')
    } else { Copy-Package $CandidateRoot $candidatePackage; $candidateTestRoot = $CandidateRoot }
    $baselineFingerprint = Get-PackageFingerprint $baselinePackage (Join-Path $Output 'baseline-files.json')
    $candidateFingerprint = Get-PackageFingerprint $candidatePackage (Join-Path $Output 'candidate-files.json')
    if ($baselineFingerprint -eq $candidateFingerprint) { throw 'Baseline and candidate package snapshots are identical.' }
    Copy-Item -LiteralPath $replay -Destination $Output
    Copy-Item -LiteralPath $PSCommandPath -Destination $Output
    if ($ExpectedCandidateManifest) { Copy-Item -LiteralPath $ExpectedCandidateManifest -Destination (Join-Path $Output 'expected-candidate-files.json') }
    [ordered]@{
        baselineSha=$baselineSha; baselineFingerprint=$baselineFingerprint; candidateFingerprint=$candidateFingerprint
        candidateSha=$CandidateSha; candidateTree=$candidateTree
        candidatePatchSha256=$(if ($CandidatePatch) { (Get-FileHash -LiteralPath $CandidatePatch -Algorithm SHA256).Hash.ToLowerInvariant() } else { $null })
        candidateSnapshotVerified=[bool]$ExpectedCandidateManifest
        replaySha256=(Get-FileHash -LiteralPath $replay -Algorithm SHA256).Hash.ToLowerInvariant()
        machine=[Environment]::MachineName; unityPath=$UnityPath; rounds=$Rounds; counts=$counts
        includeUnreadable=[bool]$IncludeUnreadable; bigBuildingsAssets=@($fixtureManifest | ForEach-Object { $_.assetPath })
        postSeconds=$PostSeconds; gridSide=$GridSide; phaseTimeoutSeconds=$PhaseTimeoutSeconds
        workDirectory=$owned; keepProjects=[bool]$KeepProjects; sourceRepo=$SourceRepo; baselineObtainedBy=$baselineObtainedBy
        runCandidateEditModeTests=[bool]$RunEditModeTests; templateProject=$(if ($RunEditModeTests) { $TemplateProject } else { $null })
        limitations=@('BigBuildings is a controlled static mesh-subasset stand from the explicit copied FBX/OBJ inventory, not a replay of the original game scene, transforms or scripts.',
            'The candidate is the complete requested baseline-to-PR-head delta, including intervening main changes; this is not isolation of the three PR904 commits.',
            'Profiler fields are unavailable when the counter cannot report samples; blank is not zero.',
            'Update gaps include OS and engine waits; they do not establish isolated GPU performance.',
            'Resource snapshots scan Unity objects at explicit boundaries and can perturb following GC.')
    } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $Output 'experiment.json') -Encoding utf8NoBOM
    if ($RunEditModeTests) {
        $testDriver = Join-Path $baselineSource 'Tools~/run-editmode-tests.ps1'
        if (!(Test-Path -LiteralPath $testDriver -PathType Leaf)) { throw 'The fixed baseline does not contain the validated EditMode driver.' }
        $filter = 'PreviewSchedulingTests;PreviewEncodingBudgetTests;MeshViewport3DTests;FoliageNormalsPreviewTests;RemeshHierarchyTests;VertexColorBakingStepsTests;VertexChannelsTests;PreviewSpaceTests'
        Write-Host 'Running candidate EditMode regressions before the baseline/candidate measurements.'
        & $testDriver -Root $candidateTestRoot -TemplateProject $TemplateProject -UnityPath $UnityPath `
            -Output (Join-Path $Output 'candidate-editmode') -TestFilter $filter `
            -WorkRoot (Join-Path $owned 'editmode-projects') -TimeoutSeconds $TimeoutSeconds
        # A partially matching test filter must not quietly validate only one suite.
        $xml = [xml](Get-Content -LiteralPath (Join-Path $Output 'candidate-editmode/tests.xml') -Raw)
        $executed = @($xml.SelectNodes("//test-case[@result='Passed']") | ForEach-Object { $_.GetAttribute('fullname') })
        foreach ($suite in $filter.Split(';')) {
            if (@($executed | Where-Object { $_ -match ('(^|\.)' + [regex]::Escape($suite) + '\.') }).Count -eq 0) {
                throw "Focused EditMode suite has no passing case: $suite"
            }
        }
    }
    New-Consumer $baselineConsumer $baselinePackage
    New-Consumer $candidateConsumer $candidatePackage
    for ($round = 1; $round -le $Rounds; $round++) {
        $order = if ($round % 2 -eq 1) { @('baseline','candidate') } else { @('candidate','baseline') }
        foreach ($variant in $order) {
            $consumer = if ($variant -eq 'baseline') { $baselineConsumer } else { $candidateConsumer }
            $fingerprint = if ($variant -eq 'baseline') { $baselineFingerprint } else { $candidateFingerprint }
            $run = Run-Variant $variant $round $consumer $fingerprint
            $runs.Add($run)
            ConvertTo-Json -InputObject @($runs.ToArray()) -Depth 10 | Set-Content -LiteralPath (Join-Path $Output 'runs.json') -Encoding utf8NoBOM
        }
    }
    if ((Get-PackageFingerprint $baselinePackage '') -ne $baselineFingerprint -or
        (Get-PackageFingerprint $candidatePackage '') -ne $candidateFingerprint) { throw 'Unity changed a package snapshot; comparison fingerprint no longer matches.' }
    Confirm-FixtureSources
    [ordered]@{ status='unchanged'; unchanged=$true; files=$fixtureManifest.Count
        sourceManifestSha256=(Get-FileHash -LiteralPath (Join-Path $Output 'bigbuildings-source-files.json') -Algorithm SHA256).Hash.ToLowerInvariant()
        checkedUtc=[DateTime]::UtcNow.ToString('o') } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Output 'bigbuildings-source-verification.json') -Encoding utf8NoBOM
    $failed = @($runs | Where-Object { $_.status -ne 'completed' })
    if ($failed.Count -gt 0) { throw "$($failed.Count) replay run(s) failed. All logs and partial results are preserved under $Output." }
    Write-Output "Completed $($runs.Count) replay runs. Inspect summary.json and per-frame CSVs; no performance improvement is inferred from completion alone."
}
finally {
    if (!$KeepProjects -and (Test-Path -LiteralPath $owned)) {
        $marker = Join-Path $owned '.preview-replay-owner'
        if (!(Test-Path -LiteralPath $marker) -or (Get-Content -LiteralPath $marker -Raw).Trim() -ne $runId -or
            [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($owned)) -ne $WorkRoot.TrimEnd('\','/')) {
            throw 'Refusing cleanup: disposable-project ownership check failed.'
        }
        Remove-Item -LiteralPath $owned -Recurse -Force
    }
}
