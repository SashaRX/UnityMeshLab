#requires -Version 7.0
<#
.SYNOPSIS
Capture PR #906 furniture metrics in an isolated Unity 6000.2.6f2 project.
.DESCRIPTION
The source checkout must be clean. Its actual HEAD identifies the experiment;
ExpectedHead optionally pins that exact commit. HEAD must descend from the
immutable PR906 production baseline, with unchanged production code. The existing
run-editmode-tests.ps1 owns the disposable consumer project. Original FBX/.meta,
package sources, and an optional external template are hashed before and after,
including on failure. A fresh Output is required; no previous result is reused.

InventoryOnly imports temporary FBX copies to discover real mesh names and
attribute hashes. It produces review-manifest.json, not detector measurements.
Review that manifest before a second run with Manifest. Generated LODs can be
measured without a manifest, but this cannot establish manual-LOD coverage.

If TemplateProject is omitted, a minimal test template is generated in Output.
This needs a locally activated editor and access to the normal Unity package
cache/registry. Neither mode opens the production game project.
.EXAMPLE
pwsh -NoProfile -File Tools~/run-pr906-furniture-metrics.ps1 -Root . -Corpus D:/Fixtures/Furniture -Output D:/Results/PR906-inventory -InventoryOnly
.EXAMPLE
pwsh -NoProfile -File Tools~/run-pr906-furniture-metrics.ps1 -Root . -Corpus D:/Fixtures/Furniture -Manifest D:/Results/PR906-inventory/review-manifest.json -Output D:/Results/PR906-measurement
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][string]$Corpus,
    [Parameter(Mandatory)][string]$Output,
    [string]$TemplateProject,
    [string]$UnityPath = 'C:/Program Files/Unity/Hub/Editor/6000.2.6f2/Editor/Unity.exe',
    [string]$Manifest,
    [string]$Python = 'python',
    [ValidatePattern('^([0-9a-fA-F]{40})?$')][string]$ExpectedHead = '',
    [ValidateRange(1, 86400)][int]$TimeoutSeconds = 14400,
    [string]$WorkRoot = (Join-Path ([IO.Path]::GetTempPath()) 'UnityMeshLab-PR906-work'),
    [switch]$InventoryOnly
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$requiredVersion = '6000.2.6f2'
$baselineHead = 'f818aac7dc2f1e01f61f4782517cd941c0d4ee3c'

function Write-JsonFile([string]$Path, $Value) {
    ConvertTo-Json -InputObject $Value -Depth 32 | Set-Content -LiteralPath $Path -Encoding utf8
}

