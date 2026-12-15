#requires -Version 7.0
<#
Artificial-input regression tests for the replay result processor.
These tests do not launch Unity, measure performance, or create game assets.
Each scenario runs the analyzer in a separate PowerShell process.
#>
[CmdletBinding()]
param(
    [string]$Output = (Join-Path ([IO.Path]::GetTempPath()) ('meshlab-replay-analysis-tests-' + [Guid]::NewGuid().ToString('N'))),
    [string]$Analyzer = (Join-Path $PSScriptRoot 'compare-preview-memory-replay.ps1'),
    [switch]$KeepFixtures
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$Output = [IO.Path]::GetFullPath($Output)
if ((Test-Path -LiteralPath $Output) -and @(Get-ChildItem -LiteralPath $Output -Force).Count -ne 0) { throw 'Test output must be empty or new.' }
New-Item -ItemType Directory -Path $Output -Force | Out-Null
$basePath = Join-Path $Output 'fixture-base'
New-Item -ItemType Directory -Path $basePath | Out-Null
$baselineSha = '312c3a03fd6acd83428cd7df1f8e683494312d2c'
$candidateSha = '851cadcfba6284f55a86fc8296b8806e5766c2eb'
$caseId = 'Foliage_shared_8000'
$postPhases = @('PostBuild','PostRebuild','PostCancel','PostClose')
$phases = @('Open','Build','PostBuild','SnapshotBuilt','Refresh','Rebuild','PostRebuild','SnapshotRebuilt','StartCancel','CancelBuild','CancelDrain','PostCancel','StartClose','CloseBuild','CloseDrain','PostClose','SnapshotClosed')
$columns = @('phase','update','seconds','observerBoundary','callbackOrderStable','editorUpdateGapMs','editorUpdateCallbackSpanMs','replayCallbackMs','layoutSubmissionMs','repaintSubmissionMs','gc0Delta','gc1Delta','gc2Delta','gcAllocatedLatestProfilerFrameBytes','gcCollectLatestProfilerFrameNs','incrementalGcLatestProfilerFrameNs','mainThreadLatestProfilerFrameNs','managedUsedBytes','managedReservedBytes','unityAllocatedBytes','unityReservedBytes','gfxUsedBytes','processPrivateBytes','drawItems','previewWorks','destroyQueue','schedulerClients','activeWorkers','schedulerLastTickId','schedulerLastTickMs','schedulerLastOvershootMs')
$results = [Collections.Generic.List[object]]::new()

function Write-Json([string]$Path,$Value) { ConvertTo-Json -InputObject $Value -Depth 24 | Set-Content -LiteralPath $Path -Encoding utf8NoBOM }
function Read-Json([string]$Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable }
function Sha256([string]$Text) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text))).Replace('-','').ToLowerInvariant() }
    finally { $algorithm.Dispose() }
}
function New-PackageManifest([string]$Variant) {
    $record = @{ path='Editor/Fixture.cs'; sha256=(Sha256 "artificial-$Variant") }
    $fingerprint = Sha256 "$($record.path)`t$($record.sha256)"
    Write-Json (Join-Path $basePath "$Variant-files.json") @{ aggregateSha256=$fingerprint; files=@($record) }
    return $fingerprint
}
function Write-Trace([string]$Path,[string]$Variant,[string]$Id,[int]$Renderers) {
    $lines = [Collections.Generic.List[string]]::new()
    $lines.Add($columns -join ',')
    $update = 0; $seconds = 0.0
    foreach ($phase in $phases) {
        $count = if ($phase -in $postPhases -or ($phase -eq 'Build' -and $Id -eq $caseId)) { 100 } else { 1 }
        for ($index = 0; $index -lt $count; $index++) {
            $gap = if ($phase -eq 'Build' -and $Id -eq $caseId) { $index + 1 } else { 300 }
            if ($Variant -eq 'baseline' -and $Id -eq $caseId -and $phase -eq 'PostBuild' -and $index -eq 99) { $gap = 4000 }
            $seconds += $gap / 1000.0
            $gc = if ($phase -eq 'Build' -and $index -eq 0) { 2 } else { 0 }
            $cells = @($phase,$update,$seconds.ToString('F6',[Globalization.CultureInfo]::InvariantCulture),0,1,$gap,1,0.05,0.1,0.2,
                $gc,$gc,$gc,'','','','',1048576,2097152,4194304,8388608,'',16777216,$Renderers,0,0,'','','','','')
            if ($cells.Count -ne $columns.Count) { throw 'Fixture CSV column count error.' }
            $lines.Add($cells -join ','); $update++
        }
    }
    [IO.File]::WriteAllLines($Path,$lines,[Text.UTF8Encoding]::new($false))
    return $update
}
function New-Case([string]$Tool,[string]$Geometry,[string]$Readability,[int]$Count,[string]$Dataset) {
    $id = if ($Dataset -eq 'BigBuildings') { "${Tool}_BigBuildings_$Readability" }
        elseif ($Readability -eq 'readable') { "${Tool}_${Geometry}_$Count" } else { "${Tool}_${Geometry}_unreadable_$Count" }
    $sourceCount = if ($Dataset -eq 'BigBuildings') { 1 } elseif ($Geometry -eq 'shared') { 1 } else { $Count }
    $snapshot = @{ phase='before_open'; elapsedSeconds=1; scanMs=1; allMeshCount=$sourceCount; previewMeshCount=0; previewMaterialCount=0; previewRenderTextureCount=0;
        newOtherMeshCount=0; materialCount=1; renderTextureCount=0; nativeMemoryAvailable=$true; allMeshRuntimeBytes=8192; previewMeshRuntimeBytes=0;
        managedUsed=1048576; managedReserved=2097152; unityAllocated=4194304; unityReserved=8388608; previewNames=@() }
    $after = @{}; foreach ($entry in $snapshot.GetEnumerator()) { $after[$entry.Key] = $entry.Value }; $after.phase='after_close_and_post_frames'
    return @{ id=$id; tool=$Tool; geometry=$Geometry; dataset=$Dataset; readability=$Readability; renderers=$Count; sourceMeshes=$sourceCount;
        lifecycleTiming=$(if ($Dataset -eq 'BigBuildings') { 'queued_before_next_scheduled_update' } else { 'after_two_editor_updates' });
        readableSourceMeshes=$(if ($Readability -eq 'unreadable') { 0 } else { $sourceCount }); unreadableSourceMeshes=$(if ($Readability -eq 'unreadable') { $sourceCount } else { 0 });
        totalSourceVertices=($sourceCount*81); totalSourceTriangleIndices=($sourceCount*384); csv="$id.csv"; samples=0;
        requestMs=1; refreshRequestMs=1; startCancelRequestMs=1; startCloseRequestMs=1; cancelCallMs=1; closeCallMs=1;
        toolReadyMs=5000; cachesReadyMs=6000; rebuildReadyMs=7000; cancelDrainMs=1000; closeDrainMs=1000;
        postBuildSeconds=30; postRebuildSeconds=30; postCancelSeconds=30; postCloseSeconds=30;
        cancelWasPending=$true; cancelPaintWorkerPending=$true; closeWasPending=$true; queuesDrained=$true; sourceReferencesUnchanged=$true;
        sourceReadabilityUnchanged=$true; resourceAuditPassed=$true; cancellationTasksObserved=1;
        remainingPreviewMeshes=0; remainingPreviewMaterials=0; remainingPreviewRenderTextures=0; resources=@($snapshot,$after) }
}

