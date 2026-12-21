#requires -Version 7.0
<#
.SYNOPSIS
Run identical stair regressions against pinned main and the candidate, then all Probe tests on the candidate.
.DESCRIPTION
Creates a small Unity 6000.2.6f2 project and isolated package snapshots. Only the two staircase test files are
overlaid on the baseline. Baseline assertion failures are expected evidence; candidate failures, missing cases,
changed held-out samples, thresholds, crashes, and incomplete metrics fail the comparison. No game project is used.
#>
[CmdletBinding()]
param(
    [string]$PackagePath = (Split-Path -Parent $PSScriptRoot),
    [string]$BaselineRef = '154c2b2db5133aa8c8ae8ca8074a5b145e5dc31f',
    [string]$UnityEditor = "$env:ProgramFiles\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe",
    [string]$ArtifactsPath = 'C:\UST',
    [ValidateRange(120, 14400)][int]$TimeoutSeconds = 7200
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path -LiteralPath $PackagePath).ProviderPath
$unity = (Resolve-Path -LiteralPath $UnityEditor).ProviderPath
$runner = Join-Path $root 'Tools~/run-editmode-tests.ps1'
$entries = @('Editor','Tests','Runtime','Plugins','Shaders','package.json','package.json.meta',
    'Editor.meta','Tests.meta','Runtime.meta','Plugins.meta','Shaders.meta')
