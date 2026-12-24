#requires -Version 7.0
<#
.SYNOPSIS
Regression tests for run-editmode-tests.ps1, driven by a fake Unity: no Unity,
no licence, a few seconds per case.
.DESCRIPTION
The fake Unity is a small PowerShell script behind an .exe (Windows, compiled
with the installed .NET Framework compiler) or a shell shim (Linux/macOS).
It reads the arguments the runner passes, records what it
saw, writes the tests.xml / unity.log of the chosen scenario and exits with
its code, or hangs. Each case checks the runner's exit code and message, that
Output holds only this run's files, that no generated project is left, and
that the template and the source are byte for byte unchanged.
.EXAMPLE
pwsh -NoProfile -File Tools~/run-editmode-tests.test.ps1
#>
param([string]$Runner = (Join-Path $PSScriptRoot 'run-editmode-tests.ps1'))
$ErrorActionPreference = 'Stop'
$Runner = (Resolve-Path -LiteralPath $Runner).ProviderPath
$pwsh = (Get-Process -Id $PID).Path
$sandbox = Join-Path ([IO.Path]::GetTempPath()) ('run-editmode-tests.test-' + [Guid]::NewGuid().ToString('N'))
$source = Join-Path $sandbox 'source'
$template = Join-Path $sandbox 'template'
$work = Join-Path $sandbox 'work'
$state = Join-Path $sandbox 'state'
$bin = Join-Path $sandbox 'bin'
$script:failures = [Collections.Generic.List[string]]::new()
$script:caseCount = 0

