#requires -Version 7.0
<#
.SYNOPSIS
Compare a pinned package revision with the current worktree on isolated Level_Plan copies.
.DESCRIPTION
Both runs enable Rooms from the hierarchy and use the same Level_Plan capture test. This is a revision A/B,
not the OFF/ON comparison in run-pr976-structure-ab.ps1. It includes both structure-discovered and
already named rooms, so a staircase in a named room participates, plus the usual open-space pass.
The source project is never opened. Package snapshots, NUnit results, room metrics, input fingerprints
and the dirty tracked diff remain in the evidence folder. No probe result is applied or baked.
#>
[CmdletBinding()]
param(
    [string]$PackagePath = (Split-Path -Parent $PSScriptRoot),
    [string]$BaselineRef = '154c2b2db5133aa8c8ae8ca8074a5b145e5dc31f',
    [Parameter(Mandatory)][string]$SourceProject,
    [string]$ScenePath,
    [string]$UnityEditor = "$env:ProgramFiles\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe",
    [ValidateRange(1, 1000)][int]$ExpectedRooms = 9,
    [string]$ExpectedInventory,
    [string]$ArtifactsPath = 'C:\UAB',
    [ValidateRange(120, 14400)][int]$TimeoutSeconds = 7200,
    [switch]$KeepInputSnapshot
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path -LiteralPath $PackagePath).ProviderPath
$source = (Resolve-Path -LiteralPath $SourceProject).ProviderPath
$unity = (Resolve-Path -LiteralPath $UnityEditor).ProviderPath
$runner = Join-Path $root 'Tools~/run-editmode-tests.ps1'
$capture = 'Tests/Editor/ProbeStructureLevelPlanTests.cs'
$packageEntries = @('Editor','Tests','Runtime','Plugins','Shaders','package.json','package.json.meta',
    'Editor.meta','Tests.meta','Runtime.meta','Plugins.meta','Shaders.meta')
$reasons = [Collections.Generic.List[string]]::new()
$runStates = [ordered]@{}
$sourceHashes = [ordered]@{}
$packageHashes = [ordered]@{}
$dependencyHashes = [ordered]@{}
$run = $null
$fatal = $null
$comparison = $null

function Assert-Physical([string]$Path) {
    if (((Get-Item -LiteralPath $Path).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        @(Get-ChildItem -LiteralPath $Path -Recurse -Force -Attributes ReparsePoint).Count -gt 0) {
        throw "Use a physical snapshot without links or reparse points: $Path"
    }
}
function Test-Overlap([string]$A, [string]$B) {
    $aFull = [IO.Path]::GetFullPath($A).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    $bFull = [IO.Path]::GetFullPath($B).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    return $aFull.StartsWith($bFull, [StringComparison]::OrdinalIgnoreCase) -or
        $bFull.StartsWith($aFull, [StringComparison]::OrdinalIgnoreCase)
}
function Tree-Fingerprint([string]$Path, [switch]$NoGit) {
    if (!(Test-Path -LiteralPath $Path)) { return '' }
    if (Test-Path -LiteralPath $Path -PathType Leaf) { return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
    # NoGit: a checkout's own .git bookkeeping (refreshed by any git status) is not part of what is copied and compared.
    $rows = @(Get-ChildItem -LiteralPath $Path -File -Recurse -Force | Sort-Object FullName | ForEach-Object {
        [IO.Path]::GetRelativePath($Path, $_.FullName).Replace('\','/')
    } | Where-Object { !$NoGit -or !($_ -ceq '.git' -or $_.StartsWith('.git/', [StringComparison]::Ordinal)) } | ForEach-Object {
        $_ + ' ' + (Get-FileHash -LiteralPath (Join-Path $Path $_) -Algorithm SHA256).Hash
    })
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($rows -join "`n")))).Replace('-', '') }
    finally { $sha.Dispose() }
}
function Save-Json($Value, [string]$Path) {
    $Value | ConvertTo-Json -Depth 50 | Set-Content -LiteralPath $Path -Encoding utf8NoBOM
}
function Sorted-Object($Value) {
    if ($Value -is [Collections.IDictionary]) {
        $ordered = [ordered]@{}
        foreach ($key in @($Value.Keys | Sort-Object)) { $ordered[$key] = Sorted-Object $Value[$key] }
        return $ordered
    }
    if ($Value -is [array]) { return ,@($Value | ForEach-Object { Sorted-Object $_ }) }
    return $Value
}
function Inventory-Key($Room) { return $Room.objectId + '|' + $Room.key + '|' + $Room.path }