function Test-PathOverlap([string]$First, [string]$Second) {
    $separator = [IO.Path]::DirectorySeparatorChar
    $a = [IO.Path]::GetFullPath($First).TrimEnd('\', '/') + $separator
    $b = [IO.Path]::GetFullPath($Second).TrimEnd('\', '/') + $separator
    return $a.StartsWith($b, [StringComparison]::OrdinalIgnoreCase) -or
        $b.StartsWith($a, [StringComparison]::OrdinalIgnoreCase)
}

function Assert-NoLinkAncestors([string]$Path) {
    $candidate = [IO.Path]::GetFullPath($Path)
    while ($candidate) {
        if (Test-Path -LiteralPath $candidate) {
            $item = Get-Item -LiteralPath $candidate -Force
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Linked paths are not supported for this isolated experiment: $candidate"
            }
        }
        $parent = [IO.Path]::GetDirectoryName($candidate)
        if ($parent -eq $candidate) { break }
        $candidate = $parent
    }
}

function Get-Snapshot([string]$Base, [string[]]$Entries, [switch]$CorpusFiles) {
    $found = [Collections.Generic.List[object]]::new()
    foreach ($entry in $Entries) {
        $path = if ($entry -eq '.') { $Base } else { Join-Path $Base $entry }
        if (!(Test-Path -LiteralPath $path)) { continue }
        $item = Get-Item -LiteralPath $path -Force
        $children = if ($item.PSIsContainer) { @(Get-ChildItem -LiteralPath $path -Recurse -Force) } else { @($item) }
        foreach ($file in $children) {
            if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "A protected input contains a link: $($file.FullName)"
            }
            if ($file.PSIsContainer) { continue }
            if ($CorpusFiles -and $file.Extension -notin @('.fbx', '.meta')) { continue }
            $found.Add([ordered]@{
                path = [IO.Path]::GetRelativePath($Base, $file.FullName).Replace('\', '/')
                bytes = $file.Length
                sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            })
        }
    }
    return @($found | Sort-Object { $_.path } -Unique)
}

function New-TestTemplate([string]$Path) {
    foreach ($folder in @('Assets', 'Packages', 'ProjectSettings')) {
        New-Item -ItemType Directory -Path (Join-Path $Path $folder) -Force | Out-Null
    }
    $dependencies = [ordered]@{
        'com.unity.test-framework' = '1.6.0'
        'com.unity.formats.fbx' = '5.1.5'
    }
    # Same module set as the repository's isolated visibility runner.
    foreach ($module in @('ai', 'physics', 'terrain', 'terrainphysics', 'imgui', 'ui',
            'uielements', 'jsonserialize', 'imageconversion', 'animation', 'audio',
            'assetbundle', 'unitywebrequest', 'unitywebrequesttexture')) {
        $dependencies['com.unity.modules.' + $module] = '1.0.0'
    }
    Write-JsonFile (Join-Path $Path 'Packages/manifest.json') @{ dependencies = $dependencies }
    "m_EditorVersion: $requiredVersion" | Set-Content -LiteralPath (Join-Path $Path 'ProjectSettings/ProjectVersion.txt')
}

function Get-EditorVersion([string]$Executable) {
    $product = [Diagnostics.FileVersionInfo]::GetVersionInfo($Executable).ProductVersion
    # PE metadata is retained for diagnosis; its formatting is not the runtime
    # version contract. Query the editor itself, then require the same exact
    # Application.unityVersion in the C# capture. A folder name is insufficient.
    $info = [Diagnostics.ProcessStartInfo]::new($Executable)
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.ArgumentList.Add('-version')
    $process = [Diagnostics.Process]::Start($info)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(30000)) {
            $process.Kill($true)
            throw 'Unity -version timed out after 30 seconds.'
        }
        $version = ($stdout.GetAwaiter().GetResult() + "`n" + $stderr.GetAwaiter().GetResult()).Trim()
        if ($process.ExitCode -ne 0 -or $version -notmatch ('(?m)^' + [regex]::Escape($requiredVersion) + '(?:\s|$)')) {
            throw "Unity -version did not confirm $requiredVersion (exit $($process.ExitCode)): $version"
        }
        return [ordered]@{ required = $requiredVersion; productVersion = $product; commandOutput = $version }
    }
    finally { $process.Dispose() }
}

function Assert-RequiredTestPassed([string]$XmlPath, [string]$FullName) {
    $document = [xml]::new()
    $document.Load($XmlPath)
    $nodes = @($document.SelectNodes('//test-case') | Where-Object { $_.GetAttribute('fullname') -eq $FullName })
    if ($nodes.Count -ne 1 -or $nodes[0].GetAttribute('result') -ne 'Passed') {
        throw "Required corpus test did not pass exactly once: $FullName"
    }
}

function Assert-MeasurementCapture([string]$Path, [Collections.Generic.Dictionary[string,string]]$ModelHashes, [string]$Head) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw 'Unity wrote no measurement capture.' }
    $reader = [IO.StreamReader]::new($Path)
    $complete = $null
    $okCount = 0
    $lineNumber = 0
    $seenModels = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $arrays = @('faceTexels', 'faceProjectionTexels', 'faceGapTexels', 'faceFacingTexels',
        'faceFacingGapTexels', 'faceSlideTexels', 'faceRemainderTexels', 'faceTruth', 'faceChecks')
    try {
        while (!$reader.EndOfStream) {
            $line = $reader.ReadLine()
            $lineNumber++
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            if ($null -ne $complete) { throw "Records follow the terminal capture row at line $lineNumber." }
            $row = ConvertFrom-Json -InputObject $line -AsHashtable
            if ($row.status -eq 'complete') { $complete = $row; continue }
            if ($row.status -eq 'error') { throw "Capture contains an error row at line $lineNumber." }
            if ($row.status -notin @('measured', 'skipped', 'excluded')) { throw "Unknown capture status at line $lineNumber." }
            if ($row.ContainsKey('model') -and $row.model) {
                if (!$ModelHashes.ContainsKey($row.model)) { throw "Unknown corpus model at line ${lineNumber}: $($row.model)" }
                [void]$seenModels.Add($row.model)
            }
            if ($row.status -ne 'measured') { continue }
            $okCount++
            if ($row.unityVersion -ne $requiredVersion -or $row.packageHead -ne $Head) {
                throw "Capture provenance mismatch at line $lineNumber."
            }
            if (!$ModelHashes.ContainsKey($row.model) -or $row.modelHash -cne $ModelHashes[$row.model]) {
                throw "Capture FBX hash differs from original input at line $lineNumber."
            }
            foreach ($name in $arrays) {
                if (!$row.ContainsKey($name) -or $null -eq $row[$name] -or @($row[$name]).Count -ne $row.faces) {
                    throw "Missing or incomplete $name per-face export at line $lineNumber."
                }
            }
        }
    }
    finally { $reader.Dispose() }
    if ($null -eq $complete -or $complete.errorCount -ne 0 -or $complete.fileCount -ne $ModelHashes.Count -or
            $complete.caseCount -ne $okCount -or $okCount -le 0 -or $seenModels.Count -ne $ModelHashes.Count) {
        throw 'Measurement capture has no complete, nonempty, error-free terminal accounting.'
    }
    if ($complete.schema -ne 2 -or $complete.unityVersion -ne $requiredVersion -or $complete.packageHead -ne $Head) {
        throw 'Measurement terminal provenance does not match the pinned run.'
    }
    return $okCount
}

