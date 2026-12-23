#requires -Version 7.0
<#
.SYNOPSIS
Run real Rooms from the hierarchy OFF/ON captures on physical copies of Level_Plan.
.DESCRIPTION
Both modes use the current package sources and the actual LightProbesTool.Calculate lifecycle. The control consumes
the default without a structure area; the after mode starts with fresh areas. Independent geometry room discovery is
disabled, and already named rooms are unticked in both modes, isolating the structure-discovered rooms.
-ExpectedRooms is their number in the copied scene: 9 as PR976 reported. It depends on the scene and the rules, so a run that finds
another number stops before calculating and leaves discovered-rooms.json to check first.
Source Assets, ProjectSettings and Packages are hashed before/after and never opened in Unity. The existing isolated
runner creates and deletes only its own consumer project. Probe metrics are written to this run's output directory.
No source scene is saved, no probe result is applied, no lighting is baked, and no Git remote is changed.
#>
[CmdletBinding()]
param(
    [string]$PackagePath = (Split-Path -Parent $PSScriptRoot),
    [Parameter(Mandatory)][string]$SourceProject,
    [string]$ScenePath,
    [string]$UnityEditor = "$env:ProgramFiles\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe",
    [string]$ExpectedInventory,
    [ValidateRange(1, 1000)][int]$ExpectedRooms = 9,
    [string]$ArtifactsPath = (Join-Path ([IO.Path]::GetTempPath()) 'UnityMeshLab-PR976'),
    [switch]$KeepInputSnapshot,
    [ValidateRange(120, 14400)][int]$TimeoutSeconds = 7200
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $PackagePath).ProviderPath
$source = (Resolve-Path -LiteralPath $SourceProject).ProviderPath
$unity = (Resolve-Path -LiteralPath $UnityEditor).ProviderPath
if (!$ScenePath) {
    $scenes = @(Get-ChildItem -LiteralPath (Join-Path $source 'Assets') -Recurse -File -Filter 'Level_Plan.unity')
    if ($scenes.Count -ne 1) { throw 'Specify the exact -ScenePath Assets/.../Level_Plan.unity.' }
    $ScenePath = [IO.Path]::GetRelativePath($source, $scenes[0].FullName)
}
$ScenePath = $ScenePath.Replace('\','/')
if (!$ScenePath.StartsWith('Assets/') -or !$ScenePath.EndsWith('.unity') -or ($ScenePath.Split('/') -contains '..')) {
    throw 'ScenePath must remain inside Assets and name a .unity file.'
}
$sceneFile = Join-Path $source $ScenePath
if (!(Test-Path -LiteralPath $sceneFile -PathType Leaf)) { throw "Scene is missing: $sceneFile" }
$version = Get-Content -LiteralPath (Join-Path $source 'ProjectSettings/ProjectVersion.txt') -Raw
if ($version -notmatch '(?m)^m_EditorVersion: 6000\.2\.6f2\s*$') { throw 'The source project must target Unity 6000.2.6f2.' }
$runner = Join-Path $root 'Tools~/run-editmode-tests.ps1'
$testFile = Join-Path $root 'Tests/Editor/ProbeStructureLevelPlanTests.cs'
foreach ($file in @($runner, $testFile, ($testFile + '.meta'))) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required file missing: $file" }
}

