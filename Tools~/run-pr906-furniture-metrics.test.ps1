#requires -Version 7.0
<#
.SYNOPSIS
Contract tests for the PR906 launcher using a fake Unity process on Linux/WSL.
.DESCRIPTION
These tests execute the unchanged isolated runner and the actual PR906 wrapper.
The Unity executable is a labelled test double; real Python analyzers consume
their existing schema-valid regression fixture. No
Unity engine, real FBX import, detector accuracy or rendering is measured here.
The Unix fake executable does not simulate Windows process launching; run this
process-contract suite with PowerShell 7 on Linux/WSL. The launcher itself supports
Windows and verifies Unity 6000.2.6f2 through -version and the C# capture.
#>
param(
    [string]$Runner = (Join-Path $PSScriptRoot 'run-pr906-furniture-metrics.ps1'),
    [string]$Python = 'python3',
    [string]$ResultPath
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($IsWindows) { throw 'Run this Unix fake-executable contract suite on Linux/WSL.' }
$Runner = (Resolve-Path -LiteralPath $Runner).ProviderPath
$Python = (Get-Command $Python -CommandType Application | Select-Object -First 1).Source
$sandbox = Join-Path ([IO.Path]::GetTempPath()) ('PR906-contract-' + [Guid]::NewGuid().ToString('N'))
$source = Join-Path $sandbox 'source with spaces'
$corpus = Join-Path $sandbox 'corpus [private]'
$template = Join-Path $sandbox 'template [unchanged]'
$work = Join-Path $sandbox 'work'
$fakeUnity = Join-Path $sandbox 'fake-unity'
$caseResults = [Collections.Generic.List[object]]::new()
$environmentNames = @('MESHLAB_FURNITURE_CORPUS', 'MESHLAB_SYNTHETIC_REFERENCE_OUTPUT',
    'MESHLAB_SYNTHETIC_REFERENCE_FACES', 'MESHLAB_SYNTHETIC_REFERENCE_STRESS',
    'MESHLAB_METRIC_EXPERIMENT', 'MESHLAB_METRIC_MANIFEST', 'MESHLAB_METRIC_INVENTORY_OUTPUT',
    'MESHLAB_METRIC_PACKAGE_HEAD', 'PYTHONDONTWRITEBYTECODE')
$savedEnvironment = @{}
foreach ($name in $environmentNames + @('PR906_CONTRACT_SCENARIO', 'PR906_CONTRACT_STATE', 'PR906_CONTRACT_SOURCE')) {
    $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}

function Write-Text([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
    [IO.File]::WriteAllText($Path, $Text)
}
function Assert-True([bool]$Condition, [string]$Message) { if (!$Condition) { throw $Message } }
function Run-Case([string]$Name, [scriptblock]$Action) {
    try {
        & $Action
        $caseResults.Add(@{ name = $Name; passed = $true; error = $null })
        Write-Output "PASS $Name"
    }
    catch {
        $caseResults.Add(@{ name = $Name; passed = $false; error = $_.Exception.Message })
        Write-Output "FAIL $Name : $($_.Exception.Message)"
    }
}
function Invoke-Launcher([string]$Scenario, [hashtable]$Overrides = @{}) {
    $out = Join-Path $sandbox ('result-' + [Guid]::NewGuid().ToString('N'))
    $options = @{
        Root = $source; Corpus = $corpus; Output = $out; WorkRoot = $work
        UnityPath = $fakeUnity; Python = $Python; TimeoutSeconds = 30
    }
    foreach ($key in $Overrides.Keys) { $options[$key] = $Overrides[$key] }
    $env:PR906_CONTRACT_SCENARIO = $Scenario
    $env:PR906_CONTRACT_STATE = Join-Path $sandbox 'seen.json'
    $env:PR906_CONTRACT_SOURCE = $source
    Remove-Item -LiteralPath $env:PR906_CONTRACT_STATE -Force -ErrorAction SilentlyContinue
    foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, 'restore-' + $name, 'Process') }
    $errorText = $null
    try { & $Runner @options *> (Join-Path $sandbox 'last-wrapper.log') }
    catch { $errorText = $_.Exception.Message }
    foreach ($name in $environmentNames) {
        Assert-True ([Environment]::GetEnvironmentVariable($name, 'Process') -ceq ('restore-' + $name)) "Environment leaked: $name"
    }
    $validationPath = Join-Path $options.Output 'validation.json'
    $validation = if (Test-Path -LiteralPath $validationPath) { Get-Content -LiteralPath $validationPath -Raw | ConvertFrom-Json } else { $null }
    $seen = if (Test-Path -LiteralPath $env:PR906_CONTRACT_STATE) { Get-Content -LiteralPath $env:PR906_CONTRACT_STATE -Raw | ConvertFrom-Json } else { $null }
    return [pscustomobject]@{ output = $options.Output; error = $errorText; validation = $validation; seen = $seen }
}
function Assert-Failed($Result, [string]$Pattern) {
    Assert-True ($null -ne $Result.error -and $Result.error -match $Pattern) "Expected failure '$Pattern', got '$($Result.error)'"
    if ($null -ne $Result.validation) {
        Assert-True (!$Result.validation.experimentComplete -and !$Result.validation.inventoryComplete) 'Failed run claimed completion.'
        Assert-True (Test-Path -LiteralPath (Join-Path $Result.output 'corpus-after.json')) 'Failure lost final original-file inventory.'
    }
}