$Root = (Resolve-Path -LiteralPath $Root).ProviderPath
$Corpus = (Resolve-Path -LiteralPath $Corpus).ProviderPath
$Output = [IO.Path]::GetFullPath($Output)
$WorkRoot = [IO.Path]::GetFullPath($WorkRoot)
if (!(Test-Path -LiteralPath $Corpus -PathType Container)) { throw 'Corpus must be a directory.' }
if (Test-Path -LiteralPath $Output) { throw 'Output already exists; use a fresh directory for every run.' }
if ($InventoryOnly -and $Manifest) { throw 'InventoryOnly creates a review manifest; omit Manifest in this mode.' }
if ($TemplateProject) { $TemplateProject = (Resolve-Path -LiteralPath $TemplateProject).ProviderPath }
if ($Manifest) { $Manifest = (Resolve-Path -LiteralPath $Manifest).ProviderPath }
foreach ($path in @($Root, $Corpus, $Output, $WorkRoot, $TemplateProject, $Manifest) | Where-Object { $_ }) {
    Assert-NoLinkAncestors $path
}
foreach ($kept in @($Root, $Corpus, $TemplateProject, $Manifest) | Where-Object { $_ }) {
    if (Test-PathOverlap $Output $kept) { throw "Output overlaps protected input: $kept" }
    if (Test-PathOverlap $WorkRoot $kept) { throw "WorkRoot overlaps protected input: $kept" }
}
if (Test-PathOverlap $Output $WorkRoot) { throw 'Output and WorkRoot must be separate directories.' }

$head = [string](& git --no-optional-locks -C $Root rev-parse --verify HEAD)
if ($LASTEXITCODE -ne 0 -or $head -notmatch '^[0-9a-f]{40}$') { throw 'Cannot resolve a full source checkout HEAD.' }
if ($ExpectedHead -and $head -ne $ExpectedHead) { throw "Checkout HEAD '$head' differs from ExpectedHead '$ExpectedHead'." }
& git --no-optional-locks -C $Root merge-base --is-ancestor $baselineHead $head
if ($LASTEXITCODE -ne 0) { throw "Checkout HEAD must descend from production baseline '$baselineHead'; fetch its history before running." }
$productionPaths = @('Editor', 'Editor.meta', 'Runtime', 'Runtime.meta', 'Plugins', 'Plugins.meta',
    'Shaders', 'Shaders.meta', 'Native~', 'package.json')
$changed = @(& git --no-optional-locks -C $Root diff --no-ext-diff --no-textconv --name-only $baselineHead -- @productionPaths)
if ($LASTEXITCODE -ne 0 -or $changed.Count -ne 0) { throw "Production files differ from the immutable baseline: $($changed -join ', ')" }
$untracked = @(& git --no-optional-locks -C $Root ls-files --others -- @productionPaths)
if ($LASTEXITCODE -ne 0 -or $untracked.Count -ne 0) { throw "Untracked production files would change the experiment: $($untracked -join ', ')" }
$sourceEntries = @('Editor', 'Editor.meta', 'Tests', 'Tests.meta', 'Runtime', 'Runtime.meta',
    'Plugins', 'Plugins.meta', 'Shaders', 'Shaders.meta', 'Native~', 'Tools~', 'package.json')