$baselineFingerprint = New-PackageManifest 'baseline'
$candidateFingerprint = New-PackageManifest 'candidate'
Set-Content -LiteralPath (Join-Path $basePath 'candidate.patch') -Value 'Artificial parser-test patch; not applicable to a repository.' -Encoding utf8NoBOM
$assetPath = 'Assets/BigBuildingsFixture/0000/Fixture.fbx'
$sourceFiles = @(@{ source='C:/ARTIFICIAL_FIXTURE/Fixture.fbx'; assetPath=$assetPath; guid=('a'*32); sha256=('b'*64); metaSha256=('c'*64) })
Write-Json (Join-Path $basePath 'bigbuildings-source-files.json') $sourceFiles
Write-Json (Join-Path $basePath 'bigbuildings-source-verification.json') @{ status='unchanged'; unchanged=$true; files=1;
    sourceManifestSha256=(Get-FileHash -LiteralPath (Join-Path $basePath 'bigbuildings-source-files.json')).Hash.ToLowerInvariant(); checkedUtc=[DateTime]::UtcNow.ToString('o') }
$experiment = @{ baselineSha=$baselineSha; candidateSha=$candidateSha; candidateTree='79d43352ae0114d1aede23aef5abd6a38be97cd4';
    baselineFingerprint=$baselineFingerprint; candidateFingerprint=$candidateFingerprint; candidateSnapshotVerified=$true;
    candidatePatchSha256=(Get-FileHash -LiteralPath (Join-Path $basePath 'candidate.patch')).Hash.ToLowerInvariant(); machine='DESKTOP-SASHA';
    runCandidateEditModeTests=$true; includeUnreadable=$true; bigBuildingsAssets=@($assetPath); rounds=2; counts=@(8000,12000,20000);
    postSeconds=30; gridSide=8; phaseTimeoutSeconds=600; artificialFixture=$true }