foreach ($file in @($runner, (Join-Path $root $capture), (Join-Path $root ($capture + '.meta')))) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required file missing: $file" }
}
$head = (& git -C $root rev-parse --verify HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'PackagePath must be the package Git checkout.' }
$baseline = (& git -C $root rev-parse --verify ($BaselineRef + '^{commit}')).Trim()
if ($LASTEXITCODE -ne 0) { throw 'BaselineRef is not present locally. Fetch it before this offline runner.' }
$versionText = Get-Content -LiteralPath (Join-Path $source 'ProjectSettings/ProjectVersion.txt') -Raw
if ($versionText -notmatch '(?m)^m_EditorVersion: 6000\.2\.6f2\s*$') { throw 'The source project must target Unity 6000.2.6f2.' }
if (!$ScenePath) {
    $scenes = @(Get-ChildItem -LiteralPath (Join-Path $source 'Assets') -Recurse -File -Filter 'Level_Plan.unity')
    if ($scenes.Count -ne 1) { throw 'Specify the exact -ScenePath Assets/.../Level_Plan.unity.' }
    $ScenePath = [IO.Path]::GetRelativePath($source, $scenes[0].FullName)
}
$ScenePath = $ScenePath.Replace('\','/')
if (!$ScenePath.StartsWith('Assets/') -or !$ScenePath.EndsWith('.unity') -or ($ScenePath.Split('/') -contains '..')) {
    throw 'ScenePath must remain inside Assets and name a .unity file.'
}
if (!(Test-Path -LiteralPath (Join-Path $source $ScenePath) -PathType Leaf)) { throw "Scene is missing: $ScenePath" }
foreach ($kept in @($source, $root)) {
    if (Test-Overlap $ArtifactsPath $kept) { throw 'ArtifactsPath must be outside the source project and package checkout.' }
}
$run = Join-Path ([IO.Path]::GetFullPath($ArtifactsPath)) ('s-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
if (Test-Path -LiteralPath $run) { throw "Run folder already exists: $run" }
$template = Join-Path $run 'i'
$work = Join-Path $run 'w'
$token = [Guid]::NewGuid().ToString('N')
$names = @('LEVEL_PLAN','ISOLATION_TOKEN','SCENE','MODE','OUTPUT','REVISION','TIMEOUT','EXPECTED_ROOMS','INCLUDE_NAMED')
$previousEnvironment = @{}
foreach ($name in $names) { $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable('MESHLAB_STRUCTURE_' + $name, 'Process') }

try {
    # The isolated runner opens <work>/<32 hex>/consumer/<relative path>. Check before copying the level.
    foreach ($folder in @('Assets','ProjectSettings','Packages')) {
        $inputFolder = Join-Path $source $folder
        if (!(Test-Path -LiteralPath $inputFolder -PathType Container)) { throw "Missing $inputFolder" }
        Assert-Physical $inputFolder
        foreach ($file in Get-ChildItem -LiteralPath $inputFolder -File -Recurse -Force) {
            $relative = [IO.Path]::GetRelativePath($source, $file.FullName)
            if (($work.Length + 1 + 32 + '/consumer/'.Length + $relative.Length) -ge 260) {
                throw "A copied project path would exceed 259 characters: $relative. Use a shorter ArtifactsPath."
            }
        }
    }
    New-Item -ItemType Directory -Path $template -Force | Out-Null
    foreach ($folder in @('Assets','ProjectSettings','Packages')) {
        $sourceHashes[$folder] = Tree-Fingerprint (Join-Path $source $folder)
        Copy-Item -LiteralPath (Join-Path $source $folder) -Destination $template -Recurse
        if ((Tree-Fingerprint (Join-Path $template $folder)) -cne $sourceHashes[$folder]) { throw "$folder changed while copying." }
    }
    $token | Set-Content -LiteralPath (Join-Path $template 'ProjectSettings/PR976-Isolated-Input.txt') -Encoding utf8NoBOM

    $packages = @{ A = (Join-Path $run 'pa'); B = (Join-Path $run 'pb') }
    $baselineZip = Join-Path $run 'baseline.zip'
    & git -C $root archive --format=zip --output=$baselineZip $baseline
    if ($LASTEXITCODE -ne 0) { throw 'Could not archive the pinned baseline.' }
    Expand-Archive -LiteralPath $baselineZip -DestinationPath $packages.A
    Remove-Item -LiteralPath $baselineZip -Force
    New-Item -ItemType Directory -Path $packages.B -Force | Out-Null
    foreach ($entry in $packageEntries) {
        $path = Join-Path $root $entry
        $packageHashes[$entry] = Tree-Fingerprint $path
        if (!(Test-Path -LiteralPath $path)) { continue }
        if (Test-Path -LiteralPath $path -PathType Container) { Assert-Physical $path }
        Copy-Item -LiteralPath $path -Destination $packages.B -Recurse
        if ((Tree-Fingerprint (Join-Path $packages.B $entry)) -cne $packageHashes[$entry]) { throw "Candidate $entry changed while copying." }
    }
    # Only this existing capture is shared. The baseline's production code and other tests retain their revision.
    foreach ($suffix in @('', '.meta')) {
        Copy-Item -LiteralPath (Join-Path $root ($capture + $suffix)) -Destination (Join-Path $packages.A ($capture + $suffix)) -Force
    }
    $patchPath = Join-Path $run 'candidate-tracked.patch'
    & git -C $root diff --binary --no-ext-diff --output=$patchPath HEAD -- @packageEntries
    if ($LASTEXITCODE -ne 0) { throw 'Could not record candidate diff.' }
    $status = @(& git -C $root status --porcelain=v1 --untracked-files=all -- @packageEntries)
    if ($LASTEXITCODE -ne 0) { throw 'Could not record candidate status.' }

    $manifestPath = Join-Path $template 'Packages/manifest.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
    $dependencyIndex = 0
    foreach ($name in @($manifest.dependencies.Keys)) {
        $entry = [string]$manifest.dependencies[$name]
        if ($name -eq 'com.sasharx.unitymeshlab' -or !$entry.StartsWith('file:')) { continue }
        $dependency = $entry.Substring(5)
        if (![IO.Path]::IsPathRooted($dependency)) { $dependency = Join-Path (Join-Path $source 'Packages') $dependency }
        $dependency = (Resolve-Path -LiteralPath $dependency).ProviderPath
        if (!(Test-Path -LiteralPath $dependency -PathType Container)) { throw "Extract local package archive first: $name" }
        if (Test-Overlap $dependency $run) { throw 'A local package overlaps the owned evidence directory.' }
        Assert-Physical $dependency
        $dependencyJson = Get-Content -LiteralPath (Join-Path $dependency 'package.json') -Raw | ConvertFrom-Json -AsHashtable
        if ($dependencyJson.ContainsKey('dependencies') -and @($dependencyJson.dependencies.Values | Where-Object { ([string]$_).StartsWith('file:') }).Count -gt 0) {
            throw "Resolve nested local package dependencies in a physical snapshot first: $name"
        }
        $dependencyHashes[$dependency] = Tree-Fingerprint $dependency -NoGit
        $copy = Join-Path $run ('d/' + $dependencyIndex++)
        New-Item -ItemType Directory -Path $copy -Force | Out-Null
        Get-ChildItem -LiteralPath $dependency -Force | Where-Object { $_.Name -ne '.git' } | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination $copy -Recurse
        }
        $manifest.dependencies[$name] = 'file:' + $copy.Replace('\','/')
    }
    $embedded = Join-Path $template 'Packages/com.sasharx.unitymeshlab'
    if (Test-Path -LiteralPath $embedded) { Remove-Item -LiteralPath $embedded -Recurse -Force }
    Save-Json $manifest $manifestPath
    $localHash = Tree-Fingerprint (Join-Path $run 'd')
    $snapshots = [ordered]@{}
    foreach ($label in @('A','B')) {
        $snapshots[$label] = [ordered]@{
            revision = $(if ($label -eq 'A') { $baseline } else { $head })
            version = (Get-Content -LiteralPath (Join-Path $packages[$label] 'package.json') -Raw | ConvertFrom-Json).version
            tree = Tree-Fingerprint $packages[$label]
        }
    }
    Save-Json ([ordered]@{
        requiredUnity='6000.2.6f2'; comparison='Pinned baseline versus candidate worktree; structure enabled in both'
        baselineRef=$BaselineRef; snapshots=$snapshots; candidateStatus=$status; candidateTrackedPatchSha256=(Tree-Fingerprint $patchPath)
        candidateSourceTrees=$packageHashes; sourceTrees=$sourceHashes; localDependencySourceTrees=$dependencyHashes
        sharedCaptureSha256=(Tree-Fingerprint (Join-Path $root $capture)); runnerSha256=(Tree-Fingerprint $runner)
        scene=$ScenePath; expectedRooms=$ExpectedRooms; expectedInventory=$ExpectedInventory
        scope='Structure-discovered and named rooms plus open space; adaptive player samples, no bake'
        snapshotNote='pa and pb preserve imported package bytes, including untracked candidate code. candidate-tracked.patch contains tracked changes only.'
    }) (Join-Path $run 'run-info.json')

    foreach ($setting in @{
        LEVEL_PLAN='1'; ISOLATION_TOKEN=$token; SCENE=$ScenePath; MODE='after'; INCLUDE_NAMED='1'
        TIMEOUT=([string]($TimeoutSeconds - 60)); EXPECTED_ROOMS=([string]$ExpectedRooms)
    }.GetEnumerator()) { [Environment]::SetEnvironmentVariable('MESHLAB_STRUCTURE_' + $setting.Key, $setting.Value, 'Process') }
    foreach ($label in @('A','B')) {
        $output = Join-Path $run $label
        New-Item -ItemType Directory -Path $output -Force | Out-Null
        [Environment]::SetEnvironmentVariable('MESHLAB_STRUCTURE_REVISION', $snapshots[$label].revision, 'Process')
        [Environment]::SetEnvironmentVariable('MESHLAB_STRUCTURE_OUTPUT', $output, 'Process')
        $runStates[$label] = [ordered]@{ passed=$false; error=$null }
        try {
            $captureFilter = 'SashaRX.UnityMeshLab.Tests.ProbeStructureLevelPlanTests.NineDetectedRoomsCompleteTheCalculationWithoutChangingTheScene'
            & $runner -Root $packages[$label] -TemplateProject $template -UnityPath $unity -Output $output `
                -TestFilter $captureFilter `
                -TimeoutSeconds $TimeoutSeconds -WorkRoot $work
            [xml]$xml = Get-Content -LiteralPath (Join-Path $output 'tests.xml') -Raw
            $cases = @($xml.SelectNodes('//test-case'))
            if ($cases.Count -ne 1 -or $cases[0].result -ne 'Passed' -or $cases[0].fullname -cne $captureFilter) {
                throw 'Exactly the requested passing capture is required; skips are not accepted.'
            }
            foreach ($file in @('metrics.json','discovered-rooms.json','selected-rooms.json','resolved-packages-lock.json')) {
                if (!(Test-Path -LiteralPath (Join-Path $output $file) -PathType Leaf)) { throw "Capture omitted $file" }
            }
            $runStates[$label].passed = $true
        } catch { $runStates[$label].error = $_.Exception.Message; $reasons.Add("$label capture: $($_.Exception.Message)") }
        if ((Tree-Fingerprint $packages[$label]) -cne $snapshots[$label].tree) { throw "$label package snapshot changed." }
        if ((Tree-Fingerprint (Join-Path $run 'd')) -cne $localHash) { throw 'Shared local dependency snapshot changed.' }
    }
    $hasMetrics = (Test-Path -LiteralPath (Join-Path $run 'A/metrics.json')) -and (Test-Path -LiteralPath (Join-Path $run 'B/metrics.json'))
    if ($hasMetrics) {
        $a = Get-Content -LiteralPath (Join-Path $run 'A/metrics.json') -Raw | ConvertFrom-Json
        $b = Get-Content -LiteralPath (Join-Path $run 'B/metrics.json') -Raw | ConvertFrom-Json
        foreach ($record in @(@{label='A'; metric=$a}, @{label='B'; metric=$b})) {
            $value = $record.metric
            if ($value.unityVersion -cne '6000.2.6f2' -or $value.revision -cne $snapshots[$record.label].revision -or
                $value.mode -cne 'after' -or $value.scenePath -cne $ScenePath -or $value.calculatedStructureRooms -ne $ExpectedRooms -or
                !$value.sceneUnchanged -or !$value.dependenciesUnchanged -or !$value.includeNamedRooms -or
                $value.calculatedNamedRooms -ne @($value.rooms | Where-Object kind -eq 'named').Count) {
                $reasons.Add("$($record.label) capture metadata or scene-integrity checks differ from this requested run.")
            }
        }
        foreach ($key in @('scenePath','unityVersion','sceneSha256','dependencySha256','rulesJson','stateBeforeJson','mode','includeNamedRooms')) {
            if ($a.$key -cne $b.$key) { $reasons.Add("Input mismatch: $key") }
        }
        $idsA = @($a.rooms | ForEach-Object { Inventory-Key $_ } | Sort-Object)
        $idsB = @($b.rooms | ForEach-Object { Inventory-Key $_ } | Sort-Object)
        $structureIdsA = @($a.rooms | Where-Object kind -eq 'structure' | ForEach-Object { Inventory-Key $_ } | Sort-Object)
        $structureIdsB = @($b.rooms | Where-Object kind -eq 'structure' | ForEach-Object { Inventory-Key $_ } | Sort-Object)
        if ($structureIdsA.Count -ne $ExpectedRooms -or $structureIdsB.Count -ne $ExpectedRooms -or ($idsA -join "`n") -cne ($idsB -join "`n")) {
            throw 'The exact room inventories differ; per-room comparison is not valid.'
        }
        if ($ExpectedInventory) {
            $expected = Get-Content -LiteralPath (Resolve-Path -LiteralPath $ExpectedInventory).ProviderPath -Raw | ConvertFrom-Json
            $expectedIds = @($expected.rooms | ForEach-Object { Inventory-Key $_ } | Sort-Object)
            if (($expectedIds -join "`n") -cne ($structureIdsB -join "`n")) { $reasons.Add('The supplied exact structure-room inventory differs.') }
        }
        $locks = @{}
        foreach ($label in @('A','B')) {
            $lock = Get-Content -LiteralPath (Join-Path $run "$label/resolved-packages-lock.json") -Raw | ConvertFrom-Json -AsHashtable
            [void]$lock.dependencies.Remove('com.sasharx.unitymeshlab')
            $locks[$label] = Sorted-Object $lock | ConvertTo-Json -Depth 50 -Compress
        }
        if ($locks.A -cne $locks.B) { $reasons.Add('Resolved dependency graphs differ.') }
        $rows = @($b.rooms | ForEach-Object {
            $room = $_; $old = @($a.rooms | Where-Object { (Inventory-Key $_) -ceq (Inventory-Key $room) })[0]
            [ordered]@{
                path=$room.path; key=$room.key; objectId=$room.objectId; kind=$room.kind
                probesA=$old.acceptedOwn; probesB=$room.acceptedOwn; probeDelta=($room.acceptedOwn - $old.acceptedOwn)
                probesInBoundsA=$old.allAcceptedInsideBounds; probesInBoundsB=$room.allAcceptedInsideBounds
                playerSamplesA=$old.playerSamples; playerSamplesB=$room.playerSamples
                outsideA=$old.outside; outsideB=$room.outside; maxLeakA=$old.maxLeak; maxLeakB=$room.maxLeak
                coverageMeasuredA=$old.coverageMeasured; coverageMeasuredB=$room.coverageMeasured
                coveredShareA=$old.coveredShare; coveredShareB=$room.coveredShare
                samePlayerPositions=(($old.playerPositions | ConvertTo-Json -Depth 10 -Compress) -ceq ($room.playerPositions | ConvertTo-Json -Depth 10 -Compress))
            }
        })
        $comparison = [ordered]@{
            comparison='Revision A/B with structure enabled'; baseline=$baseline; candidateHead=$head
            totalProbesA=$a.totalAccepted; totalProbesB=$b.totalAccepted; totalProbeDelta=($b.totalAccepted - $a.totalAccepted)
            namedRoomsA=$a.calculatedNamedRooms; namedRoomsB=$b.calculatedNamedRooms
            secondsA=$a.seconds; secondsB=$b.seconds; rooms=$rows
            leakMeasurement='Adaptive room player samples; maxima are diagnostic and are not a held-out or baked-lighting proof.'
        }
        Save-Json $comparison (Join-Path $run 'comparison.json')
        $rows | ForEach-Object { [pscustomobject]$_ } | Format-Table path,probesA,probesB,probeDelta,maxLeakA,maxLeakB -AutoSize
    } else { $reasons.Add('Both revision metrics are required for comparison.') }
} catch { $fatal = $_.Exception.Message; $reasons.Add($fatal) }
finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable('MESHLAB_STRUCTURE_' + $name, $previousEnvironment[$name], 'Process') }
    foreach ($folder in $sourceHashes.Keys) {
        if ((Tree-Fingerprint (Join-Path $source $folder)) -cne $sourceHashes[$folder]) { $reasons.Add("Source $folder changed; discard this comparison.") }
    }
    foreach ($entry in $packageHashes.Keys) {
        if ((Tree-Fingerprint (Join-Path $root $entry)) -cne $packageHashes[$entry]) { $reasons.Add("Candidate $entry changed during A/B.") }
    }
    foreach ($dependency in $dependencyHashes.Keys) {
        if ((Tree-Fingerprint $dependency -NoGit) -cne $dependencyHashes[$dependency]) { $reasons.Add("Local dependency source changed: $dependency") }
    }
    if (Test-Path -LiteralPath $run) {
        Save-Json ([ordered]@{
            completed=($null -ne $comparison -and $reasons.Count -eq 0); runs=$runStates; reasons=@($reasons)
            sceneApplied=$false; lightBakeRun=$false; utc=[DateTime]::UtcNow.ToString('O')
        }) (Join-Path $run 'validation.json')
        if (!$KeepInputSnapshot) {
            foreach ($owned in @($template, (Join-Path $run 'd'), $work)) {
                if (![IO.Path]::GetFullPath($owned).StartsWith($run + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
                    throw 'Refusing cleanup outside the owned A/B directory.'
                }
                if (Test-Path -LiteralPath $owned) { Remove-Item -LiteralPath $owned -Recurse -Force }
            }
        }
    }
    Write-Output "Stair revision A/B evidence: $run"
}
if ($reasons.Count -gt 0) { throw ('Revision A/B requires investigation: ' + ($reasons -join '; ')) }