# Include ignored files: the isolated runner copies complete directories, so an
# ignored C# file or plugin can change execution without changing the recorded SHA.
$dirty = @(& git --no-optional-locks -C $Root status --porcelain=v1 --untracked-files=all --ignored -- @sourceEntries)
if ($LASTEXITCODE -ne 0 -or $dirty.Count -ne 0) { throw "Source checkout must be clean for exact HEAD provenance: $($dirty -join ', ')" }
$runner = Join-Path $Root 'Tools~/run-editmode-tests.ps1'
if (!(Test-Path -LiteralPath $runner -PathType Leaf)) { throw 'The checkout lacks the existing isolated runner.' }
$UnityPath = (Resolve-Path -LiteralPath $UnityPath).ProviderPath
$version = Get-EditorVersion $UnityPath
if (!$InventoryOnly) {
    $Python = (Get-Command -Name $Python -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    foreach ($name in @('synthetic_reference.py', 'metric_experiment.py')) {
        if (!(Test-Path -LiteralPath (Join-Path $Root "Tools~/FurnitureCorpus/$name") -PathType Leaf)) {
            throw "The checkout lacks experiment analyzer $name; apply the experiment patch first."
        }
    }
}
$corpusBefore = @(Get-Snapshot $Corpus @('.') -CorpusFiles)
$fbx = @($corpusBefore | Where-Object { [IO.Path]::GetExtension($_.path) -eq '.fbx' })
if ($fbx.Count -eq 0) { throw 'No FBX models found in Corpus.' }
$modelHashes = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($model in $fbx) {
    $modelHashes.Add($model.path, $model.sha256)
    if ($model.bytes -le 0) { throw "Empty FBX: $($model.path)" }
    $stream = [IO.File]::OpenRead((Join-Path $Corpus $model.path))
    try {
        $prefix = [byte[]]::new(128)
        $count = $stream.Read($prefix, 0, $prefix.Length)
        if ([Text.Encoding]::UTF8.GetString($prefix, 0, $count).StartsWith('version https://git-lfs.github.com/spec/v1')) {
            throw "FBX is a Git LFS pointer, not model bytes: $($model.path)"
        }
    }
    finally { $stream.Dispose() }
}
$sourceBefore = @(Get-Snapshot $Root $sourceEntries)
$externalTemplate = [bool]$TemplateProject
$templateBefore = if ($externalTemplate) { @(Get-Snapshot $TemplateProject @('Assets', 'Packages', 'ProjectSettings')) } else { @() }
$manifestBefore = if ($Manifest) { (Get-FileHash -LiteralPath $Manifest -Algorithm SHA256).Hash } else { $null }
$environmentNames = @('MESHLAB_FURNITURE_CORPUS', 'MESHLAB_SYNTHETIC_REFERENCE_OUTPUT',
    'MESHLAB_SYNTHETIC_REFERENCE_FACES', 'MESHLAB_SYNTHETIC_REFERENCE_STRESS',
    'MESHLAB_METRIC_EXPERIMENT', 'MESHLAB_METRIC_MANIFEST', 'MESHLAB_METRIC_INVENTORY_OUTPUT',
    'MESHLAB_METRIC_PACKAGE_HEAD', 'PYTHONDONTWRITEBYTECODE')
$environmentBefore = @{}
foreach ($name in $environmentNames) { $environmentBefore[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$validation = [ordered]@{
    schema = 1; status = 'running'; mode = $(if ($InventoryOnly) { 'inventory' } else { 'measurement' })
    packageHead = $head; baselineHead = $baselineHead; expectedHead = $ExpectedHead; editor = $version
    startedUtc = [DateTime]::UtcNow.ToString('o'); finishedUtc = $null
    unityTestRunAttempted = $false; unityRun = $false; requiredTestPassed = $false
    inventoryComplete = $false; experimentComplete = $false; detectorCertified = $false
    corpusFiles = $fbx.Count; measuredRows = 0; coverage = $null
    unchanged = $null; error = $null
}
New-Item -ItemType Directory -Path $Output | Out-Null
Write-JsonFile (Join-Path $Output 'corpus-before.json') $corpusBefore
Write-JsonFile (Join-Path $Output 'source-before.json') $sourceBefore
if ($externalTemplate) { Write-JsonFile (Join-Path $Output 'template-before.json') $templateBefore }
Write-JsonFile (Join-Path $Output 'validation.json') $validation
$failure = $null
try {
    if (!$externalTemplate) {
        $TemplateProject = Join-Path $Output 'template'
        New-TestTemplate $TemplateProject
    }
    $templateVersion = Get-Content -LiteralPath (Join-Path $TemplateProject 'ProjectSettings/ProjectVersion.txt') -Raw
    if ($templateVersion -notmatch '(?m)^m_EditorVersion: 6000\.2\.6f2\s*$') {
        throw 'TemplateProject must target Unity 6000.2.6f2.'
    }
    $copiedManifest = $null
    if ($Manifest) {
        $copiedManifest = Join-Path $Output 'input-manifest.json'
        Copy-Item -LiteralPath $Manifest -Destination $copiedManifest
    }
    $capture = Join-Path $Output 'corpus.jsonl'
    $reviewManifest = Join-Path $Output 'review-manifest.json'
    $values = @{
        MESHLAB_FURNITURE_CORPUS = $Corpus
        MESHLAB_SYNTHETIC_REFERENCE_OUTPUT = $(if ($InventoryOnly) { $null } else { $capture })
        MESHLAB_SYNTHETIC_REFERENCE_FACES = '1'
        MESHLAB_SYNTHETIC_REFERENCE_STRESS = '1'
        MESHLAB_METRIC_EXPERIMENT = '1'
        MESHLAB_METRIC_MANIFEST = $copiedManifest
        MESHLAB_METRIC_INVENTORY_OUTPUT = $(if ($InventoryOnly) { $reviewManifest } else { $null })
        MESHLAB_METRIC_PACKAGE_HEAD = $head
        PYTHONDONTWRITEBYTECODE = '1'
    }
    foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, $values[$name], 'Process') }
    $requiredTest = if ($InventoryOnly) {
        'SashaRX.UnityMeshLab.Tests.FurnitureMetricExperimentCorpusTests.InventoryPrivateFurnitureCorpus'
    } else {
        'SashaRX.UnityMeshLab.Tests.SyntheticLodReferenceCorpusTests.MeasureChecksOnPrivateFurnitureCorpus'
    }
    $testFilter = $requiredTest + ';SashaRX.UnityMeshLab.Tests.FurnitureMetricExperimentTests'
    $validation.unityTestRunAttempted = $true
    & $runner -Root $Root -TemplateProject $TemplateProject -UnityPath $UnityPath `
        -Output (Join-Path $Output 'tests') -TestFilter $testFilter -TimeoutSeconds $TimeoutSeconds -WorkRoot $WorkRoot |
        Tee-Object -FilePath (Join-Path $Output 'runner.log')
    $validation.unityRun = $true
    Assert-RequiredTestPassed (Join-Path $Output 'tests/tests.xml') $requiredTest
    $validation.requiredTestPassed = $true
    if ($InventoryOnly) {
        $inventory = Get-Content -LiteralPath $reviewManifest -Raw | ConvertFrom-Json -AsHashtable
        if ($inventory.schema -ne 1 -or $inventory.unityVersion -ne $requiredVersion -or
                $inventory.packageHead -ne $head -or $inventory.baselineHead -ne $baselineHead -or
                $inventory.importProfile -ne 'readable-no-weld-no-generated-uv2' -or
                @($inventory.models).Count -ne $fbx.Count) {
            throw 'Inventory manifest has incomplete model accounting or invalid provenance.'
        }
        foreach ($model in $fbx) {
            $match = @($inventory.models | Where-Object { $_.model -ceq $model.path -and $_.modelHash -eq $model.sha256 })
            if ($match.Count -ne 1) { throw "Inventory hash mismatch or duplicate model: $($model.path)" }
            foreach ($pair in @($match[0].manualPairs)) {
                if ($pair.reviewed) { throw 'An inventory must not automatically approve manual-LOD truth.' }
            }
        }
        $validation.inventoryComplete = $true
        $validation.status = 'inventory-complete'
    }
    else {
        $validation.measuredRows = Assert-MeasurementCapture $capture $modelHashes $head
        foreach ($entry in @(@('synthetic_reference.py', 'synthetic-report'), @('metric_experiment.py', 'metric-report'))) {
            & $Python -B (Join-Path $Root ('Tools~/FurnitureCorpus/' + $entry[0])) $capture --out (Join-Path $Output $entry[1]) 2>&1 |
                Tee-Object -FilePath (Join-Path $Output ($entry[0] + '.log'))
            if ($LASTEXITCODE -ne 0) { throw "Analyzer $($entry[0]) failed with exit code $LASTEXITCODE." }
        }
        $legacy = Get-Content -LiteralPath (Join-Path $Output 'synthetic-report/synthetic_reference.json') -Raw | ConvertFrom-Json -AsHashtable
        $metrics = Get-Content -LiteralPath (Join-Path $Output 'metric-report/metric_experiment.json') -Raw | ConvertFrom-Json -AsHashtable
        if (!$legacy.complete -or !$metrics.captureComplete) { throw 'An analyzer did not confirm a complete capture.' }
        if (!$metrics.provenanceComplete -or @($metrics.sourceHeadValues).Count -ne 1 -or $metrics.sourceHeadValues[0] -ne $head -or
                @($metrics.unityVersions).Count -ne 1 -or $metrics.unityVersions[0] -ne $requiredVersion) {
            throw 'Metric report did not confirm complete, pinned source/Unity provenance.'
        }
        $validation.coverage = $metrics.coverage
        $validation.experimentComplete = $true
        $validation.status = 'measurement-complete'
    }
}
catch { $failure = $_; $validation.error = $_.Exception.Message; $validation.status = 'failed' }
finally {
    foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, $environmentBefore[$name], 'Process') }
    if ($validation.unityTestRunAttempted -and ((Test-Path -LiteralPath (Join-Path $Output 'tests/unity.log')) -or
            (Test-Path -LiteralPath (Join-Path $Output 'tests/tests.xml')))) { $validation.unityRun = $true }
    try {
        $corpusAfter = @(Get-Snapshot $Corpus @('.') -CorpusFiles)
        $sourceAfter = @(Get-Snapshot $Root $sourceEntries)
        $templateAfter = if ($externalTemplate) { @(Get-Snapshot $TemplateProject @('Assets', 'Packages', 'ProjectSettings')) } else { @() }
        $manifestAfter = if ($Manifest) { (Get-FileHash -LiteralPath $Manifest -Algorithm SHA256).Hash } else { $null }
        Write-JsonFile (Join-Path $Output 'corpus-after.json') $corpusAfter
        Write-JsonFile (Join-Path $Output 'source-after.json') $sourceAfter
        if ($externalTemplate) { Write-JsonFile (Join-Path $Output 'template-after.json') $templateAfter }
        $validation.unchanged = [ordered]@{
            corpus = (ConvertTo-Json -InputObject $corpusBefore -Depth 5 -Compress) -ceq (ConvertTo-Json -InputObject $corpusAfter -Depth 5 -Compress)
            source = (ConvertTo-Json -InputObject $sourceBefore -Depth 5 -Compress) -ceq (ConvertTo-Json -InputObject $sourceAfter -Depth 5 -Compress)
            template = (ConvertTo-Json -InputObject $templateBefore -Depth 5 -Compress) -ceq (ConvertTo-Json -InputObject $templateAfter -Depth 5 -Compress)
            manifest = $manifestBefore -ceq $manifestAfter
        }
        if ($validation.unchanged.Values -contains $false) {
            throw 'Protected inputs changed during the experiment; inspect before/after SHA256 inventories.'
        }
    }
    catch {
        # -join, not Join-String: the script asks for PowerShell 7.0 and Join-String came in 7.1.
        $validation.error = (@($validation.error, $_.Exception.Message) | Where-Object { $_ }) -join '; '
        $validation.status = 'failed'
        if ($null -eq $failure) { $failure = $_ }
    }
    if ($null -ne $failure) { $validation.experimentComplete = $false; $validation.inventoryComplete = $false }
    $validation.finishedUtc = [DateTime]::UtcNow.ToString('o')
    Write-JsonFile (Join-Path $Output 'validation.json') $validation
}
if ($null -ne $failure) { throw $failure }
Write-Output "PR906 $($validation.status): $Output"
Write-Output 'This experiment does not certify a detector; inspect per-cohort counts and coverage before any conclusion.'