Write-Json (Join-Path $basePath 'experiment.json') $experiment
New-Item -ItemType Directory -Path (Join-Path $basePath 'candidate-editmode') | Out-Null
$suites = @('PreviewSchedulingTests','PreviewEncodingBudgetTests','MeshViewport3DTests','FoliageNormalsPreviewTests','RemeshHierarchyTests','VertexColorBakingStepsTests','VertexChannelsTests','PreviewSpaceTests')
$testXml = '<test-run result="Passed" total="8" passed="8" failed="0" skipped="0" inconclusive="0">' +
    (($suites | ForEach-Object { '<test-case fullname="SashaRX.UnityMeshLab.Tests.' + $_ + '.ArtificialFixture" result="Passed" />' }) -join '') + '</test-run>'
Set-Content -LiteralPath (Join-Path $basePath 'candidate-editmode/tests.xml') -Value $testXml -Encoding utf8NoBOM
$runs = [Collections.Generic.List[object]]::new()
for ($round = 1; $round -le 2; $round++) {
    $order = if ($round -eq 1) { @('baseline','candidate') } else { @('candidate','baseline') }
    foreach ($variant in $order) {
        $directory = Join-Path $basePath "round-$round-$variant"
        New-Item -ItemType Directory -Path $directory | Out-Null
        $fingerprint = if ($variant -eq 'baseline') { $baselineFingerprint } else { $candidateFingerprint }
        $sha = if ($variant -eq 'baseline') { $baselineSha } else { $candidateSha }
        $cases = [Collections.Generic.List[object]]::new()
        foreach ($count in @(8000,12000,20000)) {
            foreach ($tool in @('Foliage','Remesh')) {
                foreach ($geometry in @('shared','unique')) {
                    foreach ($readability in @('readable','unreadable')) { $cases.Add((New-Case $tool $geometry $readability $count 'synthetic')) }
                }
            }
        }
        foreach ($tool in @('Foliage','Remesh')) {
            foreach ($readability in @('imported','unreadable')) { $cases.Add((New-Case $tool 'imported' $readability 1 'BigBuildings')) }
        }
        foreach ($case in $cases) { $case.samples = Write-Trace (Join-Path $directory $case.csv) $variant $case.id $case.renderers }
        $config = @{ variant=$variant; sourceSha=$sha; sourceFingerprint=$fingerprint; expectedMachine='DESKTOP-SASHA'; rendererCounts=@(8000,12000,20000);
            postSeconds=30; gridSide=8; phaseTimeoutSeconds=600; includeUnreadable=$true; bigBuildingsAssets=@($assetPath) }
        $sourceInventory = @(@{ assetPath=$assetPath; guid=('a'*32); localFileId=4300000; name='Fixture'; readable=$true;
            positionAttribute=$true; normalAttribute=$true; vertices=81; submeshes=1; indexCounts=@(384); topologies=@('Triangles'); included=$true; exclusionReason='' })
        $summary = @{ status='completed'; machine='DESKTOP-SASHA'; unityVersion='6000.2.6f2'; graphicsDevice='ARTIFICIAL GPU'; graphicsApi='Direct3D11';
            operatingSystem='ARTIFICIAL OS'; configuration=$config; cases=@($cases.ToArray()); errors=@(); counters=@(); bigBuildingsSources=$sourceInventory }
        Write-Json (Join-Path $directory 'summary.json') $summary
        $runs.Add(@{ round=$round; variant=$variant; status='completed'; exitCode=0; sourceSha=$sha; sourceFingerprint=$fingerprint; otherUnityProcessIds=@() })
    }
}
Write-Json (Join-Path $basePath 'runs.json') @($runs.ToArray())
Set-Content -LiteralPath (Join-Path $basePath 'ARTIFICIAL_INPUT.txt') -Value 'Parser regression fixtures only. These files are NOT results of a Unity or GPU benchmark.' -Encoding utf8NoBOM