function Test-Overlap([string]$a, [string]$b) {
    $a = [IO.Path]::GetFullPath($a).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    $b = [IO.Path]::GetFullPath($b).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    return $a.StartsWith($b, [StringComparison]::OrdinalIgnoreCase) -or $b.StartsWith($a, [StringComparison]::OrdinalIgnoreCase)
}
function Assert-Physical([string]$path) {
    if (((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        @(Get-ChildItem -LiteralPath $path -Recurse -Force -Attributes ReparsePoint).Count -gt 0) {
        throw "Use a physical snapshot with no links/reparse points: $path"
    }
}
function Tree-Fingerprint([string]$path) {
    if (!(Test-Path -LiteralPath $path)) { return '' }
    if (Test-Path -LiteralPath $path -PathType Leaf) { return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
    $rows = Get-ChildItem -LiteralPath $path -File -Recurse -Force | Sort-Object FullName | ForEach-Object {
        [IO.Path]::GetRelativePath($path, $_.FullName) + ' ' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($rows -join "`n")))).Replace('-', '') }
    finally { $sha.Dispose() }
}
function Sorted-Object($value) {
    if ($value -is [Collections.IDictionary]) {
        $ordered = [ordered]@{}
        foreach ($key in @($value.Keys | Sort-Object)) { $ordered[$key] = Sorted-Object $value[$key] }
        return $ordered
    }
    if ($value -is [array]) { return ,@($value | ForEach-Object { Sorted-Object $_ }) }
    return $value
}
function Inventory-Key($room) { return $room.objectId + '|' + $room.key + '|' + $room.path }
foreach ($kept in @($root, $source)) {
    if (Test-Overlap $ArtifactsPath $kept) { throw 'ArtifactsPath must be outside the source project and package checkout.' }
}
$run = Join-Path ([IO.Path]::GetFullPath($ArtifactsPath)) ('ab-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
# Eight hex digits keep the path short; a folder that already exists is another run's, never shared or cleaned up here.
if (Test-Path -LiteralPath $run) { throw "Run folder $run already exists; start again for a new one." }
$template = Join-Path $run 'input'
# Short on purpose: each mode opens its copy under this folder, and Unity cannot read files past 260 characters.
$work = Join-Path $run 'w'
$token = [Guid]::NewGuid().ToString('N')
$names = @('LEVEL_PLAN','ISOLATION_TOKEN','SCENE','MODE','OUTPUT','REVISION','TIMEOUT','EXPECTED_ROOMS')
$previousEnvironment = @{}
foreach ($name in $names) { $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable('MESHLAB_STRUCTURE_' + $name, 'Process') }
$sourceHashes = [ordered]@{}
$revision = (& git -C $root rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'PackagePath must be the package Git checkout.' }
$packageHashes = [ordered]@{}
foreach ($folder in @('Editor','Tests','Runtime','Plugins','Shaders','package.json','package.json.meta')) {
    $path = Join-Path $root $folder
    if (Test-Path -LiteralPath $path) { $packageHashes[$folder] = Tree-Fingerprint $path }
}
# run-editmode-tests.ps1 opens <work>/<32 hex digits>/consumer/<project file>. Checked before the long copy and import.
$longest = Get-ChildItem -LiteralPath (Join-Path $source 'Assets') -Recurse -File -Force |
    ForEach-Object { [IO.Path]::GetRelativePath($source, $_.FullName) } | Sort-Object Length -Descending | Select-Object -First 1
$openedLength = $work.Length + 1 + 32 + '/consumer/'.Length + $longest.Length
if ($openedLength -ge 260) {
    throw "ArtifactsPath is too long by $($openedLength - 259) characters: the Unity copy of '$longest' would pass the 260-character path limit. Use a shorter -ArtifactsPath."
}
try {
    New-Item -ItemType Directory -Path $template -Force | Out-Null
    foreach ($folder in @('Assets','ProjectSettings','Packages')) {
        $inputFolder = Join-Path $source $folder
        if (!(Test-Path -LiteralPath $inputFolder -PathType Container)) { throw "Missing $inputFolder" }
        Assert-Physical $inputFolder
        $sourceHashes[$folder] = Tree-Fingerprint $inputFolder
        Copy-Item -LiteralPath $inputFolder -Destination $template -Recurse
        if ((Tree-Fingerprint (Join-Path $template $folder)) -cne $sourceHashes[$folder]) {
            throw "$folder changed during snapshot copying. Retry with a stable source snapshot."
        }
    }
    $token | Set-Content -LiteralPath (Join-Path $template 'ProjectSettings/PR976-Isolated-Input.txt') -Encoding utf8NoBOM
    $manifestPath = Join-Path $template 'Packages/manifest.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
    # A file dependency into the original workspace would defeat isolation. Copy each direct dependency too.
    $dependencyIndex = 0
    foreach ($name in @($manifest.dependencies.Keys)) {
        $entry = [string]$manifest.dependencies[$name]
        if ($name -eq 'com.sasharx.unitymeshlab' -or !$entry.StartsWith('file:')) { continue }
        $dependency = $entry.Substring(5)
        if (![IO.Path]::IsPathRooted($dependency)) { $dependency = Join-Path (Join-Path $source 'Packages') $dependency }
        $dependency = (Resolve-Path -LiteralPath $dependency).ProviderPath
        if (!(Test-Path -LiteralPath $dependency -PathType Container)) { throw "Extract local package archive first: $name" }
        Assert-Physical $dependency
        $packageJson = Get-Content -LiteralPath (Join-Path $dependency 'package.json') -Raw | ConvertFrom-Json -AsHashtable
        if ($packageJson.ContainsKey('dependencies') -and @($packageJson.dependencies.Values | Where-Object { ([string]$_).StartsWith('file:') }).Count -gt 0) {
            throw "Resolve nested local package dependencies in a physical snapshot first: $name"
        }
        $copy = Join-Path $run ('local-dependencies/' + $dependencyIndex++)
        New-Item -ItemType Directory -Path $copy -Force | Out-Null
        Get-ChildItem -LiteralPath $dependency -Force | Where-Object { $_.Name -ne '.git' } | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination $copy -Recurse
        }
        $manifest.dependencies[$name] = 'file:' + $copy.Replace('\','/')
    }
    # An embedded package shadows the manifest. Only this run's owned snapshot is removed.
    $embedded = Join-Path $template 'Packages/com.sasharx.unitymeshlab'
    if (Test-Path -LiteralPath $embedded) { Remove-Item -LiteralPath $embedded -Recurse -Force }
    $manifest | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
    $localHash = Tree-Fingerprint (Join-Path $run 'local-dependencies')
    [ordered]@{
        requiredUnity = '6000.2.6f2'; head = $revision; packageTrees = $packageHashes; sourceTrees = $sourceHashes
        scene = $ScenePath; comparison = 'Same package code, structure default OFF versus ON; not an earlier commit'
        settings = 'Fresh tab defaults, roomsFromGeometry=false, all already-named rooms seen but unticked'
        knownHistoricalNames = @('Garage_A1_1','GarageBlock_C','FairStall','Cafe','Entrance','Univer_Facade_BC')
        expectedRooms = $ExpectedRooms; exactInventoryProvided = [bool]$ExpectedInventory; expectedInventory = $ExpectedInventory
    } | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $run 'run-info.json') -Encoding utf8NoBOM
    foreach ($setting in @{
        LEVEL_PLAN='1'; ISOLATION_TOKEN=$token; SCENE=$ScenePath; REVISION=$revision; TIMEOUT=([string]($TimeoutSeconds - 60)); EXPECTED_ROOMS=([string]$ExpectedRooms)
    }.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable('MESHLAB_STRUCTURE_' + $setting.Key, $setting.Value, 'Process')
    }
    foreach ($mode in @('before','after')) {
        $output = Join-Path $run $mode
        New-Item -ItemType Directory -Path $output -Force | Out-Null
        [Environment]::SetEnvironmentVariable('MESHLAB_STRUCTURE_MODE', $mode, 'Process')
        [Environment]::SetEnvironmentVariable('MESHLAB_STRUCTURE_OUTPUT', $output, 'Process')
        & $runner -Root $root -TemplateProject $template -UnityPath $unity -Output $output `
            -TestFilter 'SashaRX.UnityMeshLab.Tests.ProbeStructureLevelPlanTests.NineDetectedRoomsCompleteTheCalculationWithoutChangingTheScene' `
            -TimeoutSeconds $TimeoutSeconds -WorkRoot $work
        [xml]$xml = Get-Content -LiteralPath (Join-Path $output 'tests.xml') -Raw
        $cases = @($xml.SelectNodes('//test-case'))
        if ($cases.Count -ne 1 -or $cases[0].result -ne 'Passed') { throw "$mode requires exactly one passing requested capture; skips are not accepted." }
        foreach ($file in @('metrics.json','discovered-rooms.json','resolved-packages-lock.json')) {
            if (!(Test-Path -LiteralPath (Join-Path $output $file) -PathType Leaf)) { throw "$mode did not write $file." }
        }
        if ((Tree-Fingerprint (Join-Path $run 'local-dependencies')) -cne $localHash) { throw 'A run changed the shared package dependency snapshot.' }
    }
    $before = Get-Content -LiteralPath (Join-Path $run 'before/metrics.json') -Raw | ConvertFrom-Json
    $after = Get-Content -LiteralPath (Join-Path $run 'after/metrics.json') -Raw | ConvertFrom-Json
    $reasons = [Collections.Generic.List[string]]::new()
    foreach ($key in @('scenePath','unityVersion','sceneSha256','dependencySha256','rulesJson','stateBeforeJson','revision')) {
        if ($before.$key -cne $after.$key) { $reasons.Add("Input mismatch: $key") }
    }
    $locks = @{}
    foreach ($mode in @('before','after')) {
        $lock = Get-Content -LiteralPath (Join-Path $run "$mode/resolved-packages-lock.json") -Raw | ConvertFrom-Json -AsHashtable
        [void]$lock.dependencies.Remove('com.sasharx.unitymeshlab')
        $locks[$mode] = Sorted-Object $lock | ConvertTo-Json -Depth 50 -Compress
    }
    if ($locks.before -cne $locks.after) { $reasons.Add('Resolved dependency graphs differ') }
    $beforeIds = @($before.rooms | ForEach-Object { Inventory-Key $_ } | Sort-Object)
    $afterIds = @($after.rooms | ForEach-Object { Inventory-Key $_ } | Sort-Object)
    if ($beforeIds.Count -ne $ExpectedRooms -or $afterIds.Count -ne $ExpectedRooms -or ($beforeIds -join "`n") -cne ($afterIds -join "`n")) {
        $reasons.Add('The exact object/key/path identities differ between feature modes')
    }
    if ($ExpectedInventory) {
        $expected = Get-Content -LiteralPath (Resolve-Path -LiteralPath $ExpectedInventory).ProviderPath -Raw | ConvertFrom-Json
        $expectedIds = @($expected.rooms | ForEach-Object { Inventory-Key $_ } | Sort-Object)
        if ($expectedIds.Count -ne $ExpectedRooms -or ($expectedIds -join "`n") -cne ($afterIds -join "`n")) {
            $reasons.Add('The measured rooms differ from the supplied exact inventory')
        }
    }
    if ($before.calculatedStructureRooms -ne 0 -or $after.calculatedStructureRooms -ne $ExpectedRooms) { $reasons.Add("Expected room participation is 0/$ExpectedRooms before and $ExpectedRooms/$ExpectedRooms after") }
    $rows = @($after.rooms | ForEach-Object {
        $room = $_; $old = @($before.rooms | Where-Object { $_.objectId -ceq $room.objectId })[0]
        [ordered]@{ path=$room.path; key=$room.key; objectId=$room.objectId; probesBefore=$old.acceptedOwn; probesAfter=$room.acceptedOwn
            allProbesInBoundsBefore=$old.allAcceptedInsideBounds; allProbesInBoundsAfter=$room.allAcceptedInsideBounds
            coverageBeforeMeasured=$old.coverageMeasured; coverageAfterMeasured=$room.coverageMeasured
            playerSamplesBefore=$old.playerSamples; playerSamples=$room.playerSamples; outsideBefore=$old.outside; outside=$room.outside
            coveredShareBefore=$old.coveredShare; coveredShareAfter=$room.coveredShare; opaqueShellBefore=$old.opaqueShellSources
            opaqueShellAfter=$room.opaqueShellSources; furnitureBefore=$old.furnitureSources; furnitureAfter=$room.furnitureSources }
    })
    [ordered]@{
        passed=$reasons.Count -eq 0; reasons=@($reasons); comparison='Same code, feature OFF/ON'
        suppliedExactInventoryVerified=[bool]$ExpectedInventory; staticModuleShellPaths=$after.staticModuleShells
        staticModuleShellDetails=$after.staticModuleShellDetails
        rooms=$rows; secondsBefore=$before.seconds; secondsAfter=$after.seconds
        note='All observed identities are exported. Without a supplied authoritative inventory, only the six documented names and the expected room count identify the historical snapshot. Own room probes and all probes physically in bounds are separate metrics. Coverage is measured on room-phase player samples; with no samples it is undefined (-1), and the OFF/ON sample populations differ.'
    } | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $run 'comparison.json') -Encoding utf8NoBOM
    $rows | ForEach-Object { [pscustomobject]$_ } | Format-Table path,probesBefore,probesAfter,playerSamples,outside -AutoSize
    if ($reasons.Count -gt 0) { throw ('Structure A/B requires investigation: ' + ($reasons -join '; ')) }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable('MESHLAB_STRUCTURE_' + $name, $previousEnvironment[$name], 'Process') }
    Write-Output "PR976 evidence: $run"
    try {
        $changes = [Collections.Generic.List[string]]::new()
        foreach ($folder in $sourceHashes.Keys) {
            if ((Tree-Fingerprint (Join-Path $source $folder)) -cne $sourceHashes[$folder]) {
                $changes.Add("Source $folder changed during the run. The runner did not open it; investigate concurrent edits or callbacks.")
            }
        }
        foreach ($folder in $packageHashes.Keys) {
            if ((Tree-Fingerprint (Join-Path $root $folder)) -cne $packageHashes[$folder]) { $changes.Add("Package $folder changed during A/B; discard this comparison.") }
        }
        if ($changes.Count -gt 0) { throw ($changes -join '; ') }
    } finally {
        if (!$KeepInputSnapshot) {
            # Only this GUID-owned copy is deleted. Evidence under before/after and the JSON receipts is retained.
            foreach ($owned in @($template, (Join-Path $run 'local-dependencies'), $work)) {
                if (![IO.Path]::GetFullPath($owned).StartsWith($run + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
                    throw 'Refusing cleanup outside the owned structure capture directory.'
                }
                if (Test-Path -LiteralPath $owned) { Remove-Item -LiteralPath $owned -Recurse -Force }
            }
        }
    }
}