try {
    Write-Text (Join-Path $source 'package.json') '{"name":"com.sasharx.unitymeshlab","version":"0.0.0"}'
    Write-Text (Join-Path $source 'Editor/Fake.cs') '// Production fixture; byte-for-byte invariant.'
    Write-Text (Join-Path $source 'Tests/Editor/FakeTests.cs') '// Test fixture, not Unity test execution.'
    Write-Text (Join-Path $corpus 'Panel.fbx') 'FAKE FBX bytes for launcher contracts only.'
    Write-Text (Join-Path $corpus 'Panel.fbx.meta') 'guid: 00000000000000000000000000000001'
    Write-Text (Join-Path $template 'Assets/Readme.txt') 'External template must remain unchanged.'
    Write-Text (Join-Path $template 'Packages/manifest.json') '{"dependencies":{"com.unity.test-framework":"1.6.0"}}'
    Write-Text (Join-Path $template 'ProjectSettings/ProjectVersion.txt') 'm_EditorVersion: 6000.2.6f2'
    New-Item -ItemType Directory -Path (Join-Path $source 'Tools~/FurnitureCorpus') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'run-editmode-tests.ps1') -Destination (Join-Path $source 'Tools~/run-editmode-tests.ps1') -Force
    foreach ($name in @('synthetic_reference.py', 'test_metric_experiment.py')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "FurnitureCorpus/$name") -Destination (Join-Path $source "Tools~/FurnitureCorpus/$name")
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'FurnitureCorpus/metric_experiment.py') -Destination (Join-Path $source 'Tools~/FurnitureCorpus/metric_experiment_real.py')
    $analyzer = @'
import json, os, pathlib, sys
from metric_experiment_real import *
# Exercise the real analyzer; inject only the explicit failure-path scenarios.
if __name__ == '__main__':
    scenario = os.environ.get('PR906_CONTRACT_SCENARIO')
    if scenario == 'analyzer-fails':
        sys.exit(2)
    if scenario == 'missing-report':
        sys.exit(0)
    status = main()
    if scenario == 'incomplete-report':
        path = pathlib.Path(sys.argv[sys.argv.index('--out') + 1]) / 'metric_experiment.json'
        report = json.loads(path.read_text())
        report['captureComplete'] = False
        path.write_text(json.dumps(report))
    sys.exit(status)
