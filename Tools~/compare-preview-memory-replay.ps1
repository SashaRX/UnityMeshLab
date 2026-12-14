#requires -Version 7.0
<#
.SYNOPSIS
Compare the recorded Unity preview replay arms without pooling phases or rounds.
.DESCRIPTION
Run after run-preview-memory-replay.ps1, including after a partial/failed run.
Writes comparison.json, comparison.csv and comparison.md in the experiment's
output directory. It never opens Unity or modifies a source project.

Exit codes: 0 = the recorded matched windows reproduced the baseline pause and
observed its absence in the candidate, with complete coverage and no regression;
2 = candidate still pauses, fails, or retains owned preview resources;
3 = incomplete evidence, a regression requiring review, or no baseline pause.
None of these codes proves the absence of pauses outside the recorded windows.

ProfilerRecorder values are latest-frame observations, not independent frames:
they are never summed. GC generation deltas are summed separately; Mono may
alias generations. Missing counters remain null/blank, never zero.
.EXAMPLE
pwsh -NoProfile -File .\Tools~\compare-preview-memory-replay.ps1 -Output D:\Temp\UnityMeshLab-PR904
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Output,
    [string]$ExpectedCandidateSha = '851cadcfba6284f55a86fc8296b8806e5766c2eb',
    [string]$ExpectedMachine = 'DESKTOP-SASHA',
    [ValidateRange(100,60000)][double]$FailureThresholdMs = 3000,
    [ValidateRange(0,1000)][double]$RegressionPercent = 10,
    [ValidateRange(0,10000)][double]$RegressionFloorMs = 5,
    [ValidateRange(100,100000)][int]$MinimumPostSamples = 100
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$Output = (Resolve-Path -LiteralPath $Output).ProviderPath
$baselineSha = '312c3a03fd6acd83428cd7df1f8e683494312d2c'
$issues = [Collections.Generic.List[object]]::new()
$phaseRows = [Collections.Generic.List[object]]::new()
$lifecycleRows = [Collections.Generic.List[object]]::new()
$actionRows = [Collections.Generic.List[object]]::new()
$boundaryRows = [Collections.Generic.List[object]]::new()
$runsByKey = @{}
$experiment = $null
$candidateStalls = 0
$baselineStalls = 0
$candidateFailures = 0
$pairedReproductions = 0
$postPhases = @('PostBuild','PostRebuild','PostCancel','PostClose')
$phases = @('Open','Build','PostBuild','SnapshotBuilt','Refresh','Rebuild','PostRebuild','SnapshotRebuilt','StartCancel','CancelBuild','CancelDrain','PostCancel','StartClose','CloseBuild','CloseDrain','PostClose','SnapshotClosed')
$snapshotTails = @{ SnapshotBuilt='PostBuildTail'; SnapshotRebuilt='PostRebuildTail'; SnapshotClosed='PostCloseTail' }
$pauseMetrics = @('editorUpdateGapMs','editorUpdateCallbackSpanMs','layoutSubmissionMs','repaintSubmissionMs')