function Edit-Summary([string]$Path,[scriptblock]$Mutation,[string]$Variant='candidate',[int]$Round=1) {
    $file = Join-Path $Path "round-$Round-$Variant/summary.json"
    $summary = Read-Json $file
    & $Mutation $summary
    Write-Json $file $summary
}
function Edit-Csv([string]$Path,[string]$Variant,[int]$Round,[scriptblock]$Mutation,[switch]$RepairClock) {
    $file = Join-Path $Path "round-$Round-$Variant/$caseId.csv"
    $lines = [Collections.Generic.List[string]]::new()
    foreach ($line in [IO.File]::ReadLines($file)) { $lines.Add($line) }
    $original = $lines.ToArray()
    & $Mutation $lines
    if ($RepairClock) {
        $offset = 0.0
        for ($i=1;$i -lt $lines.Count;$i++) {
            $old=$original[$i].Split(','); $cells=$lines[$i].Split(',')
            $offset += ([double]::Parse($cells[5],[Globalization.CultureInfo]::InvariantCulture) - [double]::Parse($old[5],[Globalization.CultureInfo]::InvariantCulture)) / 1000.0
            $cells[2]=([double]::Parse($old[2],[Globalization.CultureInfo]::InvariantCulture)+$offset).ToString('F6',[Globalization.CultureInfo]::InvariantCulture)
            $lines[$i]=$cells -join ','
        }
    }
    [IO.File]::WriteAllLines($file,$lines,[Text.UTF8Encoding]::new($false))
}
function Assert-True([bool]$Condition,[string]$Message) { if (!$Condition) { throw $Message } }
function Run-Scenario([string]$Name,[int]$ExpectedExit,[string]$ExpectedVerdict,[scriptblock]$Mutation={},[scriptblock]$Check={}) {
    $directory = Join-Path $Output $Name
    Copy-Item -LiteralPath $basePath -Destination $directory -Recurse
    & $Mutation $directory
    $start = [Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
    $start.UseShellExecute = $false; $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    foreach ($argument in @('-NoLogo','-NoProfile','-File',$Analyzer,'-Output',$directory)) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
    if (!$process.WaitForExit(60000)) { $process.Kill($true); throw "$Name analyzer timed out." }
    $exitCode = $process.ExitCode; $process.Dispose()
    $log = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
    Set-Content -LiteralPath (Join-Path $Output "$Name.log") -Value $log -Encoding utf8NoBOM
    try {
        Assert-True ($exitCode -eq $ExpectedExit) "$Name expected exit $ExpectedExit, got $exitCode. $log"
        $report = Read-Json (Join-Path $directory 'comparison.json')
        Assert-True ($report.verdict -eq $ExpectedVerdict) "$Name expected $ExpectedVerdict, got $($report.verdict): $($report.issues | ConvertTo-Json -Depth 5 -Compress)"
        $requiredIssue = @{
            'missing-csv'='CSV_INVALID'; 'owned-resource-leak'='OWNED_RESOURCE_RETAINED'; 'wrong-fingerprint'='SUMMARY_IDENTITY';
            'wrong-head'='EVIDENCE_INVALID'; 'short-observation'='POST_DURATION_SHORT'; 'hidden-boundary-stall'='EXCLUDED_LONG_INTERVAL';
            'bigbuildings-omitted'='BIGBUILDINGS_INCOMPLETE'; 'wrong-order'='RUN_ORDER'; 'duplicate-update'='CSV_INVALID';
            'short-trace-timestamps'='CSV_INVALID'; 'import-changed-between-rounds'='BIGBUILDINGS_IMPORT_CHANGED'
        }
        if ($requiredIssue.ContainsKey($Name)) {
            Assert-True (@($report.issues | Where-Object { $_.code -eq $requiredIssue[$Name] }).Count -gt 0) "$Name failed for an unrelated reason."
        }
        if ($ExpectedVerdict -eq 'PERSISTING') { Assert-True ($report.candidatePauseObservations -gt 0) "$Name did not retain candidate pause evidence." }
        & $Check $report
        $results.Add(@{ scenario=$Name; status='passed'; expectedExit=$ExpectedExit; actualExit=$exitCode; verdict=$report.verdict; issueCodes=@($report.issues | ForEach-Object { $_.code }) })
        Write-Host "PASS $Name ($ExpectedVerdict)"
        if (!$KeepFixtures) { Remove-Item -LiteralPath $directory -Recurse -Force }
    }
    catch {
        $results.Add(@{ scenario=$Name; status='failed'; error=$_.Exception.Message; expectedExit=$ExpectedExit; actualExit=$exitCode })
        Write-Warning $_.Exception.Message
    }
}

Run-Scenario 'valid-and-blank-counters' 0 'OBSERVED_RESOLVED' {} {
    param($report)
    $build = @($report.phaseComparisons | Where-Object { $_.round -eq 1 -and $_.caseId -eq $caseId -and $_.phase -eq 'Build' })[0]
    Assert-True ($build.baselineGap_p95 -eq 95 -and $build.baselineGap_p99 -eq 99 -and $build.baselineGap_max -eq 100) 'Nearest-rank quantiles are wrong.'
    Assert-True ($null -eq $build.candidate_gcAllocatedLatestProfilerFrameBytes_max -and $null -eq $build.candidate_gfxUsedBytes_max) 'Blank counters were coerced to zero.'
    Assert-True ($build.candidate_gc0Delta -eq 2 -and $build.candidate_gc1Delta -eq 2 -and $build.candidate_gc2Delta -eq 2) 'GC generations were combined or lost.'
    Assert-True ($report.candidatePauseObservations -eq 0) 'Asynchronous readiness was treated as a synchronous pause.'
}
Run-Scenario 'baseline-not-reproduced' 3 'NOT_REPRODUCED' {
    param($directory)
    foreach ($round in @(1,2)) {
        Edit-Csv $directory 'baseline' $round { param($lines)
            for ($i=1;$i -lt $lines.Count;$i++) { $cells=$lines[$i].Split(','); if ($cells[0] -eq 'PostBuild' -and $cells[5] -eq '4000') { $cells[5]='300'; $lines[$i]=$cells -join ',' } }
        } -RepairClock
    }
}
Run-Scenario 'candidate-still-pauses' 2 'PERSISTING' {
    param($directory)
    Edit-Csv $directory 'candidate' 1 { param($lines)
        for ($i=1;$i -lt $lines.Count;$i++) { $cells=$lines[$i].Split(','); if ($cells[0] -eq 'PostClose') { $cells[5]='3500'; $lines[$i]=$cells -join ','; break } }
    } -RepairClock
}
Run-Scenario 'missing-csv' 3 'NOT_CONFIRMED' { param($directory) Remove-Item -LiteralPath (Join-Path $directory "round-1-candidate/$caseId.csv") }
Run-Scenario 'owned-resource-leak' 2 'CANDIDATE_FAILED' {
    param($directory)
    Edit-Summary $directory { param($summary) $summary.cases[0].remainingPreviewMeshes=1; $summary.cases[0].resourceAuditPassed=$false }
}
Run-Scenario 'wrong-fingerprint' 3 'NOT_CONFIRMED' {
    param($directory)
    Edit-Summary $directory { param($summary) $summary.configuration.sourceFingerprint=('f'*64) }
}
Run-Scenario 'wrong-head' 3 'NOT_CONFIRMED' {
    param($directory)
    $file=Join-Path $directory 'experiment.json'; $data=Read-Json $file; $data.candidateSha=('0'*40); Write-Json $file $data
}
Run-Scenario 'short-observation' 3 'NOT_CONFIRMED' {
    param($directory)
    Edit-Summary $directory { param($summary) $summary.cases[0].postBuildSeconds=9 }
}
Run-Scenario 'hidden-boundary-stall' 3 'REVIEW_REQUIRED' {
    param($directory)
    Edit-Csv $directory 'candidate' 1 { param($lines)
        for ($i=1;$i -lt $lines.Count;$i++) { $cells=$lines[$i].Split(','); if ($cells[0] -eq 'Build') { $cells[3]='1'; $cells[5]='3500'; $lines[$i]=$cells -join ','; break } }
    } -RepairClock
} {
    param($report)
    Assert-True ($report.excludedBoundaryIntervals.Count -eq 1 -and $report.excludedBoundaryIntervals[0].gapMs -eq 3500) 'Excluded long interval was lost.'
    Assert-True ($report.candidatePauseObservations -eq 0) 'Excluded observer interval was counted as an attributable product pause.'
}
Run-Scenario 'bigbuildings-omitted' 3 'NOT_CONFIRMED' {
    param($directory)
    foreach ($round in @(1,2)) { foreach ($variant in @('baseline','candidate')) {
        Edit-Summary $directory { param($summary) $summary.cases=@($summary.cases | Where-Object { $_.dataset -ne 'BigBuildings' }); $summary.bigBuildingsSources=@() } $variant $round
    } }
}
Run-Scenario 'wrong-order' 3 'NOT_CONFIRMED' {
    param($directory)
    $file=Join-Path $directory 'runs.json'; $data=Read-Json $file; $swap=$data[2]; $data[2]=$data[3]; $data[3]=$swap; Write-Json $file $data
}
Run-Scenario 'synchronous-request-stall' 2 'PERSISTING' {
    param($directory)
    Edit-Summary $directory { param($summary) $summary.cases[0].startCloseRequestMs=4000 }
}
Run-Scenario 'duplicate-update' 3 'NOT_CONFIRMED' {
    param($directory)
    Edit-Csv $directory 'candidate' 1 { param($lines) $cells=$lines[2].Split(','); $cells[1]='0'; $lines[2]=$cells -join ',' }
}
Run-Scenario 'short-trace-timestamps' 3 'NOT_CONFIRMED' {
    param($directory)
    Edit-Csv $directory 'candidate' 1 { param($lines)
        $first=$null
        for ($i=1;$i -lt $lines.Count;$i++) { $cells=$lines[$i].Split(','); if ($cells[0] -eq 'PostClose') {
            if ($null -eq $first) { $first=[double]::Parse($cells[2],[Globalization.CultureInfo]::InvariantCulture) }
            $cells[2]=($first + ($i / 100000.0)).ToString('F6',[Globalization.CultureInfo]::InvariantCulture); $lines[$i]=$cells -join ','
        } }
    }
}
Run-Scenario 'import-changed-between-rounds' 3 'NOT_CONFIRMED' {
    param($directory)
    foreach ($variant in @('baseline','candidate')) { Edit-Summary $directory { param($summary) $summary.bigBuildingsSources[0].vertices=82 } $variant 2 }
}
Run-Scenario 'unstable-callback-span' 0 'OBSERVED_RESOLVED' {
    param($directory)
    Edit-Csv $directory 'candidate' 1 { param($lines)
        for ($i=1;$i -lt $lines.Count;$i++) { $cells=$lines[$i].Split(','); if ($cells[0] -eq 'Build') { $cells[4]='0'; $cells[6]='9999'; $lines[$i]=$cells -join ','; break } }
    }
} {
    param($report)
    $build=@($report.phaseComparisons | Where-Object { $_.round -eq 1 -and $_.caseId -eq $caseId -and $_.phase -eq 'Build' })[0]
    Assert-True ($build.candidate_editorUpdateCallbackSpanMs_max -eq 1) 'Unstable callback span entered valid timing statistics.'
}

$failed = @($results | Where-Object { $_.status -ne 'passed' }).Count
Write-Json (Join-Path $Output 'tests.json') @{ scope='Artificial result-processor fixtures only; no Unity/runtime benchmark';
    analyzerSha256=(Get-FileHash -LiteralPath $Analyzer -Algorithm SHA256).Hash.ToLowerInvariant();
    testHarnessSha256=(Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash.ToLowerInvariant();
    powershellVersion=$PSVersionTable.PSVersion.ToString(); passed=($results.Count-$failed); failed=$failed; tests=@($results.ToArray()) }
if (!$KeepFixtures) { Remove-Item -LiteralPath $basePath -Recurse -Force }
Write-Output "$($results.Count-$failed)/$($results.Count) parser fixture tests passed. Evidence: $Output"
if ($failed) { exit 1 }
exit 0