'@
    Write-Text (Join-Path $source 'Tools~/FurnitureCorpus/metric_experiment.py') $analyzer
    & git -C $source init --quiet
    & git -C $source add .
    & git -C $source -c user.name=ContractFixture -c user.email=fixture@example.invalid commit --quiet -m 'Local contract fixture only'
    if ($LASTEXITCODE -ne 0) { throw 'Could not initialize local fixture repository.' }
    $script:fixtureBaseline = (& git -C $source rev-parse HEAD).Trim()
    # The production launcher has no baseline override. Substitute its single
    # immutable baseline literal only in this disposable test copy, then commit
    # the launcher as a descendant so the default path tests post-push operation.
    $launcherText = [IO.File]::ReadAllText($Runner)
    $baselineLiteral = "'f818aac7dc2f1e01f61f4782517cd941c0d4ee3c'"
    Assert-True (([regex]::Matches($launcherText, [regex]::Escape($baselineLiteral))).Count -eq 1) 'The launcher must have one immutable production baseline.'
    $Runner = Join-Path $source 'Tools~/run-pr906-furniture-metrics.ps1'
    Write-Text $Runner ($launcherText.Replace($baselineLiteral, "'$script:fixtureBaseline'"))
    & git -C $source add -- 'Tools~/run-pr906-furniture-metrics.ps1'
    & git -C $source -c user.name=ContractFixture -c user.email=fixture@example.invalid commit --quiet -m 'Commit experiment launcher after immutable baseline'
    if ($LASTEXITCODE -ne 0) { throw 'Could not commit local fixture launcher.' }
    $script:fixtureHead = (& git -C $source rev-parse HEAD).Trim()
    $fakeCode = @'
import hashlib, json, os, pathlib, sys
scenario = os.environ.get('PR906_CONTRACT_SCENARIO', 'pass')
if '-version' in sys.argv:
    print('6000.3.0f1' if scenario == 'wrong-version' else '6000.2.6f2')
    sys.exit(0)
args = {}
for i, arg in enumerate(sys.argv):
    if arg.startswith('-') and i + 1 < len(sys.argv) and not sys.argv[i + 1].startswith('-'):
        args[arg] = sys.argv[i + 1]
assert '-quit' not in sys.argv
project = pathlib.Path(args['-projectPath'])
(project / 'Assets/temporary-import.txt').write_text('FAKE imported into disposable consumer only')
pathlib.Path(args['-logFile']).write_text('FAKE UNITY CONTRACT ONLY; no real Unity engine or FBX import')
corpus = pathlib.Path(os.environ['MESHLAB_FURNITURE_CORPUS'])
head = os.environ['MESHLAB_METRIC_PACKAGE_HEAD']
baseline = 'CONTRACT_BASELINE_SHA'
inventory = os.environ.get('MESHLAB_METRIC_INVENTORY_OUTPUT')
test = ('FurnitureMetricExperimentCorpusTests.InventoryPrivateFurnitureCorpus' if inventory
        else 'SyntheticLodReferenceCorpusTests.MeasureChecksOnPrivateFurnitureCorpus')
required = 'SashaRX.UnityMeshLab.Tests.' + test
seen = {'project': str(project), 'filter': args['-testFilter'],
        'faces': os.environ['MESHLAB_SYNTHETIC_REFERENCE_FACES'],
        'stress': os.environ['MESHLAB_SYNTHETIC_REFERENCE_STRESS'],
        'manifest': os.environ.get('MESHLAB_METRIC_MANIFEST'), 'packageHead': head,
        'evidenceType': 'FAKE UNITY CONTRACT ONLY'}