# A streaming parser keeps large traces out of PowerShell's per-row object heap.
# The producer deliberately writes simple, unquoted, numeric CSV cells.
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
namespace MeshLabReplayAnalysis
{
    public sealed class Stat
    {
        public int count;
        public double? p95, p99, max, first, last, sum;
        public int? atLeast100Ms, atLeast1000Ms, atLeast3000Ms, atLeast5000Ms, atLeastFailureThreshold;
    }
    internal sealed class Accumulator
    {
        readonly List<double> values = new List<double>();
        readonly bool milliseconds, additive;
        readonly double threshold;
        double first, last, sum;
        public Accumulator(string name, double failureThreshold)
        {
            milliseconds = name.EndsWith("Ms", StringComparison.Ordinal);
            additive = name == "gc0Delta" || name == "gc1Delta" || name == "gc2Delta";
            threshold = failureThreshold;
        }
        public void Add(double value)
        {
            if (values.Count == 0) first = value;
            last = value;
            if (additive) sum += value;
            values.Add(value);
        }
        public Stat Finish()
        {
            var result = new Stat { count = values.Count };
            if (values.Count == 0) return result;
            values.Sort();
            result.first = first; result.last = last; result.max = values[values.Count - 1];
            result.p95 = values[Math.Max(0, (int)Math.Ceiling(values.Count * .95) - 1)];
            result.p99 = values[Math.Max(0, (int)Math.Ceiling(values.Count * .99) - 1)];
            if (additive) result.sum = sum;
            if (milliseconds)
            {
                int a = 0, b = 0, c = 0, d = 0, e = 0;
                foreach (double v in values)
                {
                    if (v >= 100) a++; if (v >= 1000) b++;
                    if (v >= 3000) c++; if (v >= 5000) d++;
                    if (v >= threshold) e++;
                }
                result.atLeast100Ms = a; result.atLeast1000Ms = b;
                result.atLeast3000Ms = c; result.atLeast5000Ms = d; result.atLeastFailureThreshold = e;
            }
            return result;
        }
    }
    public sealed class BoundaryGap
    {
        public string phase;
        public long update;
        public double seconds, gapMs;
    }
    public sealed class Phase
    {
        public string name;
        public int rows, excludedRows, unstableCallbackRows;
        public double firstSeconds, lastSeconds, firstGapMs;
        public Dictionary<string, Stat> metrics = new Dictionary<string, Stat>(StringComparer.Ordinal);
        internal Dictionary<string, Accumulator> accumulating = new Dictionary<string, Accumulator>(StringComparer.Ordinal);
    }
    public sealed class Trace
    {
        public int rows;
        public Dictionary<string, Phase> phases = new Dictionary<string, Phase>(StringComparer.Ordinal);
        public List<BoundaryGap> excludedLargeGaps = new List<BoundaryGap>();
    }
    public static class Csv
    {
        static readonly HashSet<string> Phases = new HashSet<string>(new [] {
            "Setup", "Settle", "Open", "Build", "PostBuild", "SnapshotBuilt", "Refresh", "Rebuild", "PostRebuild", "SnapshotRebuilt",
            "StartCancel", "CancelBuild", "CancelDrain", "PostCancel", "StartClose", "CloseBuild", "CloseDrain", "PostClose", "SnapshotClosed", "Teardown", "FinishCase" }, StringComparer.Ordinal);
        static readonly HashSet<string> Timings = new HashSet<string>(new [] {
            "editorUpdateGapMs", "editorUpdateCallbackSpanMs", "replayCallbackMs", "layoutSubmissionMs", "repaintSubmissionMs",
            "gcAllocatedLatestProfilerFrameBytes", "gcCollectLatestProfilerFrameNs", "incrementalGcLatestProfilerFrameNs", "mainThreadLatestProfilerFrameNs",
            "schedulerLastTickMs", "schedulerLastOvershootMs" }, StringComparer.Ordinal);
        static readonly string[] Metrics = {
            "editorUpdateGapMs", "editorUpdateCallbackSpanMs", "replayCallbackMs", "layoutSubmissionMs", "repaintSubmissionMs",
            "gc0Delta", "gc1Delta", "gc2Delta", "gcAllocatedLatestProfilerFrameBytes", "gcCollectLatestProfilerFrameNs",
            "incrementalGcLatestProfilerFrameNs", "mainThreadLatestProfilerFrameNs", "managedUsedBytes", "managedReservedBytes",
            "unityAllocatedBytes", "unityReservedBytes", "gfxUsedBytes", "processPrivateBytes", "drawItems", "previewWorks",
            "destroyQueue", "schedulerClients", "activeWorkers", "schedulerLastTickMs", "schedulerLastOvershootMs" };
        static double Number(string text, string field, int line)
        {
            double number;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) ||
                double.IsNaN(number) || double.IsInfinity(number) || number < 0)
                throw new InvalidDataException("Invalid " + field + " on CSV line " + line + ".");
            return number;
        }
        static long Integer(string text, string field, int line)
        {
            long number;
            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < 0)
                throw new InvalidDataException("Invalid " + field + " on CSV line " + line + ".");
            return number;
        }
        public static Trace Read(string path, double threshold)
        {
            var trace = new Trace();
            using (var reader = new StreamReader(path))
            {
                string header = reader.ReadLine();
                if (header == null) throw new InvalidDataException("Empty CSV: " + path);
                string[] names = header.Split(',');
                var columns = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < names.Length; i++)
                {
                    if (columns.ContainsKey(names[i])) throw new InvalidDataException("Duplicate CSV column " + names[i]);
                    columns.Add(names[i], i);
                }
                foreach (string required in new [] { "phase", "update", "seconds", "observerBoundary", "callbackOrderStable", "schedulerLastTickId" })
                    if (!columns.ContainsKey(required)) throw new InvalidDataException("Missing CSV column " + required);
                foreach (string metric in Metrics)
                    if (!columns.ContainsKey(metric)) throw new InvalidDataException("Missing CSV column " + metric);
                string line;
                long previousUpdate = -1, lastSchedulerTick = -1;
                double previousSeconds = -1, previousSpan = 0, previousReplay = 0;
                bool previousStable = false;
                while ((line = reader.ReadLine()) != null)
                {
                    int lineNumber = trace.rows + 2;
                    string[] cells = line.Split(',');
                    if (cells.Length != names.Length) throw new InvalidDataException("CSV column count mismatch on line " + lineNumber);
                    string phaseName = cells[columns["phase"]];
                    if (!Phases.Contains(phaseName)) throw new InvalidDataException("Unknown phase on line " + lineNumber);
                    long update = Integer(cells[columns["update"]], "update", lineNumber);
                    double seconds = Number(cells[columns["seconds"]], "seconds", lineNumber);
                    if (previousUpdate >= 0 && update != previousUpdate + 1)
                        throw new InvalidDataException("Missing or duplicate update on line " + lineNumber);
                    if (seconds < previousSeconds) throw new InvalidDataException("Time went backwards on line " + lineNumber);
                    previousUpdate = update;
                    string boundaryText = cells[columns["observerBoundary"]], orderText = cells[columns["callbackOrderStable"]];
                    if ((boundaryText != "0" && boundaryText != "1") || (orderText != "0" && orderText != "1"))
                        throw new InvalidDataException("Invalid observation flags on line " + lineNumber);
                    bool boundary = boundaryText == "1", stable = orderText == "1";
                    double gap = Number(cells[columns["editorUpdateGapMs"]], "editorUpdateGapMs", lineNumber);
                    double replay = Number(cells[columns["replayCallbackMs"]], "replayCallbackMs", lineNumber);
                    double span = stable ? Number(cells[columns["editorUpdateCallbackSpanMs"]], "editorUpdateCallbackSpanMs", lineNumber) : 0;
                    // The timestamp is sampled inside the replay callback; its
                    // offset from BeforeUpdate is bounded by callback span plus
                    // the full replay callback. Do not pretend it equals the gap.
                    if (previousSeconds >= 0 && stable && previousStable && phaseName != "FinishCase")
                    {
                        double difference = (seconds - previousSeconds) * 1000 - gap;
                        if (difference < -previousSpan - previousReplay - 5 || difference > span + replay + 5)
                            throw new InvalidDataException("Update gap is inconsistent with timestamps/callback bounds on line " + lineNumber);
                    }
                    previousSeconds = seconds; previousSpan = span; previousReplay = replay; previousStable = stable;
                    Phase phase;
                    if (!trace.phases.TryGetValue(phaseName, out phase))
                    {
                        phase = new Phase { name = phaseName, firstSeconds = seconds, firstGapMs = gap };
                        foreach (string metric in Metrics) phase.accumulating.Add(metric, new Accumulator(metric, threshold));
                        trace.phases.Add(phaseName, phase);
                    }
                    trace.rows++; phase.rows++; phase.lastSeconds = seconds;
                    if (boundary) phase.excludedRows++;
                    if (!stable) phase.unstableCallbackRows++;
                    if (boundary && gap >= threshold)
                        trace.excludedLargeGaps.Add(new BoundaryGap { phase = phaseName, update = update, seconds = seconds, gapMs = gap });
                    string scheduler = cells[columns["schedulerLastTickId"]];
                    bool freshTick = false;
                    if (scheduler.Length != 0)
                    {
                        long tick = Integer(scheduler, "schedulerLastTickId", lineNumber);
                        freshTick = tick != lastSchedulerTick;
                        lastSchedulerTick = tick;
                    }
                    foreach (string metric in Metrics)
                    {
                        string cell = cells[columns[metric]];
                        if (cell.Length == 0) continue;
                        double value = Number(cell, metric, lineNumber);
                        if (boundary && Timings.Contains(metric)) continue;
                        if (metric == "editorUpdateCallbackSpanMs" && !stable) continue;
                        if ((metric == "schedulerLastTickMs" || metric == "schedulerLastOvershootMs") && !freshTick) continue;
                        phase.accumulating[metric].Add(value);
                    }
                }
                if (trace.rows == 0) throw new InvalidDataException("CSV has no samples: " + path);
            }
            foreach (Phase phase in trace.phases.Values)
            {
                foreach (var pair in phase.accumulating) phase.metrics.Add(pair.Key, pair.Value.Finish());
                phase.accumulating.Clear();
            }
            return trace;
        }
    }
}
'@