function Write-TextFile([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    [IO.File]::WriteAllText($Path, $Text)
}

function Get-TreeHash([string]$Path) {
    $lines = Get-ChildItem -LiteralPath $Path -Recurse -Force | Sort-Object FullName | ForEach-Object {
        $relative = $_.FullName.Substring($Path.Length)
        if ($_.PSIsContainer) { "$relative|dir" }
        else { "$relative|$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)" }
    }
    $lines -join "`n"
}

# ---- fixtures: a package source and a template project ----
Write-TextFile (Join-Path $source 'package.json') '{ "name": "com.sasharx.unitymeshlab", "version": "0.0.0" }'
Write-TextFile (Join-Path $source 'Editor/Fake.cs') 'class Fake {}'
Write-TextFile (Join-Path $source 'Editor.meta') 'guid: 00000000000000000000000000000001'
Write-TextFile (Join-Path $source 'Tests/Editor/FakeTests.cs') 'class FakeTests {}'
Write-TextFile (Join-Path $source 'Documentation~/notes.md') 'not part of the package copy'
Write-TextFile (Join-Path $source 'Documentation~/Guide/en/window.md') 'the guide the window reads'
Write-TextFile (Join-Path $template 'Assets/Readme.txt') 'template asset'
Write-TextFile (Join-Path $template 'ProjectSettings/ProjectVersion.txt') 'm_EditorVersion: 6000.2.6f2'
Write-TextFile (Join-Path $template 'Packages/manifest.json') '{ "dependencies": { "com.unity.test-framework": "1.6.0" }, "testables": [ "com.other.package" ] }'
Write-TextFile (Join-Path $template 'Packages/packages-lock.json') '{ "dependencies": { "com.sasharx.unitymeshlab": { "version": "file:C:/old/location" } } }'
Write-TextFile (Join-Path $template 'Library/ArtifactDB') 'the template''s own import cache'
New-Item -ItemType Directory -Force -Path $work, $state | Out-Null

# ---- the fake Unity ----
$fake = Join-Path $bin 'fake-unity.ps1'
Write-TextFile $fake @'
$fakeArgs = $args
if ($IsWindows) {
    # The .exe bridge receives the real argv, then transports each value without
    # putting arbitrary Unity filters through cmd.exe or a second command line.
    $encoded = $env:FAKE_UNITY_ARGV -split ':', 0, 'SimpleMatch'
    $count = 0
    if ($encoded.Count -lt 1 -or ![int]::TryParse($encoded[0], [ref]$count) -or
        $count -lt 0 -or $encoded.Count -ne $count + 1) {
        throw 'Fake Unity launcher supplied an invalid argument vector.'
    }
    $fakeArgs = @(for ($a = 0; $a -lt $count; $a++) {
        [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($encoded[$a + 1]))
    })
}
$map = @{}
for ($i = 0; $i -lt $fakeArgs.Count; $i++) {
    $name = "$($fakeArgs[$i])"
    if ($name.StartsWith('-') -and $i + 1 -lt $fakeArgs.Count -and !"$($fakeArgs[$i + 1])".StartsWith('-')) { $map[$name] = "$($fakeArgs[$i + 1])"; $i++ }
    else { $map[$name] = $true }
}
$scenario = $env:FAKE_UNITY_SCENARIO
$run = $env:FAKE_UNITY_RUN
$project = $map['-projectPath']
$manifest = Get-Content -LiteralPath (Join-Path $project 'Packages/manifest.json') -Raw | ConvertFrom-Json
$packagePath = "$($manifest.dependencies.'com.sasharx.unitymeshlab')" -replace '^file:', ''
[ordered]@{
    pid = $PID
    args = $map
    projectPath = $project
    manifest = $manifest
    lockfilePresent = Test-Path -LiteralPath (Join-Path $project 'Packages/packages-lock.json')
    packageEntries = @(if (Test-Path -LiteralPath $packagePath) { Get-ChildItem -LiteralPath $packagePath -Force | ForEach-Object Name | Sort-Object })
    documentationEntries = @(if (Test-Path -LiteralPath (Join-Path $packagePath 'Documentation~/Guide/en/window.md')) { Get-ChildItem -LiteralPath (Join-Path $packagePath 'Documentation~') -Force | ForEach-Object Name | Sort-Object })
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $env:FAKE_UNITY_STATE "$run.json")

# Like Unity: write into the generated project (import cache, an edited asset).
New-Item -ItemType Directory -Force -Path (Join-Path $project 'Library') | Out-Null
Set-Content -LiteralPath (Join-Path $project 'Library/ArtifactDB') -Value "imported by $run"
Add-Content -LiteralPath (Join-Path $project 'Assets/Readme.txt') -Value "touched by $run"
Set-Content -LiteralPath $map['-logFile'] -Value "fake Unity log for $run ($scenario)"

$case = { param($name, $result, $extra = '') "<test-case id=`"$name`" name=`"$name`" fullname=`"Fake.Fixture.$name`" result=`"$result`"$extra>" }
function Run([string]$result, [int]$passed, [int]$failed, [int]$skipped, [string]$suite, [string]$body) {
    $total = $passed + $failed + $skipped
    "<?xml version=`"1.0`" encoding=`"utf-8`"?>`n<!-- run $run -->`n<test-run id=`"2`" testcasecount=`"$total`" result=`"$result`" total=`"$total`" passed=`"$passed`" failed=`"$failed`" inconclusive=`"0`" skipped=`"$skipped`" asserts=`"0`" engine-version=`"3.5.0.0`"><test-suite type=`"TestFixture`" name=`"Fixture`" fullname=`"Fake.Fixture`" $suite>$body</test-suite></test-run>"
}
$ok = (& $case 'A' 'Passed') + '</test-case>' + (& $case 'B' 'Passed') + '</test-case>'
$xml = switch ($scenario) {
    'pass' { Run 'Passed' 2 0 0 'result="Passed"' $ok }
    'pass-ignored' { Run 'Skipped' 1 0 1 'result="Skipped" label="Ignored"' ((& $case 'A' 'Passed') + '</test-case>' + (& $case 'Later' 'Skipped' ' label="Ignored"') + '<reason><message><![CDATA[not yet]]></message></reason></test-case>') }
    'pass-ignored-exit2' { Run 'Skipped:Ignored' 1 0 1 'result="Skipped" label="Ignored"' ((& $case 'A' 'Passed') + '</test-case>' + (& $case 'Later' 'Skipped' ' label="Ignored"') + '<reason><message><![CDATA[not yet]]></message></reason></test-case>') }
    'skipped-other-exit2' { Run 'Skipped:Explicit' 1 0 1 'result="Skipped" label="Explicit"' ((& $case 'A' 'Passed') + '</test-case>' + (& $case 'Later' 'Skipped' ' label="Explicit"') + '</test-case>') }
    'case-failed-ignored-exit2' { Run 'Failed' 0 1 1 'result="Failed" site="Child"' ((& $case 'Broken' 'Failed') + '<failure><message><![CDATA[Expected 1 but was 2]]></message></failure></test-case>' + (& $case 'Later' 'Skipped' ' label="Ignored"') + '</test-case>') }
    'exit-nonzero' { Run 'Passed' 2 0 0 'result="Passed"' $ok }
    'case-failed' { Run 'Failed' 1 1 0 'result="Failed" site="Child"' ((& $case 'A' 'Passed') + '</test-case>' + (& $case 'Broken' 'Failed') + '<failure><message><![CDATA[Expected 1 but was 2]]></message><stack-trace><![CDATA[at Fake.Fixture.Broken () in FakeTests.cs:12]]></stack-trace></failure></test-case>') }
    'suite-teardown' { Run 'Failed' 2 0 0 'result="Failed" label="Error" site="TearDown"' ('<failure><message><![CDATA[TearDown : System.Exception : OneTimeTearDown broke]]></message></failure>' + $ok) }
    'suite-error-run-passed' { Run 'Passed' 2 0 0 'result="Failed" label="Error" site="SetUp"' ('<failure><message><![CDATA[OneTimeSetUp: System.Exception : SetUp broke]]></message></failure>' + $ok) }
    'run-failed-only' { Run 'Failed' 2 0 0 'result="Passed"' $ok }
    'empty' { Run 'Passed' 0 0 0 'result="Passed"' '' }
    'corrupt-xml' { (Run 'Passed' 2 0 0 'result="Passed"' $ok).Substring(0, 180) }
    'wrong-root' { "<!-- run $run --><html><body>not NUnit</body></html>" }
    'hang' { Run 'Passed' 2 0 0 'result="Passed"' $ok }
    default { $null }
}
if ($null -ne $xml) { Set-Content -LiteralPath $map['-testResults'] -Value $xml -NoNewline }
if ($scenario -eq 'hang') { Start-Sleep -Seconds 600 }
$code = switch ($scenario) { 'exit-nonzero' { 3 } 'no-xml-exit1' { 1 } 'pass-ignored-exit2' { 2 } 'skipped-other-exit2' { 2 } 'case-failed-ignored-exit2' { 2 } default { 0 } }
exit $code
'@
if ($IsWindows) {
    # A .cmd would interpret the production filters' ^ | ! ( ) characters.
    # Exercise the same native argv path as Unity.exe instead. This needs no
    # download, Unity licence or runner configuration change.
    $unity = Join-Path $bin 'Unity.exe'
    $launcher = Join-Path $bin 'FakeUnityLauncher.cs'
    Write-TextFile $launcher @'
using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;

internal static class FakeUnityLauncher
{
    public static int Main(string[] args)
    {
        string powershell = Environment.GetEnvironmentVariable("FAKE_UNITY_POWERSHELL");
        string script = Environment.GetEnvironmentVariable("FAKE_UNITY_SCRIPT");
        if (String.IsNullOrEmpty(powershell) || String.IsNullOrEmpty(script))
            throw new InvalidOperationException("Fake Unity bridge paths are missing.");
        string[] encoded = new string[args.Length];
        for (int i = 0; i < args.Length; i++)
            encoded[i] = Convert.ToBase64String(Encoding.UTF8.GetBytes(args[i]));
        ProcessStartInfo start = new ProcessStartInfo(powershell);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        // This is our generated file path, which cannot contain a quote on
        // Windows and ends in .ps1. No test argument enters this command line.
        start.Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"";
        start.EnvironmentVariables["FAKE_UNITY_ARGV"] = args.Length.ToString(CultureInfo.InvariantCulture)
            + (args.Length == 0 ? "" : ":" + String.Join(":", encoded));
        using (Process child = Process.Start(start))
        {
            child.WaitForExit();
            return child.ExitCode;
        }
    }
}
'@
    $compiler = @(
        (Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'),
        (Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319/csc.exe')
    ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (!$compiler) { throw 'The Windows fake Unity requires the installed .NET Framework C# compiler (csc.exe).' }
    & $compiler /nologo /target:exe /optimize+ "/out:$unity" $launcher
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $unity -PathType Leaf)) {
        throw "Could not compile the Windows fake Unity launcher (exit code $LASTEXITCODE)."
    }
    $env:FAKE_UNITY_POWERSHELL = $pwsh
    $env:FAKE_UNITY_SCRIPT = $fake
} else {
    $unity = Join-Path $bin 'Unity'
    Write-TextFile $unity "#!/bin/sh`nexec '$pwsh' -NoProfile -File '$fake' `"`$@`"`n"
    & chmod +x $unity
}

$templateHash = Get-TreeHash $template
$sourceHash = Get-TreeHash $source

function Invoke-Runner([string]$Scenario, [string]$Output, [int]$TimeoutSeconds = 120, [string]$TestFilter) {
    $run = "$Scenario-" + [Guid]::NewGuid().ToString('N').Substring(0, 8)
    $env:FAKE_UNITY_SCENARIO = $Scenario
    $env:FAKE_UNITY_RUN = $run
    $env:FAKE_UNITY_STATE = $state
    $arguments = @('-NoProfile')
    if ($IsWindows) { $arguments += @('-ExecutionPolicy', 'Bypass') }
    $arguments += @('-File', $Runner, '-Root', $source, '-TemplateProject', $template, '-UnityPath', $unity,
        '-Output', $Output, '-WorkRoot', $work, '-TimeoutSeconds', $TimeoutSeconds)
    if ($TestFilter) { $arguments += @('-TestFilter', $TestFilter) }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    # The runner reports a failure on stderr; collect it as text, never as an error of this script.
    $ErrorActionPreference = 'Continue'
    $text = (& $pwsh @arguments 2>&1 | ForEach-Object { "$_" }) -join "`n"
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $statePath = Join-Path $state "$run.json"
    [pscustomobject]@{
        Run = $run; Code = $code; Text = $text; Seconds = $watch.Elapsed.TotalSeconds
        Seen = $(if (Test-Path -LiteralPath $statePath) { Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json } else { $null })
    }
}

function Test-Case([string]$Name, [scriptblock]$Body) {
    $script:caseCount++
    $script:problems = [Collections.Generic.List[string]]::new()
    try { & $Body } catch { $script:problems.Add("threw: $($_.Exception.Message)") }
    if ($script:problems.Count -eq 0) { Write-Output "PASS $Name" }
    else {
        Write-Output "FAIL $Name"
        foreach ($problem in $script:problems) { Write-Output "    $problem" }
        $script:failures.Add($Name)
    }
}

function Check([bool]$Condition, [string]$What) { if (!$Condition) { $script:problems.Add($What) } }

# What must hold after every run, passed or failed.
function Check-Isolation($Result, [string]$Output) {
    $left = @(Get-ChildItem -LiteralPath $work -Force)
    Check ($left.Count -eq 0) "generated project left in WorkRoot: $($left.Name -join ', ')"
    Check ((Get-TreeHash $template) -eq $templateHash) 'template project changed'
    Check ((Get-TreeHash $source) -eq $sourceHash) 'package source changed'
    $extra = @(Get-ChildItem -LiteralPath $Output -Force | Where-Object Name -notin @('tests.xml', 'unity.log'))
    Check ($extra.Count -eq 0) "unexpected files in Output: $($extra.Name -join ', ')"
    foreach ($file in @('tests.xml', 'unity.log')) {
        $path = Join-Path $Output $file
        if (Test-Path -LiteralPath $path) {
            Check ((Get-Content -LiteralPath $path -Raw).Contains($Result.Run)) "$file in Output is not from this run ($($Result.Run))"
        }
    }
}

function Expect-Pass($Result, [string]$Output) {
    Check ($Result.Code -eq 0) "runner exit code $($Result.Code), expected 0. Output:`n$($Result.Text)"
    Check (Test-Path -LiteralPath (Join-Path $Output 'tests.xml')) 'tests.xml not copied to Output'
    Check-Isolation $Result $Output
}

function Expect-Fail($Result, [string]$Output, [string[]]$Messages) {
    Check ($Result.Code -ne 0) "runner exit code 0 (false success). Output:`n$($Result.Text)"
    # PowerShell 7's concise error renderer wraps exception text using a leading
    # '|'. Console width must not change whether the same diagnostic is accepted.
    $diagnostic = $Result.Text -replace '\r?\n\s*\|\s*', ' '
    foreach ($message in $Messages) { Check ($diagnostic.Contains($message)) "output lacks '$message'. Output:`n$($Result.Text)" }
    Check-Isolation $Result $Output
}

function New-Output { $path = Join-Path $sandbox ('out-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)); New-Item -ItemType Directory -Path $path | Out-Null; $path }

try {
    Test-Case 'passing run with exit code 0 passes; the generated project is isolated' {
        $out = New-Output
        $r = Invoke-Runner 'pass' $out
        Expect-Pass $r $out
        Check ($r.Text.Contains('unity.log: no Mono cleanup in its last 60 lines')) "no line on the log's shutdown part. Output:`n$($r.Text)"
        $seen = $r.Seen
        Check ($null -ne $seen) 'fake Unity did not run'
        if ($seen) {
            $workFull = [IO.Path]::GetFullPath($work)
            Check ($seen.projectPath.StartsWith($workFull, [StringComparison]::OrdinalIgnoreCase)) "project $($seen.projectPath) is not under WorkRoot"
            Check (!$seen.projectPath.StartsWith($template, [StringComparison]::OrdinalIgnoreCase)) 'Unity ran on the template itself'
            $dependency = "$($seen.manifest.dependencies.'com.sasharx.unitymeshlab')"
            Check ($dependency.StartsWith('file:') -and $dependency.Substring(5).Replace('/', '\').StartsWith($workFull.Replace('/', '\'), [StringComparison]::OrdinalIgnoreCase)) "package dependency '$dependency' is not the copy under WorkRoot"
            Check ($seen.manifest.dependencies.'com.unity.test-framework' -eq '1.6.0') 'template dependency lost'
            Check ("$($seen.manifest.dependencies.'com.unity.pipeline')" -match '^1\.') 'the package of the Unity CLI is not in the project'
            $testables = @($seen.manifest.testables)
            Check (($testables | Where-Object { $_ -eq 'com.sasharx.unitymeshlab' }).Count -eq 1) "testables: $($testables -join ', ')"
            Check ($testables -contains 'com.other.package') 'template testables lost'
            Check (!$seen.lockfilePresent) 'template packages-lock.json was copied'
            $entries = @($seen.packageEntries)
            foreach ($name in @('Editor', 'Editor.meta', 'Tests', 'package.json')) { Check ($entries -contains $name) "package copy lacks $name" }
            Check ((@($seen.documentationEntries) -join ',') -eq 'Guide') 'package copy holds more or less of Documentation~ than the guide'
            Check ($seen.args.'-testPlatform' -eq 'EditMode' -and $seen.args.'-runTests' -eq $true -and $seen.args.'-batchmode' -eq $true -and $seen.args.'-disableManagedDebugger' -eq $true -and $seen.args.'-force-d3d11' -eq $true) 'Unity arguments'
            Check (!$seen.args.PSObject.Properties['-testFilter']) 'an unfiltered run acquired a test filter'
        }
    }
    Test-Case 'an include shard filter reaches Unity as one unchanged argument' {
        $filter = '^SashaRX\.UnityMeshLab\.Tests\.(?:RemeshClosureTests|ProbeDraftSceneTests)(?!\w);^SashaRX\.UnityMeshLab\.Tests\.Editor\.(?:RemeshHierarchyTests)(?!\w)'
        $out = New-Output; $r = Invoke-Runner 'pass' $out -TestFilter $filter
        Expect-Pass $r $out
        Check ($r.Seen.args.'-testFilter' -ceq $filter) 'the include filter was split, escaped or changed'
    }
    Test-Case 'the complement shard exclusions reach Unity as one unchanged argument' {
        $filter = '!^SashaRX\.UnityMeshLab\.Tests\.(?:RemeshClosureTests|ProbeCandidatesTests)(?!\w);!^SashaRX\.UnityMeshLab\.Tests\.Editor\.(?:RemeshHierarchyTests)(?!\w)'
        $out = New-Output; $r = Invoke-Runner 'pass' $out -TestFilter $filter
        Expect-Pass $r $out
        Check ($r.Seen.args.'-testFilter' -ceq $filter) 'the exclusions lost their !, separator, regex or argument boundary'
    }
    Test-Case 'ignored tests do not fail a run' {
        $out = New-Output; $r = Invoke-Runner 'pass-ignored' $out; Expect-Pass $r $out
    }
    Test-Case 'ignored tests with Unity exit code 2 (result Skipped) do not fail a run' {
        $out = New-Output; $r = Invoke-Runner 'pass-ignored-exit2' $out; Expect-Pass $r $out
    }
    Test-Case 'exit code 2 with a run skipped for another reason than Ignore still fails' {
        $out = New-Output; $r = Invoke-Runner 'skipped-other-exit2' $out
        Expect-Fail $r $out @('Unity exited with code 2')
    }
    Test-Case 'exit code 2 with a failed case beside ignored ones still fails' {
        $out = New-Output; $r = Invoke-Runner 'case-failed-ignored-exit2' $out
        Expect-Fail $r $out @('Unity exited with code 2', '1 test case(s) failed')
        Check (!$r.Text.Contains('unity.log, last')) "the log's last lines were printed for an ordinary failed run. Output:`n$($r.Text)"
    }
    Test-Case 'non-zero Unity exit code fails even with a passing tests.xml' {
        $out = New-Output; $r = Invoke-Runner 'exit-nonzero' $out
        Expect-Fail $r $out @('Unity exited with code 3', 'unity.log, last 1 line(s):', "> fake Unity log for $($r.Run) (exit-nonzero)")
        Check (Test-Path -LiteralPath (Join-Path $out 'tests.xml')) 'tests.xml not kept for the failed run'
    }
    Test-Case 'a failed test case fails the run and is named' {
        $out = New-Output; $r = Invoke-Runner 'case-failed' $out
        Expect-Fail $r $out @('1 test case(s) failed', 'FAILED Fake.Fixture.Broken: Expected 1 but was 2')
    }
    Test-Case 'a OneTimeTearDown error fails the run though every case passed' {
        $out = New-Output; $r = Invoke-Runner 'suite-teardown' $out
        Expect-Fail $r $out @('1 test suite(s) failed in setup or teardown', 'SUITE ERROR Fake.Fixture (site TearDown): TearDown : System.Exception : OneTimeTearDown broke', "Unity reported the run as 'Failed'")
    }
    Test-Case 'a failed suite fails the run even when the run result says Passed' {
        $out = New-Output; $r = Invoke-Runner 'suite-error-run-passed' $out
        Expect-Fail $r $out @('1 test suite(s) failed in setup or teardown', 'SUITE ERROR Fake.Fixture (site SetUp)')
    }
    Test-Case 'a run Unity reports as Failed fails without a failed case' {
        $out = New-Output; $r = Invoke-Runner 'run-failed-only' $out
        Expect-Fail $r $out @("Unity reported the run as 'Failed'")
    }
    Test-Case 'a run with no passed test fails' {
        $out = New-Output; $r = Invoke-Runner 'empty' $out
        Expect-Fail $r $out @('no test passed')
    }
    Test-Case 'missing tests.xml with exit code 0 fails' {
        $out = New-Output; $r = Invoke-Runner 'no-xml' $out
        Expect-Fail $r $out @('Unity exited with code 0 and wrote no test results', 'unity.log: no Mono cleanup in its last 60 lines')
        Check (!(Test-Path -LiteralPath (Join-Path $out 'tests.xml'))) 'tests.xml appeared in Output'
    }
    Test-Case 'missing tests.xml with exit code 1 fails' {
        $out = New-Output; $r = Invoke-Runner 'no-xml-exit1' $out
        Expect-Fail $r $out @('Unity exited with code 1 and wrote no test results', 'unity.log, last 1 line(s):', "> fake Unity log for $($r.Run) (no-xml-exit1)")
    }
    Test-Case 'corrupt tests.xml fails' {
        $out = New-Output; $r = Invoke-Runner 'corrupt-xml' $out
        Expect-Fail $r $out @('tests.xml is not valid XML')
    }
    Test-Case 'tests.xml that is not an NUnit result fails' {
        $out = New-Output; $r = Invoke-Runner 'wrong-root' $out
        Expect-Fail $r $out @('has no NUnit test-run root')
    }
    Test-Case 'a hung Unity times out, fails although it wrote a passing tests.xml, and is killed' {
        $out = New-Output; $r = Invoke-Runner 'hang' $out 8
        Expect-Fail $r $out @('timed out after 8 s')
        Check ($r.Seconds -lt 60) "runner took $([int]$r.Seconds) s"
        if ($r.Seen) {
            Start-Sleep -Milliseconds 500
            Check ($null -eq (Get-Process -Id $r.Seen.pid -ErrorAction SilentlyContinue)) "fake Unity process $($r.Seen.pid) still running"
        }
    }
    Test-Case 'rerun into the same Output: a run without results does not keep the previous tests.xml' {
        $out = New-Output
        $first = Invoke-Runner 'pass' $out; Expect-Pass $first $out
        $second = Invoke-Runner 'no-xml' $out
        Expect-Fail $second $out @('wrote no test results')
        Check (!(Test-Path -LiteralPath (Join-Path $out 'tests.xml'))) "the first run's tests.xml is still in Output"
        Check ((Get-Content -LiteralPath (Join-Path $out 'unity.log') -Raw).Contains($second.Run)) "unity.log is not the second run's"
    }
    Test-Case 'rerun: two passing runs get separate projects and the same manifest' {
        $out = New-Output
        $first = Invoke-Runner 'pass' $out; Expect-Pass $first $out
        $second = Invoke-Runner 'pass' $out; Expect-Pass $second $out
        if ($first.Seen -and $second.Seen) {
            Check ($first.Seen.projectPath -ne $second.Seen.projectPath) 'both runs used the same generated project'
            Check ((@($second.Seen.manifest.testables) -join ',') -eq (@($first.Seen.manifest.testables) -join ',')) 'second run saw a different testables list'
        }
    }
    Test-Case 'rerun after a timeout passes' {
        $out = New-Output
        $hung = Invoke-Runner 'hang' $out 8; Expect-Fail $hung $out @('timed out')
        $next = Invoke-Runner 'pass' $out; Expect-Pass $next $out
    }
    Test-Case 'an Output inside the template is refused before anything is written' {
        $out = Join-Path $template 'Results'
        $r = Invoke-Runner 'pass' $out
        Check ($r.Code -ne 0) "runner exit code 0 for an Output inside the template. Output:`n$($r.Text)"
        Check ($r.Text.Contains('overlaps')) "output lacks 'overlaps'. Output:`n$($r.Text)"
        Check ($null -eq $r.Seen) 'Unity was started'
        Check (!(Test-Path -LiteralPath $out)) 'Output was made inside the template'
        Check ((Get-TreeHash $template) -eq $templateHash) 'template project changed'
    }
    Test-Case 'a WorkRoot inside the copied source is refused before anything is written' {
        $work = Join-Path $source 'Editor/Work'
        $r = Invoke-Runner 'pass' (New-Output)
        Check ($r.Code -ne 0) "runner exit code 0 for a WorkRoot inside the source. Output:`n$($r.Text)"
        Check ($r.Text.Contains('copies from')) "output lacks 'copies from'. Output:`n$($r.Text)"
        Check ($null -eq $r.Seen) 'Unity was started'
        Check (!(Test-Path -LiteralPath $work)) 'WorkRoot was made inside the source'
    }
    Test-Case 'earlier generated projects no run holds are removed at start, the held and the recent kept' {
        $name = { [Guid]::NewGuid().ToString('N') }
        $abandoned = Join-Path $work (& $name); Write-TextFile (Join-Path $abandoned 'run.lock') ''
        Write-TextFile (Join-Path $abandoned 'consumer/Library/ArtifactDB') 'left by a cancelled job'
        $held = Join-Path $work (& $name); Write-TextFile (Join-Path $held 'consumer/Assets/a.txt') 'a run at work'
        $holder = [IO.File]::Open((Join-Path $held 'run.lock'), 'CreateNew', 'ReadWrite', 'None')
        $oldUnlocked = Join-Path $work (& $name); Write-TextFile (Join-Path $oldUnlocked 'consumer/Assets/a.txt') 'an older script, long gone'
        foreach ($item in @(Get-ChildItem -LiteralPath $oldUnlocked -Recurse -Force) + @(Get-Item -LiteralPath $oldUnlocked)) { $item.LastWriteTimeUtc = [DateTime]::UtcNow.AddDays(-1) }
        $newUnlocked = Join-Path $work (& $name); Write-TextFile (Join-Path $newUnlocked 'consumer/Assets/a.txt') 'an older script, still running'
        # An older script's runs that started long ago and are still at work: the folder's own time is old.
        $editorOpen = Join-Path $work (& $name); Write-TextFile (Join-Path $editorOpen 'consumer/Temp/UnityLockfile') ''
        $editorHolder = [IO.File]::Open((Join-Path $editorOpen 'consumer/Temp/UnityLockfile'), 'Open', 'ReadWrite', 'None')
        (Get-Item -LiteralPath $editorOpen).LastWriteTimeUtc = [DateTime]::UtcNow.AddDays(-1)
        $logging = Join-Path $work (& $name); Write-TextFile (Join-Path $logging 'results/unity.log') 'still logging'
        (Get-Item -LiteralPath $logging).LastWriteTimeUtc = [DateTime]::UtcNow.AddDays(-1)
        # Still copying the template, no Editor and no log yet: only a file deep in it is new.
        $copying = Join-Path $work (& $name); Write-TextFile (Join-Path $copying 'consumer/Assets/Deep/new.txt') 'just copied'
        foreach ($dir in @($copying, (Join-Path $copying 'consumer'), (Join-Path $copying 'consumer/Assets'))) { (Get-Item -LiteralPath $dir).LastWriteTimeUtc = [DateTime]::UtcNow.AddDays(-1) }
        $other = Join-Path $work 'not-a-run'; Write-TextFile (Join-Path $other 'kept.txt') 'not the runner''s'
        (Get-Item -LiteralPath $other).LastWriteTimeUtc = [DateTime]::UtcNow.AddDays(-1)
        try {
            $out = New-Output
            $r = Invoke-Runner 'pass' $out
            Check ($r.Code -eq 0) "runner exit code $($r.Code), expected 0. Output:`n$($r.Text)"
            Check (!(Test-Path -LiteralPath $abandoned)) 'a project whose run.lock no run holds was kept'
            Check (!(Test-Path -LiteralPath $oldUnlocked)) 'a project with no run.lock, idle for a day, was kept'
            Check (Test-Path -LiteralPath (Join-Path $held 'consumer/Assets/a.txt')) 'a project whose run.lock a run holds was removed'
            Check (Test-Path -LiteralPath (Join-Path $newUnlocked 'consumer/Assets/a.txt')) 'a project with no run.lock, written just now, was removed'
            Check (Test-Path -LiteralPath (Join-Path $editorOpen 'consumer/Temp/UnityLockfile')) 'a project with no run.lock that an Editor has open was removed'
            Check (Test-Path -LiteralPath (Join-Path $logging 'results/unity.log')) 'a project with no run.lock whose unity.log was written just now was removed'
            Check (Test-Path -LiteralPath (Join-Path $copying 'consumer/Assets/Deep/new.txt')) 'a project with no run.lock still being copied was removed'
            Check (Test-Path -LiteralPath (Join-Path $other 'kept.txt')) 'a folder not named as a generated project was removed'
            Check ($r.Text.Contains('Removed the generated project of an earlier run')) "output does not name the removed projects. Output:`n$($r.Text)"
            $own = @(Get-ChildItem -LiteralPath $work -Directory -Force | Where-Object { $_.FullName -notin @($held, $newUnlocked, $editorOpen, $logging, $copying, $other) })
            Check ($own.Count -eq 0) "the run's own project was left: $($own.Name -join ', ')"
        } finally {
            $holder.Dispose(); $editorHolder.Dispose()
            foreach ($folder in @($held, $newUnlocked, $editorOpen, $logging, $copying, $other)) { Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
    Test-Case 'a failed run after a passing one does not leave the passing tests.xml' {
        $out = New-Output
        $first = Invoke-Runner 'pass' $out; Expect-Pass $first $out
        $second = Invoke-Runner 'exit-nonzero' $out; Expect-Fail $second $out @('Unity exited with code 3')
    }
} finally {
    Remove-Item Env:FAKE_UNITY_SCENARIO, Env:FAKE_UNITY_RUN, Env:FAKE_UNITY_STATE,
        Env:FAKE_UNITY_POWERSHELL, Env:FAKE_UNITY_SCRIPT -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $sandbox -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Output ''
Write-Output "$($script:caseCount - $script:failures.Count) of $script:caseCount run-editmode-tests cases passed"
if ($script:failures.Count -ne 0) { exit 1 }
exit 0