pathlib.Path(os.environ['PR906_CONTRACT_STATE']).write_text(json.dumps(seen))
if inventory:
    models = [{'model': p.relative_to(corpus).as_posix(), 'modelHash': hashlib.sha256(p.read_bytes()).hexdigest(),
               'family': '', 'thinPanel': False, 'manualPairs': []}
              for p in corpus.rglob('*') if p.suffix.lower() == '.fbx']
    if scenario == 'bad-inventory':
        models[0]['modelHash'] = '0' * 64
    pathlib.Path(inventory).write_text(json.dumps({'schema': 1, 'unityVersion': '6000.2.6f2',
        'packageHead': head, 'baselineHead': '0' * 40 if scenario == 'wrong-inventory-baseline' else baseline,
        'importProfile': 'readable-no-weld-no-generated-uv2', 'models': models}))
else:
    sys.path.insert(0, str(pathlib.Path(os.environ['PR906_CONTRACT_SOURCE']) / 'Tools~/FurnitureCorpus'))
    from test_metric_experiment import fixture, capture
    row = fixture(model='Panel.fbx', geometry='corpus', unityVersion='6000.2.6f2', packageHead=head,
                  modelHash=hashlib.sha256((corpus / 'Panel.fbx').read_bytes()).hexdigest(),
                  sourceMeshHash='a' * 64, targetMeshHash='b' * 64, caseHash='c' * 64, referenceHash='d' * 64,
                  truthSource='vertex-provenance', sourceAtlasMode='prepared-packed-atlas', requestedResolution=512)
    if scenario == 'missing-faces':
        del row['faceRemainderTexels']
    if scenario == 'wrong-capture-version':
        row['unityVersion'] = '6000.3.0f1'
    if scenario == 'wrong-model-hash':
        row['modelHash'] = '0' * 64
    terminal = capture(row)[-1]
    terminal.update(unityVersion='6000.2.6f2', packageHead=head)
    if scenario == 'wrong-counts':
        terminal['caseCount'] = 2
    if scenario == 'wrong-terminal-head':
        terminal['packageHead'] = '0' * 40
    rows = [row] if scenario == 'missing-terminal' else [row, terminal]
    if scenario == 'trailing-row':
        rows.append(row)
    pathlib.Path(os.environ['MESHLAB_SYNTHETIC_REFERENCE_OUTPUT']).write_text(''.join(json.dumps(r) + '\n' for r in rows))
if scenario == 'mutate-on-failure':
    (corpus / 'Panel.fbx').write_text('Unexpected original mutation injected by contract test')
if scenario == 'mutate-source':
    (pathlib.Path(os.environ['PR906_CONTRACT_SOURCE']) / 'Editor/Fake.cs').write_text('Unexpected production mutation')