function Get-Value($Object,[string]$Name,$Default=$null) {
    if ($null -eq $Object) { return $Default }
    if ($Object -is [Collections.IDictionary]) {
        $contains = if ($null -ne $Object.PSObject.Methods['ContainsKey']) { $Object.ContainsKey($Name) } else { $Object.Contains($Name) }
        if ($contains) { return $Object[$Name] }
        return $Default
    }
    $property = $Object.PSObject.Properties[$Name]
    if ($null -ne $property) { return $property.Value }
    return $Default
}
function Read-Json([string]$Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing result file: $Path" }
    return Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable
}
function Add-Issue([string]$Code,[string]$Message,[string]$Kind='incomplete') {
    $issues.Add([ordered]@{ code=$Code; kind=$Kind; message=$Message })
}
function Number-OrNull($Value) {
    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) { return $null }
    $number = 0.0
    $text = if ($Value -is [IFormattable]) { $Value.ToString($null,[Globalization.CultureInfo]::InvariantCulture) } else { [string]$Value }
    if (![double]::TryParse($text,[Globalization.NumberStyles]::Float,[Globalization.CultureInfo]::InvariantCulture,[ref]$number) -or
        [double]::IsNaN($number) -or [double]::IsInfinity($number) -or $number -lt 0) { return $null }
    return $number
}
function Stat-Value($Phase,[string]$Metric,[string]$Statistic='max') {
    $metrics = Get-Value $Phase 'metrics'
    $stat = Get-Value $metrics $Metric
    return Get-Value $stat $Statistic
}
function Change-Percent($Baseline,$Candidate) {
    if ($null -eq $Baseline -or $null -eq $Candidate -or $Baseline -eq 0) { return $null }
    return 100.0 * ($Candidate - $Baseline) / $Baseline
}
function Delta($Baseline,$Candidate) {
    if ($null -eq $Baseline -or $null -eq $Candidate) { return $null }
    return $Candidate - $Baseline
}
function Format-Number($Number) {
    if ($null -eq $Number) { return 'n/a' }
    return ([double]$Number).ToString('0.###',[Globalization.CultureInfo]::InvariantCulture)
}
function Check-True($Map,[string]$Name,[string]$Context,[string]$Variant) {
    $value = Get-Value $Map $Name
    if ($null -eq $value) { Add-Issue 'MISSING_INVARIANT' "$Context does not record $Name."; return }
    if ($value -isnot [bool] -or !$value) {
        $kind = if ($Variant -eq 'candidate') { 'candidate_failure' } else { 'incomplete' }
        Add-Issue 'INVARIANT_FAILED' "${Context}: $Name is not true." $kind
    }
}
function Check-Zero($Map,[string]$Name,[string]$Context,[string]$Variant) {
    $value = Number-OrNull (Get-Value $Map $Name)
    if ($null -eq $value) { Add-Issue 'MISSING_RESOURCE_COUNT' "$Context does not record $Name."; return }
    if ($value -ne 0) {
        $kind = if ($Variant -eq 'candidate') { 'candidate_failure' } else { 'incomplete' }
        Add-Issue 'OWNED_RESOURCE_RETAINED' "$Context retains $value $Name." $kind
    }
}
function Check-PackageManifest([string]$Name,[string]$Expected) {
    $manifest = Read-Json (Join-Path $Output "$Name-files.json")
    if ((Get-Value $manifest 'aggregateSha256') -cne $Expected) { throw "$Name package manifest fingerprint differs from experiment.json." }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $records = [Collections.Generic.List[string]]::new()
    foreach ($file in @(Get-Value $manifest 'files')) {
        $path = [string](Get-Value $file 'path'); $hash = [string](Get-Value $file 'sha256')
        if (!$path -or !$seen.Add($path) -or $hash -cnotmatch '^[0-9a-f]{64}$') { throw "Invalid $Name package manifest entry." }
        $records.Add("$path`t$hash")
    }
    if ($records.Count -eq 0) { throw "$Name package manifest has no files." }
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { $actual = [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes($records -join "`n"))).Replace('-','').ToLowerInvariant() }
    finally { $algorithm.Dispose() }
    if ($actual -cne $Expected) { throw "$Name package manifest aggregate hash does not match its file records." }
}
function Check-EditMode {
    if ((Get-Value $experiment 'runCandidateEditModeTests') -ne $true) { Add-Issue 'EDITMODE_NOT_RUN' 'RunEditModeTests was not enabled.'; return }
    $xmlPath = Join-Path $Output 'candidate-editmode/tests.xml'
    if (!(Test-Path -LiteralPath $xmlPath -PathType Leaf)) { Add-Issue 'EDITMODE_MISSING' 'candidate-editmode/tests.xml is missing.'; return }
    $xml = [xml]::new(); $xml.Load($xmlPath)
    $root = $xml.DocumentElement
    if ($root.LocalName -ne 'test-run' -or [int]$root.GetAttribute('passed') -le 0 -or
        $root.GetAttribute('result').StartsWith('Failed') -or
        @($xml.SelectNodes("//test-case[@result='Failed'] | //test-suite[@result='Failed' and not(@site='Child')]")).Count -gt 0) {
        Add-Issue 'EDITMODE_FAILED' 'Candidate EditMode XML records a failed/empty run.' 'candidate_failure'; return
    }
    foreach ($suite in @('PreviewSchedulingTests','PreviewEncodingBudgetTests','MeshViewport3DTests','FoliageNormalsPreviewTests','RemeshHierarchyTests','VertexColorBakingStepsTests','VertexChannelsTests','PreviewSpaceTests')) {
        $passed = @($xml.SelectNodes("//test-case[@result='Passed']") | Where-Object { $_.GetAttribute('fullname') -match "(?:^|\.)$([regex]::Escape($suite))\." })
        if ($passed.Count -eq 0) { Add-Issue 'EDITMODE_SUITE_MISSING' "No passed case in required suite $suite." }
    }
}
function Check-Coverage($Summary,[string]$Context) {
    $cases = @(Get-Value $Summary 'cases')
    foreach ($tool in @('Foliage','Remesh')) {
        foreach ($geometry in @('shared','unique')) {
            foreach ($readability in @('readable','unreadable')) {
                foreach ($count in @(8000,12000,20000)) {
                    $matching = @($cases | Where-Object {
                        (Get-Value $_ 'dataset' 'synthetic') -eq 'synthetic' -and (Get-Value $_ 'tool') -eq $tool -and
                        (Get-Value $_ 'geometry') -eq $geometry -and (Get-Value $_ 'readability' 'readable') -eq $readability -and
                        (Get-Value $_ 'renderers') -eq $count
                    })
                    if ($matching.Count -ne 1) { Add-Issue 'MATRIX_INCOMPLETE' "$Context requires exactly one $tool / $geometry / $readability / $count case." }
                }
            }
        }
        foreach ($readability in @('imported','unreadable')) {
            $matching = @($cases | Where-Object { (Get-Value $_ 'dataset') -eq 'BigBuildings' -and (Get-Value $_ 'tool') -eq $tool -and (Get-Value $_ 'readability') -eq $readability })
            if ($matching.Count -ne 1) { Add-Issue 'BIGBUILDINGS_INCOMPLETE' "$Context requires one BigBuildings / $tool / $readability case." }
        }
    }
    if ($cases.Count -ne 28) { Add-Issue 'MATRIX_CASE_COUNT' "$Context has $($cases.Count) cases; expected 28." }
    $sources = @(Get-Value $Summary 'bigBuildingsSources')
    if (@($sources | Where-Object { (Get-Value $_ 'included') -eq $true }).Count -eq 0) {
        Add-Issue 'BIGBUILDINGS_INVENTORY_MISSING' "$Context has no included BigBuildings source meshes."
    }
}
function Case-Snapshot($Case,[string]$Phase) {
    $matches = @((Get-Value $Case 'resources') | Where-Object { (Get-Value $_ 'phase') -eq $Phase })
    if ($matches.Count -ne 1) { return $null }
    return $matches[0]
}
function Test-Regression($Before,$After,[double]$Floor) {
    return $null -ne $Before -and $null -ne $After -and $After -gt [Math]::Max($Before * (1 + $RegressionPercent / 100.0), $Before + $Floor)
}