$stairFiles = @('Tests/Editor/ProbeDiagonalStairFixture.cs','Tests/Editor/ProbeDiagonalStairTests.cs')
foreach ($file in @($runner) + @($stairFiles | ForEach-Object { Join-Path $root $_ })) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required file missing: $file" }
}
$head = (& git -C $root rev-parse --verify HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'PackagePath must be a Git checkout.' }
$baseline = (& git -C $root rev-parse --verify ($BaselineRef + '^{commit}')).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Fetch BaselineRef locally before running this script.' }
$outputRoot = [IO.Path]::GetFullPath($ArtifactsPath).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
$sourceRoot = [IO.Path]::GetFullPath($root).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
if ($outputRoot.StartsWith($sourceRoot, [StringComparison]::OrdinalIgnoreCase) -or
    $sourceRoot.StartsWith($outputRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'ArtifactsPath overlaps the package checkout.' }
$run = Join-Path $outputRoot ('t-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
if (Test-Path -LiteralPath $run) { throw "Run folder already exists: $run" }
$template = Join-Path $run 't'
$packages = @{ A=(Join-Path $run 'pa'); B=(Join-Path $run 'pb') }
$oldMetrics = [Environment]::GetEnvironmentVariable('MESHLAB_STAIR_METRICS_DIR', 'Process')
$oldLevelPlan = [Environment]::GetEnvironmentVariable('MESHLAB_STRUCTURE_LEVEL_PLAN', 'Process')
$sourceHashes = [ordered]@{}
$runs = [ordered]@{}
$reasons = [Collections.Generic.List[string]]::new()
$rows = @()

function Fingerprint([string]$Path) {
    if (!(Test-Path -LiteralPath $Path)) { return '' }
    if (Test-Path -LiteralPath $Path -PathType Leaf) { return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
    $text = @(Get-ChildItem -LiteralPath $Path -File -Force -Recurse | Sort-Object FullName | ForEach-Object {
        [IO.Path]::GetRelativePath($Path, $_.FullName).Replace('\','/') + ' ' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }) -join "`n"
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))).Replace('-', '') }
    finally { $sha.Dispose() }
}
function Save-Json($Value, [string]$Path) {
    $Value | ConvertTo-Json -Depth 50 | Set-Content -LiteralPath $Path -Encoding utf8NoBOM
}
function Read-Run([string]$Output) {
    [xml]$xml = Get-Content -LiteralPath (Join-Path $Output 'tests.xml') -Raw
    $testRun = $xml.DocumentElement
    if ($testRun.LocalName -ne 'test-run') { throw 'Missing NUnit test-run root.' }
    $cases = @($xml.SelectNodes('//test-case'))
    $suiteErrors = @($xml.SelectNodes("//test-suite[@result='Failed' and not(@site='Child')]"))
    return [ordered]@{
        result=$testRun.result; total=$cases.Count; passed=@($cases | Where-Object result -eq 'Passed').Count
        failed=@($cases | Where-Object result -eq 'Failed').Count; suiteErrors=$suiteErrors.Count
        # NUnit marks an unhandled exception as result Failed with label Error; an assertion has no label or Failed.
        errors=@($cases | Where-Object { $_.result -eq 'Failed' -and $_.GetAttribute('label') -eq 'Error' }).Count
        skipped=@($cases | Where-Object { $_.result -ne 'Passed' -and $_.result -ne 'Failed' }).Count
        cases=@($cases | ForEach-Object { [ordered]@{ name=$_.fullname; result=$_.result } })
    }
}

try {
    foreach ($folder in @('Assets','Packages','ProjectSettings')) {
        New-Item -ItemType Directory -Path (Join-Path $template $folder) -Force | Out-Null
    }
    'm_EditorVersion: 6000.2.6f2' | Set-Content -LiteralPath (Join-Path $template 'ProjectSettings/ProjectVersion.txt') -Encoding utf8NoBOM
    $dependencies = [ordered]@{ 'com.unity.test-framework'='1.6.0' }
    foreach ($module in @('ai','animation','assetbundle','audio','director','imageconversion','imgui','jsonserialize',
        'particlesystem','physics','physics2d','terrain','terrainphysics','ui','uielements','unitywebrequest','unitywebrequestassetbundle',
        'unitywebrequestaudio','unitywebrequesttexture','unitywebrequestwww','vehicles','video','vr','wind','xr')) {
        $dependencies['com.unity.modules.' + $module] = '1.0.0'
    }
    Save-Json @{ dependencies=$dependencies } (Join-Path $template 'Packages/manifest.json')
    $archive = Join-Path $run 'base.zip'
    & git -C $root archive --format=zip --output=$archive $baseline
    if ($LASTEXITCODE -ne 0) { throw 'Could not archive the pinned baseline.' }
    Expand-Archive -LiteralPath $archive -DestinationPath $packages.A
    Remove-Item -LiteralPath $archive -Force
    # Run A holds the same top-level entries as run B, not the whole repository.
    Get-ChildItem -LiteralPath $packages.A -Force | Where-Object { $entries -cnotcontains $_.Name } |
        ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
    New-Item -ItemType Directory -Path $packages.B -Force | Out-Null
    foreach ($entry in $entries) {
        $path = Join-Path $root $entry
        $sourceHashes[$entry] = Fingerprint $path
        if (!(Test-Path -LiteralPath $path)) { continue }
        if (((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            ((Test-Path -LiteralPath $path -PathType Container) -and @(Get-ChildItem -LiteralPath $path -Recurse -Force -Attributes ReparsePoint).Count -gt 0)) {
            throw "Package snapshot must be physical, without links: $path"
        }
        Copy-Item -LiteralPath $path -Destination $packages.B -Recurse
        if ((Fingerprint (Join-Path $packages.B $entry)) -cne $sourceHashes[$entry]) { throw "Source changed while copying $entry." }
    }
    $harness = [ordered]@{}
    foreach ($file in $stairFiles) {
        foreach ($suffix in @('', '.meta')) {
            Copy-Item -LiteralPath (Join-Path $root ($file + $suffix)) -Destination (Join-Path $packages.A ($file + $suffix)) -Force
            $harness[$file + $suffix] = Fingerprint (Join-Path $root ($file + $suffix))
        }
    }
    $snapshotHashes = @{ A=(Fingerprint $packages.A); B=(Fingerprint $packages.B) }
    $patch = Join-Path $run 'candidate-tracked.patch'
    & git -C $root diff --binary --no-ext-diff --output=$patch HEAD -- @entries
    if ($LASTEXITCODE -ne 0) { throw 'Could not record the candidate diff.' }
    $status = @(& git -C $root status --porcelain=v1 --untracked-files=all -- @entries)
    if ($LASTEXITCODE -ne 0) { throw 'Could not record candidate status.' }
    Save-Json ([ordered]@{
        requiredUnity='6000.2.6f2'; baseline=$baseline; candidateHead=$head; candidateStatus=$status
        candidateTrackedPatchSha256=(Fingerprint $patch); sourceTrees=$sourceHashes; snapshotHashes=$snapshotHashes
        sharedStairHarness=$harness; runnerSha256=(Fingerprint $runner); templateSha256=(Fingerprint $template)
        expectedStairCases=43; expectedFlightMetrics=39; baselineAssertionsMayFail=$true
        metricKind='Physical geometry and tetrahedral interpolation; not baked irradiance'; gameProjectUsed=$false
    }) (Join-Path $run 'run-info.json')
    [Environment]::SetEnvironmentVariable('MESHLAB_STRUCTURE_LEVEL_PLAN', $null, 'Process')
    foreach ($label in @('A','B','B-Probe')) {
        $output = Join-Path $run $label
        $metrics = Join-Path $output 'metrics'
        New-Item -ItemType Directory -Path $metrics -Force | Out-Null
        [Environment]::SetEnvironmentVariable('MESHLAB_STAIR_METRICS_DIR', $metrics, 'Process')
        $package = if ($label -eq 'A') { $packages.A } else { $packages.B }
        $filter = if ($label -eq 'B-Probe') { 'SashaRX.UnityMeshLab.Tests.Probe' } else { 'SashaRX.UnityMeshLab.Tests.ProbeDiagonalStairTests' }
        $runError = $null
        try {
            & $runner -Root $package -TemplateProject $template -UnityPath $unity -Output $output `
                -TestFilter $filter -TimeoutSeconds $TimeoutSeconds -WorkRoot (Join-Path $run 'w')
        } catch { $runError = $_.Exception.Message }
        try {
            $record = Read-Run $output
            $record['runnerError'] = $runError
            $runs[$label] = $record
            if ($label -ne 'A' -and $runError) { $reasons.Add("$label failed: $runError") }
            if ($label -ne 'B-Probe' -and ($record.total -ne 43 -or $record.skipped -ne 0 -or $record.suiteErrors -ne 0)) {
                $reasons.Add("$label did not execute all 43 requested stair cases without skips or suite errors.")
            }
            if ($label -eq 'B-Probe') {
                if ($record.passed -le 43) { $reasons.Add('The full Probe run must pass more tests than the 43-case staircase fixture alone.') }
                if ($runs.Contains('B')) {
                    $broadNames = @($record.cases | ForEach-Object { $_.name })
                    foreach ($test in $runs['B'].cases) {
                        if ($broadNames -cnotcontains $test.name) { $reasons.Add("The broad Probe run omitted $($test.name).") }
                    }
                }
            }
            # An expected failing baseline must still have ordinary assertion cases and a complete result, not a crash:
            # judged by the NUnit evidence (all 43 cases above, no suite errors, failures that are assertions, not
            # exceptions), never by the wording of the runner's error.
            if ($label -eq 'A' -and $runError -and ($record.failed -eq 0 -or $record.errors -gt 0)) {
                $reasons.Add('Baseline failed for a reason other than ordinary NUnit assertion failures (inspect exit code, timeout or crash).')
            }
        } catch { $reasons.Add("$label NUnit evidence is incomplete: $($_.Exception.Message)") }
    }
    $keysA = @(Get-ChildItem -LiteralPath (Join-Path $run 'A/metrics') -Filter 'flight-*.json' -File | Select-Object -ExpandProperty Name | Sort-Object)
    $keysB = @(Get-ChildItem -LiteralPath (Join-Path $run 'B/metrics') -Filter 'flight-*.json' -File | Select-Object -ExpandProperty Name | Sort-Object)
    if ($keysA.Count -ne 39 -or $keysB.Count -ne 39 -or ($keysA -join "`n") -cne ($keysB -join "`n")) {
        $reasons.Add('Expected 39 matching flight metric files in both A and B.')
    }
    $rows = @($keysA | Where-Object { $keysB -contains $_ } | ForEach-Object {
        $name = $_
        $a = Get-Content -LiteralPath (Join-Path $run ('A/metrics/' + $name)) -Raw | ConvertFrom-Json
        $b = Get-Content -LiteralPath (Join-Path $run ('B/metrics/' + $name)) -Raw | ConvertFrom-Json
        foreach ($key in @('test','unity','yaw','rise','landingThickness','landingHeight','gridShift','heldOutPoints','sampledPositions','sampledKinds','leakThreshold','heavyLeakThreshold','cornerRadius')) {
            if (($a.$key | ConvertTo-Json -Depth 20 -Compress) -cne ($b.$key | ConvertTo-Json -Depth 20 -Compress)) {
                $reasons.Add("$name has unmatched $key; this is not a controlled A/B.")
            }
        }
        if ($b.unity -cne '6000.2.6f2' -or [Math]::Abs($b.leakThreshold - 0.1) -gt 0.000001 -or
            [Math]::Abs($b.heavyLeakThreshold - 0.5) -gt 0.000001 -or [Math]::Abs($b.cornerRadius - 0.9) -gt 0.000001) {
            $reasons.Add("$name has a wrong Unity version or changed acceptance thresholds.")
        }
        [ordered]@{
            case=$name; yaw=$b.yaw; rise=$b.rise; gridShift=$b.gridShift; slab=$b.landingThickness
            probesA=$a.probes; probesB=$b.probes; probeDelta=($b.probes - $a.probes)
            isolationA=$a.isolation; isolationB=$b.isolation; coverageA=$a.coverage; coverageB=$b.coverage
            leakMaxA=$a.leakMax; leakMaxB=$b.leakMax; slabLeakMaxA=$a.slabLeakMax; slabLeakMaxB=$b.slabLeakMax
            outsideA=$a.outside; outsideB=$b.outside; solidA=$a.probesInSolid; solidB=$b.probesInSolid
            heldOutPoints=$b.heldOutPoints; physicsRaysA=$a.physicsRays; physicsRaysB=$b.physicsRays
            secondsA=$a.seconds; secondsB=$b.seconds
        }
    })
    Save-Json ([ordered]@{ baseline=$baseline; candidateHead=$head; cases=$rows; metricKind='Geometric leak on identical held-out positions; not baked irradiance' }) (Join-Path $run 'comparison.json')
    $rows | ForEach-Object { [pscustomobject]$_ } | Format-Table yaw,rise,gridShift,slab,probesA,probesB,slabLeakMaxA,slabLeakMaxB -AutoSize
    foreach ($label in @('A','B')) {
        if ((Fingerprint $packages[$label]) -cne $snapshotHashes[$label]) { $reasons.Add("$label package snapshot changed during its runs.") }
    }
} catch { $reasons.Add($_.Exception.Message) }
finally {
    [Environment]::SetEnvironmentVariable('MESHLAB_STAIR_METRICS_DIR', $oldMetrics, 'Process')
    [Environment]::SetEnvironmentVariable('MESHLAB_STRUCTURE_LEVEL_PLAN', $oldLevelPlan, 'Process')
    foreach ($entry in $sourceHashes.Keys) {
        if ((Fingerprint (Join-Path $root $entry)) -cne $sourceHashes[$entry]) { $reasons.Add("Source $entry changed during the test run.") }
    }
    if (Test-Path -LiteralPath $run) {
        Save-Json ([ordered]@{ completed=($rows.Count -eq 39 -and $reasons.Count -eq 0); runs=$runs; reasons=@($reasons); gameProjectUsed=$false }) (Join-Path $run 'validation.json')
    }
    Write-Output "Stair regression A/B evidence: $run"
}
if ($reasons.Count -gt 0) { throw ('Stair regression A/B failed: ' + ($reasons -join '; ')) }