result = 'Failed' if scenario == 'mutate-on-failure' else 'Passed'
case_result = 'Skipped' if scenario == 'corpus-skipped' else result
passed = '1' if case_result != 'Passed' else '2'
failed = '1' if result == 'Failed' else '0'
skipped = '1' if case_result == 'Skipped' else '0'
failure = '<failure><message>Intentional fake Unity failure</message></failure>' if result == 'Failed' else ''
xml = f'''<test-run result="{result}" total="2" passed="{passed}" failed="{failed}" skipped="{skipped}" inconclusive="0">
<test-suite result="{result}" site="Child"><test-case fullname="{required}" result="{case_result}">{failure}</test-case>
<test-case fullname="SashaRX.UnityMeshLab.Tests.FurnitureMetricExperimentTests.FakeHarnessCheck" result="Passed"/>
</test-suite></test-run>'''
pathlib.Path(args['-testResults']).write_text(xml)
sys.exit(2 if result == 'Failed' else 0)
'@
    Write-Text $fakeUnity ("#!$Python`n" + $fakeCode.Replace('CONTRACT_BASELINE_SHA', $script:fixtureBaseline))
    & chmod +x $fakeUnity

    Run-Case 'inventory imports in isolation, writes review manifest, performs no comparison' {
        $r = Invoke-Launcher 'pass' @{ InventoryOnly = $true }
        Assert-True ($null -eq $r.error) "Inventory failed: $($r.error)"
        Assert-True ($r.validation.inventoryComplete -and !$r.validation.experimentComplete -and $r.validation.unityRun) 'Inventory status is dishonest.'
        Assert-True (!(Test-Path -LiteralPath (Join-Path $r.output 'corpus.jsonl'))) 'Inventory produced detector data.'
        Assert-True ($r.seen.project -ne $source -and $r.seen.project -ne $template) 'Original project was opened.'
        Assert-True (!(Test-Path -LiteralPath $r.seen.project)) 'Disposable consumer was not cleaned.'
    }
    Run-Case 'complete measurement retains insufficient coverage and never certifies detector' {
        $r = Invoke-Launcher 'pass'
        Assert-True ($null -eq $r.error) "Measurement failed: $($r.error)"
        Assert-True ($r.validation.experimentComplete -and !$r.validation.detectorCertified) 'Incorrect completion/certification.'
        Assert-True (!$r.validation.coverage.requiredStrataPresent) 'Missing real coverage was hidden.'
        Assert-True ($r.seen.faces -eq '1' -and $r.seen.stress -eq '1') 'Per-face/independent-UV0 export not enabled.'
    }
    Run-Case 'default run uses committed experiment head and preserves immutable baseline' {
        Assert-True ($script:fixtureHead -ne $script:fixtureBaseline) 'Fixture did not create a descendant experiment commit.'
        $r = Invoke-Launcher 'pass'
        Assert-True ($null -eq $r.error) "Default committed run failed: $($r.error)"
        Assert-True ($r.validation.packageHead -ceq $script:fixtureHead -and $r.seen.packageHead -ceq $script:fixtureHead) 'Actual experiment HEAD was not recorded and passed to Unity.'
        Assert-True ($r.validation.baselineHead -ceq $script:fixtureBaseline -and !$r.validation.expectedHead) 'Baseline or optional exact pin was confused with the experiment HEAD.'
    }
    Run-Case 'optional exact head pin succeeds' {
        $r = Invoke-Launcher 'pass' @{ ExpectedHead = $script:fixtureHead }
        Assert-True ($null -eq $r.error -and $r.validation.expectedHead -ceq $script:fixtureHead) "Exact head pin failed: $($r.error)"
    }
    Run-Case 'external template preserved and before/after hashes match' {
        $r = Invoke-Launcher 'pass' @{ TemplateProject = $template }
        Assert-True ($null -eq $r.error -and $r.validation.unchanged.template) "Template was not preserved: $($r.error)"
        Assert-True ((Get-Content -LiteralPath (Join-Path $template 'Assets/Readme.txt') -Raw) -eq 'External template must remain unchanged.') 'Template bytes changed.'
    }
    Run-Case 'wrong head rejected before Unity test run' {
        $r = Invoke-Launcher 'pass' @{ ExpectedHead = ('0' * 40) }
        Assert-Failed $r 'ExpectedHead'
        Assert-True ($null -eq $r.seen) 'Wrong head started Unity test run.'
    }
    Run-Case 'wrong executable version rejected' { Assert-Failed (Invoke-Launcher 'wrong-version') 'did not confirm' }
    Run-Case 'stale output untouched' {
        $stale = Join-Path $sandbox 'stale-output'
        Write-Text (Join-Path $stale 'sentinel.txt') 'keep'
        Assert-Failed (Invoke-Launcher 'pass' @{ Output = $stale }) 'already exists'
        Assert-True ((Get-Content -LiteralPath (Join-Path $stale 'sentinel.txt') -Raw) -eq 'keep') 'Stale output overwritten.'
    }
    Run-Case 'output and work paths cannot overlap private sources' {
        Assert-Failed (Invoke-Launcher 'pass' @{ Output = (Join-Path $corpus 'new-output') }) 'Output overlaps'
        Assert-Failed (Invoke-Launcher 'pass' @{ WorkRoot = (Join-Path $source 'new-work') }) 'WorkRoot overlaps'
    }
    Run-Case 'missing furniture rejected' {
        $empty = Join-Path $sandbox 'empty'
        New-Item -ItemType Directory -Path $empty | Out-Null
        Assert-Failed (Invoke-Launcher 'pass' @{ Corpus = $empty }) 'No FBX'
    }
    Run-Case 'Git LFS pointer rejected as missing model bytes' {
        $path = Join-Path $corpus 'Panel.fbx'
        $original = [IO.File]::ReadAllText($path)
        try {
            [IO.File]::WriteAllText($path, "version https://git-lfs.github.com/spec/v1`noid sha256:123`nsize 45`n")
            Assert-Failed (Invoke-Launcher 'pass') 'Git LFS pointer'
        }
        finally { [IO.File]::WriteAllText($path, $original) }
    }
    foreach ($pair in @(@('corpus-skipped', 'did not pass exactly once'), @('missing-faces', 'faceRemainderTexels'),
            @('wrong-capture-version', 'provenance mismatch'), @('missing-terminal', 'terminal accounting'),
            @('wrong-model-hash', 'FBX hash differs'),
            @('wrong-terminal-head', 'terminal provenance'),
            @('wrong-counts', 'terminal accounting'), @('trailing-row', 'follow the terminal'),
            @('analyzer-fails', 'failed with exit code 2'), @('missing-report', 'does not exist'),
            @('incomplete-report', 'did not confirm a complete capture'))) {
        $case = $pair
        Run-Case "reject $($case[0]) and restore environment on failure" { Assert-Failed (Invoke-Launcher $case[0]) $case[1] }
    }
    Run-Case 'inventory hash mismatch cannot pass' { Assert-Failed (Invoke-Launcher 'bad-inventory' @{ InventoryOnly = $true }) 'Inventory hash mismatch' }
    Run-Case 'inventory baseline mismatch cannot pass' { Assert-Failed (Invoke-Launcher 'wrong-inventory-baseline' @{ InventoryOnly = $true }) 'invalid provenance' }
    Run-Case 'original hash verification runs after Unity failure' {
        $path = Join-Path $corpus 'Panel.fbx'
        $original = [IO.File]::ReadAllText($path)
        try {
            $r = Invoke-Launcher 'mutate-on-failure'
            Assert-Failed $r 'Unity EditMode tests failed'
            Assert-True (!$r.validation.unchanged.corpus -and $r.validation.unityRun) 'Failed run lost mutation or Unity invocation evidence.'
            Assert-True ($r.validation.error -match 'Protected inputs changed') 'Hash failure was masked by Unity failure.'
        }
        finally { [IO.File]::WriteAllText($path, $original) }
    }
    Run-Case 'source mutation invalidates an otherwise complete capture' {
        $path = Join-Path $source 'Editor/Fake.cs'
        $original = [IO.File]::ReadAllText($path)
        try {
            $r = Invoke-Launcher 'mutate-source'
            Assert-Failed $r 'Protected inputs changed'
            Assert-True (!$r.validation.unchanged.source) 'Source mutation not recorded.'
        }
        finally { [IO.File]::WriteAllText($path, $original) }
    }
    Run-Case 'preexisting production change rejected' {
        $path = Join-Path $source 'Editor/Fake.cs'
        $original = [IO.File]::ReadAllText($path)
        try {
            [IO.File]::WriteAllText($path, 'uncommitted production change')
            Assert-Failed (Invoke-Launcher 'pass') 'Production files differ'
        }
        finally { [IO.File]::WriteAllText($path, $original) }
    }
    foreach ($relative in @('Tests/Editor/FakeTests.cs', 'Tools~/FurnitureCorpus/synthetic_reference.py')) {
        $changedSource = $relative
        Run-Case "uncommitted $changedSource rejected before Unity" {
            $path = Join-Path $source $changedSource
            $original = [IO.File]::ReadAllText($path)
            try {
                [IO.File]::WriteAllText($path, $original + "`nUNCOMMITTED_SOURCE_CHANGE")
                $r = Invoke-Launcher 'pass'
                Assert-Failed $r 'Source checkout must be clean'
                Assert-True ($null -eq $r.seen) 'Dirty source started Unity test run.'
            }
            finally { [IO.File]::WriteAllText($path, $original) }
        }
    }
    Run-Case 'untracked source rejected before Unity' {
        $path = Join-Path $source 'Tests/Editor/UntrackedExperiment.cs'
        try {
            Write-Text $path '// A copied test would be missing from packageHead.'
            $r = Invoke-Launcher 'pass'
            Assert-Failed $r 'Source checkout must be clean'
            Assert-True ($null -eq $r.seen) 'Untracked source started Unity test run.'
        }
        finally { Remove-Item -LiteralPath $path -Force }
    }
    Run-Case 'ignored source copied by isolated runner is rejected' {
        $path = Join-Path $source 'Tests/Editor/IgnoredExperiment.cs'
        $exclude = Join-Path $source '.git/info/exclude'
        $original = [IO.File]::ReadAllText($exclude)
        try {
            [IO.File]::WriteAllText($exclude, $original + "`nTests/Editor/IgnoredExperiment.cs`n")
            Write-Text $path '// Git status without --ignored would miss copied code.'
            $r = Invoke-Launcher 'pass'
            Assert-Failed $r 'Source checkout must be clean'
            Assert-True ($null -eq $r.seen) 'Ignored source started Unity test run.'
        }
        finally {
            [IO.File]::WriteAllText($exclude, $original)
            Remove-Item -LiteralPath $path -Force
        }
    }
    Run-Case 'committed production change is rejected against original baseline' {
        try {
            Write-Text (Join-Path $source 'Editor/Fake.cs') '// Committed production change must still be rejected.'
            & git -C $source add -- 'Editor/Fake.cs'
            & git -C $source -c user.name=ContractFixture -c user.email=fixture@example.invalid commit --quiet -m 'Intentional production drift fixture'
            if ($LASTEXITCODE -ne 0) { throw 'Could not commit production drift fixture.' }
            $r = Invoke-Launcher 'pass'
            Assert-Failed $r 'Production files differ from the immutable baseline'
            Assert-True ($null -eq $r.seen) 'Committed production drift started Unity test run.'
        }
        finally {
            # This repository is owned by the disposable contract sandbox only.
            & git -C $source reset --hard --quiet $script:fixtureHead
        }
    }
    Run-Case 'identical tree without baseline ancestry is rejected' {
        try {
            $tree = (& git -C $source rev-parse 'HEAD^{tree}').Trim()
            $unrelated = (& git -C $source -c user.name=ContractFixture -c user.email=fixture@example.invalid commit-tree $tree -m 'Intentional unrelated history fixture').Trim()
            if ($LASTEXITCODE -ne 0) { throw 'Could not create unrelated history fixture.' }
            & git -C $source checkout --quiet --detach $unrelated
            if ($LASTEXITCODE -ne 0) { throw 'Could not check out unrelated history fixture.' }
            $r = Invoke-Launcher 'pass'
            Assert-Failed $r 'must descend from production baseline'
            Assert-True ($null -eq $r.seen) 'Unrelated history started Unity test run.'
        }
        finally { & git -C $source checkout --quiet --detach $script:fixtureHead }
    }
}
finally {
    foreach ($name in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process') }
    if ($ResultPath) {
        $result = @{ evidenceType = 'fake Unity process + real analyzer schema fixtures, not Unity or furniture metrics'; cases = @($caseResults) }
        Write-Text $ResultPath (ConvertTo-Json -InputObject $result -Depth 8)
    }
    Remove-Item -LiteralPath $sandbox -Recurse -Force
}
$failed = @($caseResults | Where-Object { !$_.passed })
Write-Output "PR906 launcher contracts: $($caseResults.Count - $failed.Count)/$($caseResults.Count) passed (fake executables only)."
if ($failed.Count -gt 0) { throw "$($failed.Count) launcher contract(s) failed." }