try {
    $experiment = Read-Json (Join-Path $Output 'experiment.json')
    if ((Get-Value $experiment 'baselineSha') -cne $baselineSha -or (Get-Value $experiment 'candidateSha') -cne $ExpectedCandidateSha) {
        throw 'Experiment source SHA mismatch; the results are not the requested baseline/candidate.'
    }
    if ((Get-Value $experiment 'machine') -ine $ExpectedMachine) { throw 'Experiment machine mismatch.' }
    if ((Get-Value $experiment 'candidateSnapshotVerified') -ne $true) { throw 'The launcher did not verify the candidate snapshot against its commit tree.' }
    $baselineFingerprint = [string](Get-Value $experiment 'baselineFingerprint')
    $candidateFingerprint = [string](Get-Value $experiment 'candidateFingerprint')
    if ($baselineFingerprint -cnotmatch '^[0-9a-f]{64}$' -or $candidateFingerprint -cnotmatch '^[0-9a-f]{64}$' -or $baselineFingerprint -ceq $candidateFingerprint) {
        throw 'Invalid or identical package fingerprints.'
    }
    Check-PackageManifest 'baseline' $baselineFingerprint
    Check-PackageManifest 'candidate' $candidateFingerprint
    $patch = Join-Path $Output 'candidate.patch'
    if (!(Test-Path -LiteralPath $patch -PathType Leaf) -or
        (Get-FileHash -LiteralPath $patch -Algorithm SHA256).Hash.ToLowerInvariant() -cne (Get-Value $experiment 'candidatePatchSha256')) {
        throw 'candidate.patch is missing or does not match its recorded SHA256.'
    }
    if ((Get-Value $experiment 'includeUnreadable') -ne $true) { Add-Issue 'UNREADABLE_NOT_REQUESTED' 'The unreadable-mesh matrix was not enabled.' }
    if (@(Get-Value $experiment 'bigBuildingsAssets').Count -eq 0) { Add-Issue 'BIGBUILDINGS_NOT_REQUESTED' 'No BigBuildings assets were supplied.' }
    $sourceManifestPath = Join-Path $Output 'bigbuildings-source-files.json'
    $sourceVerificationPath = Join-Path $Output 'bigbuildings-source-verification.json'
    try {
        $sourceFiles = @(Read-Json $sourceManifestPath)
        $verification = Read-Json $sourceVerificationPath
        if ((Get-Value $verification 'unchanged') -ne $true -or (Get-Value $verification 'status') -ne 'unchanged' -or
            (Get-Value $verification 'files') -ne $sourceFiles.Count -or $sourceFiles.Count -eq 0 -or
            (Get-FileHash -LiteralPath $sourceManifestPath -Algorithm SHA256).Hash.ToLowerInvariant() -cne (Get-Value $verification 'sourceManifestSha256')) {
            Add-Issue 'BIGBUILDINGS_SOURCE_VERIFICATION' 'BigBuildings source files lack complete unchanged-file evidence.'
        }
    }
    catch { Add-Issue 'BIGBUILDINGS_SOURCE_VERIFICATION' $_.Exception.Message }
    Check-EditMode
    $rounds = [int](Get-Value $experiment 'rounds' 0)
    if ($rounds -lt 2 -or $rounds % 2 -ne 0) { Add-Issue 'ORDER_NOT_COUNTERBALANCED' 'At least two, and an even number of, AB/BA rounds are required.' }
    $runs = @(Read-Json (Join-Path $Output 'runs.json'))
    if ($runs.Count -ne 2 * $rounds) { Add-Issue 'RUNS_INCOMPLETE' "Expected $($rounds * 2) runs, found $($runs.Count)." }
    $sequence = [Collections.Generic.List[string]]::new()
    for ($round = 1; $round -le $rounds; $round++) {
        $order = if ($round % 2 -eq 1) { @('baseline','candidate') } else { @('candidate','baseline') }
        foreach ($variant in $order) { $sequence.Add("$round/$variant") }
    }
    for ($i = 0; $i -lt $runs.Count; $i++) {
        $run = $runs[$i]
        $variant = [string](Get-Value $run 'variant'); $round = [int](Get-Value $run 'round' 0)
        $key = "$round/$variant"; $context = "round $round $variant"
        if ($i -ge $sequence.Count -or $key -cne $sequence[$i]) { Add-Issue 'RUN_ORDER' "Unexpected recorded run order at position $i ($key)." }
        if ($variant -notin @('baseline','candidate') -or $round -lt 1 -or $round -gt $rounds -or $runsByKey.ContainsKey($key)) {
            Add-Issue 'DUPLICATE_OR_INVALID_RUN' "Invalid or duplicate run $key."; continue
        }
        $sourceSha = if ($variant -eq 'baseline') { $baselineSha } else { $ExpectedCandidateSha }
        $fingerprint = if ($variant -eq 'baseline') { $baselineFingerprint } else { $candidateFingerprint }
        if ((Get-Value $run 'sourceSha') -cne $sourceSha -or (Get-Value $run 'sourceFingerprint') -cne $fingerprint) {
            Add-Issue 'RUN_IDENTITY' "$context source SHA/fingerprint mismatch."; continue
        }
        if ((Get-Value $run 'status') -ne 'completed' -or (Get-Value $run 'exitCode') -ne 0) {
            $kind = if ($variant -eq 'candidate') { 'candidate_failure' } else { 'incomplete' }
            Add-Issue 'RUN_FAILED' "$context did not complete successfully; inspect its unity.log." $kind
        }
        if (@(Get-Value $run 'otherUnityProcessIds').Count -gt 0) {
            Add-Issue 'OTHER_UNITY_PROCESSES' "$context had other Unity processes; shared CPU/GPU load requires review." 'review'
        }
        $runPath = Join-Path $Output "round-$round-$variant"
        try { $summary = Read-Json (Join-Path $runPath 'summary.json') }
        catch { Add-Issue 'SUMMARY_MISSING' "$context`: $($_.Exception.Message)"; continue }
        $configuration = Get-Value $summary 'configuration'
        if ((Get-Value $summary 'machine') -ine $ExpectedMachine -or (Get-Value $summary 'unityVersion') -cne '6000.2.6f2' -or
            (Get-Value $configuration 'variant') -cne $variant -or (Get-Value $configuration 'sourceSha') -cne $sourceSha -or
            (Get-Value $configuration 'sourceFingerprint') -cne $fingerprint) {
            Add-Issue 'SUMMARY_IDENTITY' "$context runtime identity or package fingerprint mismatch."; continue
        }
        if ((Get-Value $summary 'status') -ne 'completed' -or @(Get-Value $summary 'errors').Count -gt 0) {
            $kind = if ($variant -eq 'candidate') { 'candidate_failure' } else { 'incomplete' }
            Add-Issue 'SUMMARY_FAILED' "$context reports failure or Unity errors." $kind
        }
        if (!(Get-Value $summary 'graphicsDevice') -or (Get-Value $summary 'graphicsApi') -in @($null,'','Null')) {
            Add-Issue 'GRAPHICS_UNAVAILABLE' "$context has no recorded graphics device/API."
        }
        foreach ($field in @('postSeconds','gridSide','phaseTimeoutSeconds','includeUnreadable','bigBuildingsAssets')) {
            if ((ConvertTo-Json -InputObject (Get-Value $configuration $field) -Compress) -cne
                (ConvertTo-Json -InputObject (Get-Value $experiment $field) -Compress)) {
                Add-Issue 'RUN_CONFIGURATION_MISMATCH' "$context differs from experiment.json in $field."
            }
        }
        if ((ConvertTo-Json -InputObject @(Get-Value $configuration 'rendererCounts') -Compress) -cne
            (ConvertTo-Json -InputObject @(Get-Value $experiment 'counts') -Compress)) {
            Add-Issue 'RUN_CONFIGURATION_MISMATCH' "$context differs from experiment.json in rendererCounts."
        }
        Check-Coverage $summary $context
        $caseMap = @{}
        $runsByKey[$key] = @{ summary=$summary; cases=$caseMap; run=$run }
        foreach ($case in @(Get-Value $summary 'cases')) {
            $id = [string](Get-Value $case 'id'); $caseContext = "$context / $id"
            if (!$id -or $caseMap.ContainsKey($id)) { Add-Issue 'DUPLICATE_CASE' "$context has a duplicate/empty case ID."; continue }
            foreach ($name in @('cancelWasPending','closeWasPending','queuesDrained','sourceReferencesUnchanged','sourceReadabilityUnchanged','resourceAuditPassed')) {
                Check-True $case $name $caseContext $variant
            }
            foreach ($name in @('remainingPreviewMeshes','remainingPreviewMaterials','remainingPreviewRenderTextures')) { Check-Zero $case $name $caseContext $variant }
            $sourceCount = Number-OrNull (Get-Value $case 'sourceMeshes')
            $readable = Number-OrNull (Get-Value $case 'readableSourceMeshes')
            $unreadable = Number-OrNull (Get-Value $case 'unreadableSourceMeshes')
            $readability = Get-Value $case 'readability'
            if ($null -eq $sourceCount -or $sourceCount -le 0 -or $null -eq $readable -or $null -eq $unreadable -or
                $readable + $unreadable -ne $sourceCount -or
                ($readability -eq 'unreadable' -and ($readable -ne 0 -or $unreadable -ne $sourceCount)) -or
                ($readability -eq 'readable' -and ($unreadable -ne 0 -or $readable -ne $sourceCount))) {
                Add-Issue 'SOURCE_READABILITY_COVERAGE' "$caseContext source readability counts do not match the requested case."
            }
            $requiredSeconds = Number-OrNull (Get-Value $configuration 'postSeconds')
            if ($null -eq $requiredSeconds -or $requiredSeconds -lt 10) { Add-Issue 'POST_DURATION_CONFIG' "$caseContext has an invalid observation duration." }
            foreach ($name in @('postBuildSeconds','postRebuildSeconds','postCancelSeconds','postCloseSeconds')) {
                $actual = Number-OrNull (Get-Value $case $name)
                if ($null -eq $actual -or $null -eq $requiredSeconds -or $actual -lt $requiredSeconds) { Add-Issue 'POST_DURATION_SHORT' "$caseContext has insufficient $name." }
            }
            $csvName = [string](Get-Value $case 'csv')
            if (!$csvName -or [IO.Path]::GetFileName($csvName) -cne $csvName -or $csvName.Contains('\') -or $csvName.Contains('/')) {
                Add-Issue 'CSV_PATH' "$caseContext has an invalid CSV filename."; continue
            }
            try {
                $trace = [MeshLabReplayAnalysis.Csv]::Read((Join-Path $runPath $csvName), $FailureThresholdMs)
                if ($trace.rows -ne (Get-Value $case 'samples')) { throw 'Summary/CSV sample count mismatch.' }
            }
            catch { Add-Issue 'CSV_INVALID' "$caseContext`: $($_.Exception.Message)"; continue }
            $requiredPhases = @('Open','Build','PostBuild','SnapshotBuilt','Refresh','Rebuild','PostRebuild','SnapshotRebuilt','StartCancel','CancelDrain','PostCancel','StartClose','CloseDrain','PostClose','SnapshotClosed')
            if ((Get-Value $case 'lifecycleTiming') -ne 'queued_before_next_scheduled_update') { $requiredPhases += @('CancelBuild','CloseBuild') }
            foreach ($requiredPhase in $requiredPhases) {
                if (!$trace.phases.ContainsKey($requiredPhase)) { Add-Issue 'REQUIRED_PHASE_MISSING' "$caseContext has no $requiredPhase samples." }
            }
            foreach ($metric in @('managedUsedBytes','managedReservedBytes','unityAllocatedBytes','unityReservedBytes')) {
                if ((Stat-Value (Get-Value $trace.phases 'PostClose') $metric 'count') -le 0) { Add-Issue 'CORE_MEMORY_MISSING' "$caseContext has no post-close $metric observations." }
            }
            foreach ($phase in $postPhases) {
                $phaseMetric = Get-Value $trace.phases $phase
                $count = Stat-Value $phaseMetric 'editorUpdateGapMs' 'count'
                if ($null -eq $count -or $count -lt $MinimumPostSamples) { Add-Issue 'POST_SAMPLES_INSUFFICIENT' "$caseContext / $phase has $count usable gaps; p99 needs at least $MinimumPostSamples. Increase PostSeconds." }
                if ($null -ne $phaseMetric -and $null -ne $requiredSeconds -and
                    $phaseMetric.lastSeconds - $phaseMetric.firstSeconds + $phaseMetric.firstGapMs / 1000.0 + .1 -lt $requiredSeconds) {
                    Add-Issue 'POST_TIMESTAMPS_SHORT' "$caseContext / $phase timestamps do not cover the requested observation duration."
                }
            }
            foreach ($gap in $trace.excludedLargeGaps) {
                $boundaryRows.Add([ordered]@{ round=$round; variant=$variant; caseId=$id; phase=$gap.phase; update=$gap.update; seconds=$gap.seconds; gapMs=$gap.gapMs })
                if ($variant -eq 'candidate' -and $gap.phase -in $phases) {
                    Add-Issue 'EXCLUDED_LONG_INTERVAL' "$caseContext / $($gap.phase) has a $($gap.gapMs) ms interval overlapping instrumentation; inspect the trace before confirming pause removal." 'review'
                }
            }
            $armPauses = 0
            foreach ($phase in $phases) {
                foreach ($metric in $pauseMetrics) { $armPauses += [int](Stat-Value (Get-Value $trace.phases $phase) $metric 'atLeastFailureThreshold') }
            }
            foreach ($metric in @('requestMs','refreshRequestMs','startCancelRequestMs','startCloseRequestMs','cancelCallMs','closeCallMs')) {
                $value = Number-OrNull (Get-Value $case $metric)
                if ($null -ne $value -and $value -ge $FailureThresholdMs) { $armPauses++ }
            }
            if ($variant -eq 'baseline') { $baselineStalls += $armPauses } else { $candidateStalls += $armPauses }
            $caseMap[$id] = @{ raw=$case; trace=$trace }
        }
    }

    for ($round = 1; $round -le $rounds; $round++) {
        if (!$runsByKey.ContainsKey("$round/baseline") -or !$runsByKey.ContainsKey("$round/candidate")) { Add-Issue 'PAIR_MISSING' "Round $round lacks one arm."; continue }
        $beforeRun = $runsByKey["$round/baseline"]; $afterRun = $runsByKey["$round/candidate"]
        foreach ($field in @('graphicsDevice','graphicsApi','operatingSystem')) {
            if ((Get-Value $beforeRun.summary $field) -cne (Get-Value $afterRun.summary $field)) { Add-Issue 'ENVIRONMENT_MISMATCH' "Round $round differs in $field." }
        }
        $beforeInventory = ConvertTo-Json -InputObject @(Get-Value $beforeRun.summary 'bigBuildingsSources') -Depth 16 -Compress
        $afterInventory = ConvertTo-Json -InputObject @(Get-Value $afterRun.summary 'bigBuildingsSources') -Depth 16 -Compress
        if ($beforeInventory -cne $afterInventory) { Add-Issue 'BIGBUILDINGS_IMPORT_MISMATCH' "Round $round imported different BigBuildings mesh inventories." }
        if ($round -gt 1 -and $runsByKey.ContainsKey('1/baseline')) {
            $firstInventory = ConvertTo-Json -InputObject @(Get-Value $runsByKey['1/baseline'].summary 'bigBuildingsSources') -Depth 16 -Compress
            if ($beforeInventory -cne $firstInventory) { Add-Issue 'BIGBUILDINGS_IMPORT_CHANGED' "BigBuildings import inventory changed between rounds 1 and $round." }
        }
        $ids = @(@($beforeRun.cases.Keys) + @($afterRun.cases.Keys) | Sort-Object -Unique)
        foreach ($id in $ids) {
            if (!$beforeRun.cases.ContainsKey($id) -or !$afterRun.cases.ContainsKey($id)) { Add-Issue 'CASE_PAIR_MISSING' "Round $round / $id lacks one valid arm."; continue }
            $before = $beforeRun.cases[$id]; $after = $afterRun.cases[$id]
            foreach ($field in @('tool','geometry','dataset','readability','lifecycleTiming','renderers','sourceMeshes','readableSourceMeshes','unreadableSourceMeshes','totalSourceVertices','totalSourceTriangleIndices')) {
                if ((Get-Value $before.raw $field) -cne (Get-Value $after.raw $field)) { Add-Issue 'CASE_WORKLOAD_MISMATCH' "Round $round / $id differs in $field." }
            }
            foreach ($phase in $phases) {
                $a = Get-Value $before.trace.phases $phase; $b = Get-Value $after.trace.phases $phase
                if ($null -eq $a -and $null -eq $b) { continue }
                if ($null -eq $a -or $null -eq $b) { Add-Issue 'PHASE_PAIR_MISSING' "Round $round / $id / $phase lacks one arm." }
                $row = [ordered]@{ round=$round; caseId=$id; tool=(Get-Value $before.raw 'tool'); dataset=(Get-Value $before.raw 'dataset');
                    geometry=(Get-Value $before.raw 'geometry'); readability=(Get-Value $before.raw 'readability'); renderers=(Get-Value $before.raw 'renderers');
                    phase=$(if ($snapshotTails.ContainsKey($phase)) { $snapshotTails[$phase] } else { $phase }); rawPhase=$phase;
                    baselineSamples=(Stat-Value $a 'editorUpdateGapMs' 'count'); candidateSamples=(Stat-Value $b 'editorUpdateGapMs' 'count');
                    baselineExcludedRows=(Get-Value $a 'excludedRows'); candidateExcludedRows=(Get-Value $b 'excludedRows');
                    baselineObservedSeconds=$(if ($null -ne $a) { $a.lastSeconds - $a.firstSeconds } else { $null });
                    candidateObservedSeconds=$(if ($null -ne $b) { $b.lastSeconds - $b.firstSeconds } else { $null }) }
                foreach ($statistic in @('p95','p99','max','atLeast100Ms','atLeast1000Ms','atLeast3000Ms','atLeast5000Ms','atLeastFailureThreshold')) {
                    $row["baselineGap_$statistic"] = Stat-Value $a 'editorUpdateGapMs' $statistic
                    $row["candidateGap_$statistic"] = Stat-Value $b 'editorUpdateGapMs' $statistic
                }
                foreach ($statistic in @('p95','p99','max')) {
                    $row["gap_${statistic}ChangePercent"] = Change-Percent $row["baselineGap_$statistic"] $row["candidateGap_$statistic"]
                    $row["gap_${statistic}DeltaMs"] = Delta $row["baselineGap_$statistic"] $row["candidateGap_$statistic"]
                    $minimum = if ($statistic -eq 'p99') { 100 } elseif ($statistic -eq 'p95') { 20 } else { 1 }
                    if ($row.baselineSamples -ge $minimum -and $row.candidateSamples -ge $minimum -and
                        (Test-Regression $row["baselineGap_$statistic"] $row["candidateGap_$statistic"] $RegressionFloorMs)) {
                        Add-Issue 'LATENCY_REGRESSION' "Round $round / $id / $phase $statistic gap: $($row["baselineGap_$statistic"]) -> $($row["candidateGap_$statistic"]) ms." 'review'
                    }
                }
                foreach ($metric in @('editorUpdateCallbackSpanMs','layoutSubmissionMs','repaintSubmissionMs','replayCallbackMs','schedulerLastTickMs','schedulerLastOvershootMs')) {
                    foreach ($statistic in @('p95','p99','max')) {
                        $row["baseline_${metric}_$statistic"] = Stat-Value $a $metric $statistic
                        $row["candidate_${metric}_$statistic"] = Stat-Value $b $metric $statistic
                    }
                }
                $row['baselineStableCallbackSamples'] = Stat-Value $a 'editorUpdateCallbackSpanMs' 'count'
                $row['candidateStableCallbackSamples'] = Stat-Value $b 'editorUpdateCallbackSpanMs' 'count'
                $row['baselineSchedulerTickSamples'] = Stat-Value $a 'schedulerLastTickMs' 'count'
                $row['candidateSchedulerTickSamples'] = Stat-Value $b 'schedulerLastTickMs' 'count'
                foreach ($metric in @('managedUsedBytes','managedReservedBytes','unityAllocatedBytes','unityReservedBytes','gfxUsedBytes','processPrivateBytes',
                    'gcAllocatedLatestProfilerFrameBytes','gcCollectLatestProfilerFrameNs','incrementalGcLatestProfilerFrameNs','mainThreadLatestProfilerFrameNs',
                    'previewWorks','destroyQueue','schedulerClients','activeWorkers')) {
                    $row["baseline_${metric}_max"] = Stat-Value $a $metric 'max'
                    $row["candidate_${metric}_max"] = Stat-Value $b $metric 'max'
                }
                foreach ($metric in @('gc0Delta','gc1Delta','gc2Delta')) {
                    $row["baseline_$metric"] = Stat-Value $a $metric 'sum'
                    $row["candidate_$metric"] = Stat-Value $b $metric 'sum'
                }
                foreach ($metric in $pauseMetrics) {
                    $aStalls = [int](Stat-Value $a $metric 'atLeastFailureThreshold'); $bStalls = [int](Stat-Value $b $metric 'atLeastFailureThreshold')
                    if ($aStalls -gt 0 -and $null -ne (Stat-Value $b $metric 'max') -and $bStalls -eq 0) { $pairedReproductions++ }
                }
                $phaseRows.Add([pscustomobject]$row)
            }
            foreach ($metric in @('requestMs','refreshRequestMs','startCancelRequestMs','startCloseRequestMs','cancelCallMs','closeCallMs','toolReadyMs','cachesReadyMs','rebuildReadyMs','cancelDrainMs','closeDrainMs')) {
                $a = Number-OrNull (Get-Value $before.raw $metric); $b = Number-OrNull (Get-Value $after.raw $metric)
                $synchronous = $metric -in @('requestMs','refreshRequestMs','startCancelRequestMs','startCloseRequestMs','cancelCallMs','closeCallMs')
                if ($null -eq $a -or $null -eq $b) { Add-Issue 'ACTION_METRIC_MISSING' "Round $round / $id has no $metric measurement." }
                if ($synchronous) {
                    if ($a -ge $FailureThresholdMs -and $null -ne $b -and $b -lt $FailureThresholdMs) { $pairedReproductions++ }
                    if (Test-Regression $a $b $RegressionFloorMs) { Add-Issue 'ACTION_REGRESSION' "Round $round / $id / $metric`: $a -> $b ms." 'review' }
                }
                $actionRows.Add([ordered]@{ round=$round; caseId=$id; metric=$metric; synchronous=$synchronous; baselineMs=$a; candidateMs=$b; deltaMs=(Delta $a $b); changePercent=(Change-Percent $a $b) })
            }
            $life = [ordered]@{ round=$round; caseId=$id }
            foreach ($arm in @('baseline','candidate')) {
                $caseData = if ($arm -eq 'baseline') { $before.raw } else { $after.raw }
                $start = Case-Snapshot $caseData 'before_open'; $closed = Case-Snapshot $caseData 'after_close_and_post_frames'
                if ($null -eq $start -or $null -eq $closed) { Add-Issue 'RESOURCE_SNAPSHOT_MISSING' "Round $round / $id / $arm lacks a before-open or post-close snapshot." }
                foreach ($field in @('managedUsed','managedReserved','unityAllocated','unityReserved','allMeshCount','allMeshRuntimeBytes','materialCount','renderTextureCount')) {
                    $a = Number-OrNull (Get-Value $start $field); $b = Number-OrNull (Get-Value $closed $field)
                    $life["${arm}_${field}BeforeOpen"] = $a
                    $life["${arm}_${field}AfterClose"] = $b
                    $life["${arm}_${field}CloseDelta"] = Delta $a $b
                    if ($field -ne 'allMeshRuntimeBytes' -and ($null -eq $a -or $null -eq $b)) { Add-Issue 'RESOURCE_MEMORY_MISSING' "Round $round / $id / $arm lacks required snapshot field $field." }
                }
                foreach ($field in @('remainingPreviewMeshes','remainingPreviewMaterials','remainingPreviewRenderTextures','resourceAuditPassed','queuesDrained',
                    'sourceReferencesUnchanged','sourceReadabilityUnchanged','cancelWasPending','cancelPaintWorkerPending','closeWasPending','cancellationTasksObserved')) {
                    $life["${arm}_$field"] = Get-Value $caseData $field
                }
            }
            foreach ($field in @('managedUsedAfterClose','unityAllocatedAfterClose')) {
                if (Test-Regression $life["baseline_$field"] $life["candidate_$field"] (64 * 1024 * 1024)) {
                    Add-Issue 'MEMORY_REGRESSION' "Round $round / $id / $field exceeds both $RegressionPercent percent and 64 MiB growth." 'review'
                }
            }
            $lifecycleRows.Add([pscustomobject]$life)
        }
    }
}
catch { Add-Issue 'EVIDENCE_INVALID' $_.Exception.Message }

$candidateFailures = @($issues | Where-Object { $_.kind -eq 'candidate_failure' }).Count
$incomplete = @($issues | Where-Object { $_.kind -eq 'incomplete' }).Count
$review = @($issues | Where-Object { $_.kind -eq 'review' }).Count
if ($candidateFailures -gt 0) { $verdict = 'CANDIDATE_FAILED'; $exitCode = 2 }
elseif ($candidateStalls -gt 0) { $verdict = 'PERSISTING'; $exitCode = 2 }
elseif ($incomplete -gt 0) { $verdict = 'NOT_CONFIRMED'; $exitCode = 3 }
elseif ($baselineStalls -eq 0) { $verdict = 'NOT_REPRODUCED'; $exitCode = 3 }
elseif ($review -gt 0 -or $pairedReproductions -eq 0) { $verdict = 'REVIEW_REQUIRED'; $exitCode = 3 }
else { $verdict = 'OBSERVED_RESOLVED'; $exitCode = 0 }

$notes = @(
    'The verdict concerns the recorded, matched windows only. It cannot establish absence of all Unity editor or operating-system pauses.',
    'Original grids plus unreadable grids and a controlled mesh stand made from BigBuildings model assets are required. This is not a full game-scene or skinned-animation replay.',
    'Quantiles use nearest rank: sorted[ceil(p*N)-1]. Phases and counterbalanced rounds are never pooled. Post-operation p99 requires at least 100 usable observations.',
    'Observer-boundary rows are excluded from timing distributions; their long intervals are listed separately. PostBuildTail/PostRebuildTail/PostCloseTail retain the non-boundary gap and production callbacks sampled immediately before a resource scan. The scan itself is replayCallbackMs instrumentation, not product latency. Setup, settling and teardown are not product-latency samples.',
    'Update gaps include editor drawing, engine waits and OS scheduling. Callback spans use only stable callback order. Layout/Repaint fields are CPU submission times, not GPU or presented-frame times.',
    'Only synchronous request/refresh/cancel/close call durations are pause evidence. Asynchronous readiness/drain durations are throughput and lifecycle observations, not blocked-main-thread durations.',
    'Profiler fields are latest completed-frame observations and may repeat across updates. They are never summed. Scheduler timings are counted once per changed scheduler tick ID.',
    'GC collection deltas are summed independently per generation, including boundary observations within each phase; never add generations together because Mono may alias them.',
    'Memory fields overlap and are not added/subtracted to infer exact native memory. No forced GC or UnloadUnusedAssets is used. Post-close heap growth alone is not proof of a leak.',
    'Owned preview meshes/materials/render textures and queues must drain. Total material/render-texture count deltas also include shared engine caches and are informational.',
    'A percentile regression means candidate exceeds both the relative threshold and the absolute floor; memory review uses both the relative threshold and 64 MiB. This requests review, not a statistical significance claim.',
    'Missing or unverified counters remain null in JSON and blank in CSV. n/a does not mean zero.'
)
$report = [ordered]@{
    schemaVersion=1; generatedUtc=[DateTime]::UtcNow.ToString('o'); verdict=$verdict; exitCode=$exitCode
    expectedBaselineSha=$baselineSha; expectedCandidateSha=$ExpectedCandidateSha; expectedMachine=$ExpectedMachine
    failureThresholdMs=$FailureThresholdMs; regressionPercent=$RegressionPercent; regressionFloorMs=$RegressionFloorMs; minimumPostSamples=$MinimumPostSamples
    baselinePauseObservations=$baselineStalls; candidatePauseObservations=$candidateStalls; matchedWindowsWithObservedResolution=$pairedReproductions
    pauseObservationNote='Update gaps, stable production callback spans, GUI submissions and synchronous calls can describe the same pause; these counts are evidence observations, not unique incidents.'
    issueCount=$issues.Count; issues=@($issues.ToArray()); metricNotes=$notes; experiment=$experiment
    phaseComparisons=@($phaseRows.ToArray()); operationComparisons=@($actionRows.ToArray()); lifecycleComparisons=@($lifecycleRows.ToArray()); excludedBoundaryIntervals=@($boundaryRows.ToArray())
}
$report | ConvertTo-Json -Depth 24 | Set-Content -LiteralPath (Join-Path $Output 'comparison.json') -Encoding utf8NoBOM
if ($phaseRows.Count -gt 0) { $phaseRows.ToArray() | Export-Csv -LiteralPath (Join-Path $Output 'comparison.csv') -NoTypeInformation -Encoding utf8NoBOM }
else { Set-Content -LiteralPath (Join-Path $Output 'comparison.csv') -Value 'round,caseId,phase,baselineSamples,candidateSamples' -Encoding utf8NoBOM }

$md = [Collections.Generic.List[string]]::new()
$md.Add('# UnityMeshLab PR #904 A/B replay comparison')
$md.Add(''); $md.Add("**Verdict: $verdict** — exit $exitCode.")
$md.Add(''); $md.Add("Baseline: ``$baselineSha``. Candidate: ``$ExpectedCandidateSha``. Required host: $ExpectedMachine, Unity 6000.2.6f2.")
$md.Add(''); $md.Add("At least $(Format-Number $FailureThresholdMs) ms: $baselineStalls baseline and $candidateStalls candidate observations; $pairedReproductions matched windows with an observed baseline pause and no candidate pause. Gaps, stable callbacks, GUI submissions and synchronous calls can describe the same incident more than once.")
$md.Add(''); $md.Add('This result applies only to the recorded windows. Synthetic allocation savings alone are not evidence that Unity pauses disappeared.')
$md.Add(''); $md.Add('## Evidence checks')
$md.Add('')
if ($issues.Count -eq 0) { $md.Add('All required provenance, matrix, EditMode, observation-duration and ownership checks passed.') }
else { foreach ($issue in $issues) { $md.Add("- **$($issue.kind) / $($issue.code):** $($issue.message)") } }
$md.Add(''); $md.Add('## Latency by round, case and phase')
$md.Add(''); $md.Add('B = baseline; C = candidate. Times are milliseconds. Counts include only non-boundary update-gap observations. The complete CSV also includes stable callback spans, GUI submission, scheduler, per-phase memory peaks and separate GC-generation counts.')
$md.Add(''); $md.Add('| Round | Case | Phase | N B/C | p95 B/C | p99 B/C | max B/C | ≥3 s B/C |')
$md.Add('|---:|---|---|---:|---:|---:|---:|---:|')
foreach ($row in $phaseRows) {
    $md.Add("| $($row.round) | $($row.caseId) | $($row.phase) | $(Format-Number $row.baselineSamples) / $(Format-Number $row.candidateSamples) | $(Format-Number $row.baselineGap_p95) / $(Format-Number $row.candidateGap_p95) | $(Format-Number $row.baselineGap_p99) / $(Format-Number $row.candidateGap_p99) | $(Format-Number $row.baselineGap_max) / $(Format-Number $row.candidateGap_max) | $(Format-Number $row.baselineGap_atLeast3000Ms) / $(Format-Number $row.candidateGap_atLeast3000Ms) |")
}
$md.Add(''); $md.Add('## Synchronous calls and asynchronous completion')
$md.Add(''); $md.Add('Only rows labelled synchronous are evidence of a blocked main thread. Completion and drain durations can span many responsive updates.')
$md.Add(''); $md.Add('| Round | Case | Measurement | Synchronous | Baseline ms | Candidate ms | Change % |')
$md.Add('|---:|---|---|---|---:|---:|---:|')
foreach ($row in $actionRows) { $md.Add("| $($row.round) | $($row.caseId) | $($row.metric) | $($row.synchronous) | $(Format-Number $row.baselineMs) | $(Format-Number $row.candidateMs) | $(Format-Number $row.changePercent) |") }
$md.Add(''); $md.Add('## Memory after close and owned resources')
$md.Add(''); $md.Add('Memory deltas are after-close minus before-open, in MiB. Their signs are preserved; a heap delta is not itself a leak. Owned resource counts are mesh / material / render texture.')
$md.Add(''); $md.Add('| Round | Case | Managed Δ B/C MiB | Unity allocated Δ B/C MiB | Owned left B | Owned left C | Queues drained B/C |')
$md.Add('|---:|---|---:|---:|---|---|---|')
foreach ($row in $lifecycleRows) {
    $values = @{}
    foreach ($name in @('baseline_managedUsedCloseDelta','candidate_managedUsedCloseDelta','baseline_unityAllocatedCloseDelta','candidate_unityAllocatedCloseDelta')) {
        $values[$name] = if ($null -eq $row.$name) { $null } else { $row.$name / (1024 * 1024) }
    }
    $md.Add("| $($row.round) | $($row.caseId) | $(Format-Number $values.baseline_managedUsedCloseDelta) / $(Format-Number $values.candidate_managedUsedCloseDelta) | $(Format-Number $values.baseline_unityAllocatedCloseDelta) / $(Format-Number $values.candidate_unityAllocatedCloseDelta) | $($row.baseline_remainingPreviewMeshes) / $($row.baseline_remainingPreviewMaterials) / $($row.baseline_remainingPreviewRenderTextures) | $($row.candidate_remainingPreviewMeshes) / $($row.candidate_remainingPreviewMaterials) / $($row.candidate_remainingPreviewRenderTextures) | $($row.baseline_queuesDrained) / $($row.candidate_queuesDrained) |")
}
$md.Add(''); $md.Add('## Excluded observer-boundary intervals')
$md.Add(''); $md.Add('These intervals were excluded from timing quantiles because instrumentation/resource scans overlap them. They are retained here so a large excluded pause cannot be mistaken for proof of absence.')
$md.Add(''); $md.Add('| Round | Variant | Case | Phase | Update | Seconds | Gap ms |')
$md.Add('|---:|---|---|---|---:|---:|---:|')
foreach ($row in $boundaryRows) { $md.Add("| $($row.round) | $($row.variant) | $($row.caseId) | $($row.phase) | $($row.update) | $(Format-Number $row.seconds) | $(Format-Number $row.gapMs) |") }
$md.Add(''); $md.Add('## Metric interpretation')
$md.Add(''); foreach ($note in $notes) { $md.Add("- $note") }
$md.Add(''); $md.Add('## Exit codes')
$md.Add(''); $md.Add('- 0: observed resolution in complete recorded matched windows; no general absence claim.')
$md.Add('- 2: candidate still pauses, fails a run, or fails an ownership/source-preservation invariant.')
$md.Add('- 3: baseline did not reproduce, evidence is incomplete, or a regression/interference requires review.')
[IO.File]::WriteAllLines((Join-Path $Output 'comparison.md'),$md,[Text.UTF8Encoding]::new($false))
Write-Output "$verdict (exit $exitCode). Results: $(Join-Path $Output 'comparison.md')"
exit $exitCode
