#requires -Version 7.0
<#
.SYNOPSIS
Capture Area_0_01_Staircase on the parent of PR 974 and its final head, using isolated copies of one game-project snapshot.
.NOTES
The source project is never opened in Unity. No scene is saved, no probe group is changed, and no lighting is baked.
Results are new GUID-named directories. Package revisions, settings and input hashes are recorded. Requires Git, tar,
an activated Unity 6000.2.6f2 and enough free disk space for the game Assets and one generated Unity project.
#>
[CmdletBinding()]
param(
    [string]$PackagePath = (Split-Path -Parent $PSScriptRoot),
    [Parameter(Mandatory)][string]$SourceProject,
    [string]$ScenePath,
    [string]$Zone = 'Area_0_01_Staircase',
    [string]$UnityEditor = "$env:ProgramFiles\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe",
    [string]$SettingsJson,
    [string]$ArtifactsPath = (Join-Path ([IO.Path]::GetTempPath()) 'UnityMeshLab-PR974'),
    [ValidateRange(60, 14400)][int]$TimeoutSeconds = 7200
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $PackagePath).ProviderPath
$source = (Resolve-Path -LiteralPath $SourceProject).ProviderPath
$unity = (Resolve-Path -LiteralPath $UnityEditor).ProviderPath
if (!$ScenePath) {
    $found = @(Get-ChildItem -LiteralPath (Join-Path $source 'Assets') -Recurse -File -Filter 'Level_Plan.unity')
    if ($found.Count -ne 1) { throw 'Specify -ScenePath Assets/.../Level_Plan.unity: exactly one matching scene was not found.' }
    $ScenePath = [IO.Path]::GetRelativePath($source, $found[0].FullName)
}
$ScenePath = $ScenePath.Replace('\', '/')
if (!$ScenePath.StartsWith('Assets/') -or !$ScenePath.EndsWith('.unity') -or ($ScenePath.Split('/') -contains '..')) {
    throw 'ScenePath must be the exact Assets/.../Level_Plan.unity path, without .. segments.'
}
$sceneFile = Join-Path $source $ScenePath
if (!(Test-Path -LiteralPath $sceneFile -PathType Leaf)) { throw "Missing source scene: $sceneFile" }
$version = Get-Content -LiteralPath (Join-Path $source 'ProjectSettings/ProjectVersion.txt') -Raw
if ($version -notmatch '(?m)^m_EditorVersion: 6000\.2\.6f2\s*$') { throw 'SourceProject must target Unity 6000.2.6f2.' }
function Test-Overlap([string]$a, [string]$b) {
    $a = [IO.Path]::GetFullPath($a).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    $b = [IO.Path]::GetFullPath($b).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    $a.StartsWith($b, [StringComparison]::OrdinalIgnoreCase) -or $b.StartsWith($a, [StringComparison]::OrdinalIgnoreCase)
}
function Tree-Fingerprint([string]$path) {
    if (!(Test-Path -LiteralPath $path)) { return '' }
    $rows = Get-ChildItem -LiteralPath $path -File -Recurse -Force | Sort-Object FullName | ForEach-Object {
        [IO.Path]::GetRelativePath($path, $_.FullName) + ' ' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($rows -join "`n"))
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '') }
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
foreach ($kept in @($root, $source)) {
    if (Test-Overlap $ArtifactsPath $kept) { throw 'ArtifactsPath must be outside the source project and package checkout.' }
}
$capture = Join-Path $root 'Tests/Editor/ProbeStairLevelPlanTests.cs'
$runner = Join-Path $root 'Tools~/run-editmode-tests.ps1'
foreach ($required in @($capture, ($capture + '.meta'), $runner)) {
    if (!(Test-Path -LiteralPath $required -PathType Leaf)) { throw "Missing $required; apply the whole PR 974 test patch." }
}
$revisions = [ordered]@{
    before = '4aea609bcfa6b31aa89c8fd25d6a695c534c3342'
    after = '19fb890e7a7bd4bb2b3f081c29b01bbeef48108b'
}
foreach ($sha in $revisions.Values) {
    & git -C $root cat-file -e "$sha^{commit}"
    if ($LASTEXITCODE -ne 0) { throw "Revision $sha is unavailable; fetch its history before running." }
}
$run = Join-Path ([IO.Path]::GetFullPath($ArtifactsPath)) ('stair-ab-' + [Guid]::NewGuid().ToString('N'))
$template = Join-Path $run 'input-project'
$areas = Join-Path $run 'input-areas'
$settingsPath = Join-Path $run 'settings.json'
$sceneHash = (Get-FileHash -LiteralPath $sceneFile -Algorithm SHA256).Hash
$token = [Guid]::NewGuid().ToString('N')
$names = @('LEVEL_PLAN','ISOLATION_TOKEN','SCENE','ZONE','OUTPUT','REVISION','SETTINGS','AREAS')
$previousEnvironment = @{}
foreach ($name in $names) { $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable('MESHLAB_STAIR_' + $name, 'Process') }
try {
    New-Item -ItemType Directory -Path $template, $areas -Force | Out-Null
    # The original project is read only. Capture its inputs once, then use this same snapshot for both revisions.
    foreach ($folder in @('Assets','ProjectSettings','Packages')) {
        $inputFolder = Join-Path $source $folder
        if (!(Test-Path -LiteralPath $inputFolder -PathType Container)) { throw "Missing $inputFolder" }
        # Reject links rather than accidentally opening or writing an external working tree during import.
        if ((Get-Item -LiteralPath $inputFolder).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Source $folder is a link. Use a physical snapshot." }
        $links = @(Get-ChildItem -LiteralPath $inputFolder -Recurse -Force -Attributes ReparsePoint)
        if ($links.Count -gt 0) { throw "Source $folder contains reparse points. Make a physical snapshot before running: $($links[0].FullName)" }
        Copy-Item -LiteralPath $inputFolder -Destination $template -Recurse
    }
    $areasSource = Join-Path $source 'Library/MeshLab/ProbeAreas'
    if (Test-Path -LiteralPath $areasSource) {
        Get-ChildItem -LiteralPath $areasSource -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $areas }
    }
    if ($SettingsJson) { Copy-Item -LiteralPath (Resolve-Path -LiteralPath $SettingsJson).ProviderPath -Destination $settingsPath }
    else {
        # These are explicit fresh diagnostic defaults, not the unavailable settings of the 18 December historical report.
        [ordered]@{
            cellSize = 0.05; poseRadius = 0.2; poseHeight = 0.5; stepHeight = 0.3; seedHeight = 1.0; sealGap = 0.3
            maxCells = 40000000; leakSamples = 64; margin = 1.5; proxyMaxSize = 0.5; minSpacing = 0.35
            redundancyError = 0.2; fillSpacing = 3.0; glassIsolates = $true; lightSources = $true; bakeryLightSources = $true
            timeoutSeconds = [Math]::Max(30, $TimeoutSeconds - 120)
        } | ConvertTo-Json | Set-Content -LiteralPath $settingsPath -Encoding utf8NoBOM
    }
    $token | Set-Content -LiteralPath (Join-Path $template 'ProjectSettings/PR974-Isolated-Input.txt') -Encoding utf8NoBOM
    $manifestPath = Join-Path $template 'Packages/manifest.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
    # Local dependencies must be copied too: the generated project's manifest must never point into the source project.
    $dependencyIndex = 0
    foreach ($name in @($manifest.dependencies.Keys)) {
        $entry = [string]$manifest.dependencies[$name]
        if ($name -eq 'com.sasharx.unitymeshlab' -or !$entry.StartsWith('file:')) { continue }
        $filePath = $entry.Substring(5)
        if (![IO.Path]::IsPathRooted($filePath)) { $filePath = Join-Path (Join-Path $source 'Packages') $filePath }
        $filePath = (Resolve-Path -LiteralPath $filePath).ProviderPath
        if (!(Test-Path -LiteralPath $filePath -PathType Container)) { throw "Local package archives are not handled automatically: $name. Use a physical package directory snapshot." }
        if (((Get-Item -LiteralPath $filePath).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            @(Get-ChildItem -LiteralPath $filePath -Recurse -Force -Attributes ReparsePoint).Count -gt 0) { throw "Local package $name contains links; use a physical snapshot." }
        $packageJson = Get-Content -LiteralPath (Join-Path $filePath 'package.json') -Raw | ConvertFrom-Json -AsHashtable
        if ($packageJson.ContainsKey('dependencies') -and @($packageJson.dependencies.Values | Where-Object { ([string]$_).StartsWith('file:') }).Count -gt 0) {
            throw "Local package $name has nested file dependencies; snapshot and resolve those explicitly before running."
        }
        $localCopy = Join-Path $run ('local-dependencies/' + $dependencyIndex)
        $dependencyIndex++
        New-Item -ItemType Directory -Path $localCopy -Force | Out-Null
        Get-ChildItem -LiteralPath $filePath -Force | Where-Object { $_.Name -ne '.git' } | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination $localCopy -Recurse
        }
        $manifest.dependencies[$name] = 'file:' + $localCopy.Replace('\','/')
    }
    # An embedded copy shadows a manifest file dependency. Remove it only from the owned snapshot.
    $embedded = Join-Path $template 'Packages/com.sasharx.unitymeshlab'
    if (Test-Path -LiteralPath $embedded) { Remove-Item -LiteralPath $embedded -Recurse -Force }
    $manifest | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
    $localInputsHash = Tree-Fingerprint (Join-Path $run 'local-dependencies')
    if ((Get-FileHash -LiteralPath (Join-Path $template $ScenePath) -Algorithm SHA256).Hash -ne $sceneHash -or
        (Get-FileHash -LiteralPath $sceneFile -Algorithm SHA256).Hash -ne $sceneHash) { throw 'The scene changed while input files were copied; repeat from a stable snapshot.' }
    [ordered]@{
        requiredUnity = '6000.2.6f2'; scene = $ScenePath; zone = $Zone; sourceSceneSha256 = $sceneHash
        revisions = $revisions; settingsSha256 = (Get-FileHash -LiteralPath $settingsPath -Algorithm SHA256).Hash
        settingsOrigin = $(if ($SettingsJson) { 'provided JSON' } else { 'fresh diagnostic defaults; historical report settings unavailable' })
        calculation = 'One selected room with neighbour context; not a whole-level bake or the UI open-space pass'
        artifacts = $run
    } | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $run 'run-info.json') -Encoding utf8NoBOM
    [Environment]::SetEnvironmentVariable('MESHLAB_STAIR_LEVEL_PLAN', '1', 'Process')
    [Environment]::SetEnvironmentVariable('MESHLAB_STAIR_ISOLATION_TOKEN', $token, 'Process')
    [Environment]::SetEnvironmentVariable('MESHLAB_STAIR_SCENE', $ScenePath, 'Process')
    [Environment]::SetEnvironmentVariable('MESHLAB_STAIR_ZONE', $Zone, 'Process')
    [Environment]::SetEnvironmentVariable('MESHLAB_STAIR_SETTINGS', $settingsPath, 'Process')
    [Environment]::SetEnvironmentVariable('MESHLAB_STAIR_AREAS', $areas, 'Process')
    foreach ($label in $revisions.Keys) {
        $sha = $revisions[$label]
        $package = Join-Path $run ('package-' + $label)
        $archive = Join-Path $run ($label + '.tar')
        New-Item -ItemType Directory -Path $package -Force | Out-Null
        & git -C $root archive --format=tar "--output=$archive" $sha
        if ($LASTEXITCODE -ne 0) { throw "git archive failed for $sha" }
        & tar -xf $archive -C $package
        if ($LASTEXITCODE -ne 0) { throw "tar failed for $sha" }
        Remove-Item -LiteralPath $archive
        Copy-Item -LiteralPath $capture, ($capture + '.meta') -Destination (Join-Path $package 'Tests/Editor')
        $output = Join-Path $run $label
        New-Item -ItemType Directory -Path $output -Force | Out-Null
        [Environment]::SetEnvironmentVariable('MESHLAB_STAIR_OUTPUT', $output, 'Process')
        [Environment]::SetEnvironmentVariable('MESHLAB_STAIR_REVISION', $sha, 'Process')
        & $runner -Root $package -TemplateProject $template -UnityPath $unity -Output $output `
            -TestFilter 'SashaRX.UnityMeshLab.Tests.ProbeStairLevelPlanTests.CaptureAreaWithoutChangingTheScene' `
            -TimeoutSeconds $TimeoutSeconds -WorkRoot (Join-Path $run 'unity-work')
        [xml]$xml = Get-Content -LiteralPath (Join-Path $output 'tests.xml') -Raw
        $cases = @($xml.SelectNodes('//test-case'))
        if ($cases.Count -ne 1 -or $cases[0].result -ne 'Passed') { throw "$label must execute exactly one passing capture; no skips/inconclusive cases." }
        if (!(Test-Path -LiteralPath (Join-Path $output 'metrics.json'))) { throw "$label produced no fresh metrics." }
        if ((Tree-Fingerprint (Join-Path $run 'local-dependencies')) -cne $localInputsHash) {
            throw 'A Unity run changed the shared local-package snapshot. Prepare stable physical packages before comparing.'
        }
    }
    $before = Get-Content -LiteralPath (Join-Path $run 'before/metrics.json') -Raw | ConvertFrom-Json
    $after = Get-Content -LiteralPath (Join-Path $run 'after/metrics.json') -Raw | ConvertFrom-Json
    $reasons = [Collections.Generic.List[string]]::new()
    $lockFingerprints = @{}
    foreach ($label in $revisions.Keys) {
        $lock = Get-Content -LiteralPath (Join-Path $run "$label/resolved-packages-lock.json") -Raw | ConvertFrom-Json -AsHashtable
        [void]$lock.dependencies.Remove('com.sasharx.unitymeshlab')
        $lockFingerprints[$label] = Sorted-Object $lock | ConvertTo-Json -Depth 50 -Compress
    }
    if ($lockFingerprints.before -cne $lockFingerprints.after) { $reasons.Add('Resolved dependency graph differs between revisions') }
    foreach ($key in @('sceneSha256','dependencySha256','rulesJson','areasJson','scenePath','zone','unityVersion')) {
        if ($before.$key -cne $after.$key) { $reasons.Add("Input mismatch: $key") }
    }
    if ($before.sceneSha256 -ine $sceneHash -or $after.sceneSha256 -ine $sceneHash) { $reasons.Add('Generated scene bytes differ from the original source snapshot') }
    if (($before.settings | ConvertTo-Json -Compress) -cne ($after.settings | ConvertTo-Json -Compress)) { $reasons.Add('Settings differ') }
    # Match exact sample coordinates from both measurements. Missing samples must not improve averages silently.
    function Point-Key($point) { $point.zone + '|' + ($point.position | ConvertTo-Json -Compress) }
    $beforePoints = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach ($point in $before.points) { $beforePoints[(Point-Key $point)] = $point }
    $afterPoints = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach ($point in $after.points) { $afterPoints[(Point-Key $point)] = $point }
    if (@($before.points).Count -ne $beforePoints.Count -or @($after.points).Count -ne $afterPoints.Count) {
        $reasons.Add('Duplicate player sample coordinates prevent an unambiguous one-to-one comparison')
    }
    $missing = @($beforePoints.Keys | Where-Object { !$afterPoints.ContainsKey($_) })
    $extra = @($afterPoints.Keys | Where-Object { !$beforePoints.ContainsKey($_) })
    $common = @($beforePoints.Keys | Where-Object { $afterPoints.ContainsKey($_) })
    $newLightLeaks = @($common | Where-Object { $beforePoints[$_].inside -and $afterPoints[$_].inside -and $beforePoints[$_].leak -le 0.1 -and $afterPoints[$_].leak -gt 0.1 })
    $worsened = @($common | Where-Object { $beforePoints[$_].inside -and $afterPoints[$_].inside -and $afterPoints[$_].leak -gt $beforePoints[$_].leak + 0.00001 })
    $pointChanges = @($worsened | ForEach-Object {
        [ordered]@{ zone = $afterPoints[$_].zone; position = $afterPoints[$_].position; before = $beforePoints[$_].leak; after = $afterPoints[$_].leak; delta = $afterPoints[$_].leak - $beforePoints[$_].leak }
    })
    if ($missing.Count -ne 0 -or $extra.Count -ne 0) { $reasons.Add('Player sample set differs; metrics are not directly comparable') }
    if ($after.outside -ne 0) { $reasons.Add('Player use points remain outside the probe hull') }
    if ($after.abovePointFive -ne 0) { $reasons.Add('Heavy leaks remain above the production 0.5 cutoff') }
    if ($after.insideGeometry -ne 0) { $reasons.Add('Probes inside geometry remain, or that check was unavailable') }
    if ($after.isolation -gt $before.isolation) { $reasons.Add('Accepted isolation count increased') }
    $deltas = [ordered]@{}
    foreach ($key in @('accepted','isolation','structure','addedIsolation','addedCoverage','playerPoints','outside','abovePointOne','abovePointFive','maxLeak','meanLeak','p95Leak','insideGeometry','seconds')) {
        $deltas[$key] = [ordered]@{ before = $before.$key; after = $after.$key; delta = $after.$key - $before.$key }
    }
    [ordered]@{
        geometricCriteriaPassed = $reasons.Count -eq 0; lightingQualityValidated = $false
        reasons = @($reasons); missingSamples = $missing.Count; extraSamples = $extra.Count
        unresolvedLightLeakReviewRequired = $after.abovePointOne -gt 0; newLeaksAbovePointOne = $newLightLeaks.Count
        worsenedCoveredPoints = $worsened.Count; worsenedPointDetails = $pointChanges
        metrics = $deltas; note = 'Geometric coverage/leak proxy only. Lighting quality still needs the same bake and visual review on an isolated Level_Plan copy.'
    } | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $run 'comparison.json') -Encoding utf8NoBOM
    $deltas.Keys | ForEach-Object { [pscustomobject]@{ Metric = $_; Before = $deltas[$_].before; After = $deltas[$_].after; Delta = $deltas[$_].delta } } | Format-Table -AutoSize
    if ($reasons.Count -ne 0) { throw ('A/B acceptance needs investigation: ' + ($reasons -join '; ')) }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable('MESHLAB_STAIR_' + $name, $previousEnvironment[$name], 'Process') }
    Write-Output "PR974 evidence: $run"
    if ((Get-FileHash -LiteralPath $sceneFile -Algorithm SHA256).Hash -ne $sceneHash) { throw 'The original scene bytes changed while capture was running. Inspect the source project.' }
}
