#requires -Version 7.0
<#
.SYNOPSIS
Run every EditMode test of the package in a new, isolated Unity project (the
Unity Tests workflow on the self-hosted runner, or by hand).
.DESCRIPTION
The package (Editor, Tests, Runtime, Plugins, Shaders, package.json) is copied
into a generated project next to a copy of the template project, the template's
manifest gains the package and lists it in testables, and Unity runs all
EditMode tests. tests.xml and unity.log are copied to Output; a previous run's
copies there are removed first. Failed cases and suites are named in the
output. The run passes only when Unity exits with code 0 (or 2 for a run whose
result is Skipped:Ignored: ignored cases only) and tests.xml is a complete NUnit result
with no failed case or suite and at least one passed case. For any other exit
code than 0 or 2 (a crash, also one on exit after every test passed) the last
lines of unity.log are printed. Only the generated
project is deleted; the source and the template are never changed. A run holds
its project's run.lock open until it ends; at start it deletes the projects in
WorkRoot whose run.lock no run holds (a job cancelled or a runner stopped
before its run deleted its own), and those with no run.lock left by an older
copy of this script once nothing was written in them for longer than a run may
last. Tools~/run-editmode-tests.test.ps1 checks this with a fake Unity.
.EXAMPLE
pwsh -File Tools~/run-editmode-tests.ps1 -Root . -TemplateProject D:\Unity\MeshLabTemplate -UnityPath 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' -Output D:\Temp\EditMode
#>
param(
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][string]$TemplateProject,
    [Parameter(Mandatory)][string]$UnityPath,
    [Parameter(Mandatory)][string]$Output,
    [string]$TestFilter,
    [int]$TimeoutSeconds = 5400,
    # Where generated projects are made; each run gets its own folder under it.
    [string]$WorkRoot = $(if (Test-Path -LiteralPath 'D:/Temp') { 'D:/Temp/UnityMeshLab-EditMode' } else { Join-Path ([IO.Path]::GetTempPath()) 'UnityMeshLab-EditMode' })
)
$ErrorActionPreference = 'Stop'
# ProviderPath: a \\wsl.localhost path stays plain, not 'Microsoft.PowerShell.Core\FileSystem::...'.
$Root = (Resolve-Path -LiteralPath $Root).ProviderPath
$TemplateProject = (Resolve-Path -LiteralPath $TemplateProject).ProviderPath
if (!(Test-Path -LiteralPath $UnityPath -PathType Leaf)) { throw "Unity executable missing: $UnityPath" }
# What Unity wrote last, for an exit code a test run does not give (0, or 2 for cases not passed). A crash on exit
# leaves a complete, passing tests.xml, so the end of the log is the only account of it in the job's output.
function Write-LogTail([string]$Path, [int]$Count = 200) {
    if (!(Test-Path -LiteralPath $Path)) { Write-Output 'unity.log: missing, no last lines to show'; return }
    $lines = @(Get-Content -LiteralPath $Path -Tail $Count)
    Write-Output "unity.log, last $($lines.Count) line(s):"
    foreach ($line in $lines) {
        if ($line.Length -gt 400) { $line = $line.Substring(0, 400) + '...' }
        Write-Output "    > $line"
    }
}
# How the Editor's shutdown went, for every run: the log's lines from Mono's cleanup on (the threads it could not
# stop, the debugger agent). What goes wrong on exit shows there before it shows as an exit code.
function Write-ExitLines([string]$Path) {
    if (!(Test-Path -LiteralPath $Path)) { return }
    $tail = @(Get-Content -LiteralPath $Path -Tail 60)
    $from = -1
    for ($i = $tail.Count - 1; $i -ge 0; $i--) { if ($tail[$i] -match '^Cleanup mono') { $from = $i; break } }
    if ($from -lt 0) { Write-Output 'unity.log: no Mono cleanup in its last 60 lines'; return }
    $lines = @($tail[$from..($tail.Count - 1)] | Where-Object { $_.Trim() } | Select-Object -First 20)
    Write-Output "unity.log, from Mono's cleanup on, $($lines.Count) line(s):"
    foreach ($line in $lines) { Write-Output "    > $line" }
}
# The graphics API the Editor really ran on, as its log names it at start.
function Write-GraphicsApi([string]$Path) {
    if (!(Test-Path -LiteralPath $Path)) { return }
    $line = Select-String -LiteralPath $Path -Pattern '^\s*Version:\s+(Direct3D.*|OpenGL.*|Vulkan.*)$' | Select-Object -First 1
    if ($line) { Write-Output "Graphics API: $($line.Matches[0].Groups[1].Value.Trim())" }
}
# Output is cleared and written: never inside (or around) the template or the source, which stay untouched.
function Test-Overlap([string]$a, [string]$b) {
    $sep = [IO.Path]::DirectorySeparatorChar
    $a = [IO.Path]::GetFullPath($a).TrimEnd('\','/') + $sep; $b = [IO.Path]::GetFullPath($b).TrimEnd('\','/') + $sep
    return $a.StartsWith($b, [StringComparison]::OrdinalIgnoreCase) -or $b.StartsWith($a, [StringComparison]::OrdinalIgnoreCase)
}
foreach ($kept in @($TemplateProject, $Root)) {
    if (Test-Overlap $Output $kept) { throw "Output '$Output' overlaps '$kept', which the run must not change" }
    # The generated project is copied from these trees: inside them it would copy into itself.
    $inside = [IO.Path]::GetFullPath($WorkRoot).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    if ($inside.StartsWith([IO.Path]::GetFullPath($kept).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "WorkRoot '$WorkRoot' is inside '$kept', which the run copies from"
    }
}
$ownedBase = [IO.Path]::GetFullPath($WorkRoot).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
# The generated projects of earlier runs that never reached their own cleanup: a cancelled job or a stopped runner
# ends the run's process before its finally block, and the folders fill the disk (27 GB on one runner). Several
# runners share WorkRoot, so a folder goes only when no run holds it: a run keeps its run.lock open, unshared, until it
# ends, and the system lets the lock go with the process however it ends. A folder with no run.lock is an older copy
# of this script's (or one being made this moment): it goes only when no Editor has its project open (Unity holds
# Temp/UnityLockfile while it runs) and nothing was written anywhere in it for longer than a run may last.
function Test-Held([string]$Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    try { [IO.File]::Open($Path, 'Open', 'ReadWrite', 'None').Dispose(); return $false }
    catch { return $true }
}
function Remove-AbandonedProjects([string]$Base, [int]$IdleSeconds) {
    if (!(Test-Path -LiteralPath $Base -PathType Container)) { return }
    $idleSince = [DateTime]::UtcNow.AddSeconds(-$IdleSeconds)
    foreach ($folder in @(Get-ChildItem -LiteralPath $Base -Directory -Force | Where-Object Name -match '^[0-9a-f]{32}$')) {
        # Never the source or the template, whatever their folder is called.
        if ((Test-Overlap $folder.FullName $Root) -or (Test-Overlap $folder.FullName $TemplateProject)) { continue }
        # Another run may be removing the same folder meanwhile: whatever fails here leaves it, never this run.
        try {
            $lock = Join-Path $folder.FullName 'run.lock'
            if (Test-Path -LiteralPath $lock -PathType Leaf) {
                if (Test-Held $lock) { continue }
            } else {
                if (Test-Held (Join-Path $folder.FullName 'consumer/Temp/UnityLockfile')) { continue }
                if ($folder.LastWriteTimeUtc -gt $idleSince) { continue }
                # Anything written deeper in it (a copy still under way, the log, the import cache): a folder's own time only
                # follows its own entries.
                $latest = Get-ChildItem -LiteralPath $folder.FullName -Recurse -Force | Measure-Object -Property LastWriteTimeUtc -Maximum
                if ($latest.Count -gt 0 -and $latest.Maximum -gt $idleSince) { continue }
            }
            Remove-Item -LiteralPath $folder.FullName -Recurse -Force
            Write-Output "Removed the generated project of an earlier run that did not remove it: $($folder.Name)"
        } catch { Write-Warning "Left the earlier generated project $($folder.Name): $($_.Exception.Message)" }
    }
}
Remove-AbandonedProjects $ownedBase ($TimeoutSeconds + 900)
$ownedProject = Join-Path $ownedBase ([Guid]::NewGuid().ToString('N'))
$packageRoot = Join-Path $ownedProject 'package'
$consumer = Join-Path $ownedProject 'consumer'
$results = Join-Path $ownedProject 'results'
$artifacts = @('tests.xml','unity.log')
$process = $null
$runLock = $null
try {
    New-Item -ItemType Directory -Force -Path $ownedProject | Out-Null
    # Held until the run ends: no other run removes this project meanwhile.
    $runLock = [IO.File]::Open((Join-Path $ownedProject 'run.lock'), 'CreateNew', 'ReadWrite', 'None')
    New-Item -ItemType Directory -Force -Path $packageRoot,$consumer,$results,$Output | Out-Null
    # A run that writes no results must not leave an earlier run's files in Output to be uploaded as its own.
    foreach ($file in $artifacts) {
        $stale = Join-Path $Output $file
        if (Test-Path -LiteralPath $stale) { Remove-Item -LiteralPath $stale -Force }
    }
    foreach ($folder in @('Editor','Tests','Runtime','Plugins','Shaders')) {
        $source = Join-Path $Root $folder
        if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $packageRoot -Recurse }
        if (Test-Path -LiteralPath ($source + '.meta')) { Copy-Item -LiteralPath ($source + '.meta') -Destination $packageRoot }
    }
    Copy-Item -LiteralPath (Join-Path $Root 'package.json') -Destination $packageRoot
    # The guide is part of the package: the window reads its pages from there.
    $guide = Join-Path $Root 'Documentation~/Guide'
    if (Test-Path -LiteralPath $guide) {
        $documentation = Join-Path $packageRoot 'Documentation~'
        New-Item -ItemType Directory -Force -Path $documentation | Out-Null
        Copy-Item -LiteralPath $guide -Destination $documentation -Recurse
    }
    foreach ($folder in @('Assets','ProjectSettings','Packages')) {
        Copy-Item -LiteralPath (Join-Path $TemplateProject $folder) -Destination $consumer -Recurse
    }
    # TEMPORARY CHECK, never merged: the project as Sidecar UV2 Mode leaves it, with Mesh Lab's import step compiled.
    $playerSettings = Join-Path $consumer 'ProjectSettings/ProjectSettings.asset'
    $text = [IO.File]::ReadAllText($playerSettings)
    if ($text -match '(?m)^  scriptingDefineSymbols: \{\}') { $text = $text -replace '(?m)^  scriptingDefineSymbols: \{\}', "  scriptingDefineSymbols:`n    Standalone: MESHLAB_SIDECAR_IMPORT" }
    elseif ($text -match '(?m)^    Standalone: (?=.*$)' -and $text -match '(?ms)^  scriptingDefineSymbols:\s*?\n(?:    [^\n]*\n)*?    Standalone: ') { $text = $text -replace '(?ms)(^  scriptingDefineSymbols:\s*?\n(?:    [^\n]*\n)*?    Standalone: )', '$1MESHLAB_SIDECAR_IMPORT;' }
    else { $text = $text -replace '(?m)^  scriptingDefineSymbols:', "  scriptingDefineSymbols:`n    Standalone: MESHLAB_SIDECAR_IMPORT" }
    [IO.File]::WriteAllText($playerSettings, $text)
    Write-Output ('Defines: ' + (($text -split "`n") | Select-String -Pattern 'scriptingDefineSymbols' -Context 0,3 | Out-String))
    $manifestPath = Join-Path $consumer 'Packages/manifest.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
    $manifest.dependencies['com.sasharx.unitymeshlab'] = 'file:' + $packageRoot.Replace('\','/')
    # The Unity CLI's package: with it Unity compiles Editor/UnityCli, and UnityCliCommandsTests reads it.
    $manifest.dependencies['com.unity.pipeline'] = '1.2.0'
    $testables = @()
    if ($manifest.ContainsKey('testables')) { $testables = @($manifest.testables) }
    if ($testables -notcontains 'com.sasharx.unitymeshlab') { $testables += 'com.sasharx.unitymeshlab' }
    $manifest['testables'] = $testables
    $manifest | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $manifestPath
    # A copied lockfile may bind the template's package to its previous location.
    $lockfile = Join-Path $consumer 'Packages/packages-lock.json'
    if (Test-Path -LiteralPath $lockfile) { Remove-Item -LiteralPath $lockfile }

    # Direct3D 11: under Direct3D 12 this Editor can crash on exit, every test passed, as it saves its pipeline cache
    # (D3D12PipelineCacheLibrary::SaveCache, exit code -1073741819; Documentation~/Dev/Tests/EDITMODE_CI.md).
    # No managed debugger: no test needs one, and its listen socket fails on the native Windows runners.
    $arguments = @('-batchmode','-force-d3d11','-disableManagedDebugger','-projectPath',$consumer,'-runTests','-testPlatform','EditMode',
        '-testResults',(Join-Path $results 'tests.xml'),'-logFile',(Join-Path $results 'unity.log'))
    if ($TestFilter) { $arguments += @('-testFilter',$TestFilter) }
    $start = [Diagnostics.ProcessStartInfo]::new($UnityPath)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
    # Test Runner exits by itself; -quit can stop the editor before results are written.
    $process = [Diagnostics.Process]::Start($start)
    if (!$process.WaitForExit($TimeoutSeconds * 1000)) { throw "Unity EditMode run timed out after $TimeoutSeconds s" }

    $exitCode = $process.ExitCode
    # Before tests.xml is read: a crash in the middle of the run leaves none, or one cut short.
    if ($exitCode -notin 0, 2) { Write-LogTail (Join-Path $results 'unity.log') }
    Write-ExitLines (Join-Path $results 'unity.log')
    Write-GraphicsApi (Join-Path $results 'unity.log')
    $testsPath = Join-Path $results 'tests.xml'
    if (!(Test-Path -LiteralPath $testsPath)) {
        $log = Join-Path $results 'unity.log'
        if (Test-Path -LiteralPath $log) {
            Get-Content -LiteralPath $log | Select-String -Pattern 'error CS|Exception|Aborting' | Select-Object -First 40 | ForEach-Object { Write-Output $_.Line }
        }
        throw "Unity exited with code $exitCode and wrote no test results (compile error or crash; see unity.log)"
    }
    $run = [xml]::new()
    try { $run.Load($testsPath) }
    catch { throw "Unity exited with code $exitCode and tests.xml is not valid XML (cut short?): $($_.Exception.Message)" }
    $summary = $run.DocumentElement
    if ($summary.LocalName -ne 'test-run') { throw "Unity exited with code $exitCode and tests.xml has no NUnit test-run root" }
    $passed = 0
    [void][int]::TryParse($summary.GetAttribute('passed'), [ref]$passed)
    $failed = @($run.SelectNodes("//test-case[@result='Failed']"))
    # A suite fails by itself in OneTimeSetUp / OneTimeTearDown (site SetUp / TearDown), even when
    # every case passed; site Child only repeats a failed case below it.
    $failedSuites = @($run.SelectNodes("//test-suite[@result='Failed' and not(@site='Child')]"))
    Write-Output "Unity tests: $passed passed, $($failed.Count) failed, $($summary.GetAttribute('skipped')) skipped, $($summary.GetAttribute('inconclusive')) inconclusive (of $($summary.GetAttribute('total'))); $($failedSuites.Count) suite errors; run result '$($summary.GetAttribute('result'))'; exit code $exitCode"
    foreach ($case in ($failed | Select-Object -First 100)) {
        $message = $case.SelectSingleNode('failure/message')
        $stack = $case.SelectSingleNode('failure/stack-trace')
        $text = if ($message) { $message.InnerText.Trim() } else { '' }
        if ($text.Length -gt 800) { $text = $text.Substring(0, 800) + '...' }
        Write-Output "FAILED $($case.fullname): $text"
        if ($stack) { ($stack.InnerText.Trim() -split "`n" | Select-Object -First 3) | ForEach-Object { Write-Output "    $($_.Trim())" } }
        $logged = $case.SelectSingleNode('output')
        if ($logged -and $logged.InnerText.Trim()) {
            ($logged.InnerText.Trim() -split "`n" | Select-Object -Last 15) | ForEach-Object {
                $line = $_.Trim()
                if ($line.Length -gt 300) { $line = $line.Substring(0, 300) + '...' }
                Write-Output "    | $line"
            }
        }
    }
    foreach ($suite in ($failedSuites | Select-Object -First 50)) {
        $message = $suite.SelectSingleNode('failure/message')
        $text = if ($message) { $message.InnerText.Trim() } else { '' }
        if ($text.Length -gt 800) { $text = $text.Substring(0, 800) + '...' }
        Write-Output "SUITE ERROR $($suite.GetAttribute('fullname')) (site $($suite.GetAttribute('site'))): $text"
    }
    # Every signal can fail alone: a crash after the XML, a suite error with no failed case,
    # a run Unity itself reports as failed, a filter that ran nothing.
    $reasons = [Collections.Generic.List[string]]::new()
    # Unity exits with 2 whenever the run's result is not Passed, and a run whose only cases not passed are [Ignore]d is
    # 'Skipped:Ignored': with no failed case or suite and some passed, that run passes.
    $runResult = $summary.GetAttribute('result')
    $ignoredOnly = $exitCode -eq 2 -and ($runResult -eq 'Skipped:Ignored' -or ($runResult -eq 'Skipped' -and $summary.GetAttribute('label') -eq 'Ignored')) -and $failed.Count -eq 0 -and $failedSuites.Count -eq 0 -and $passed -gt 0
    if ($exitCode -ne 0 -and -not $ignoredOnly) { $reasons.Add("Unity exited with code $exitCode") }
    if ($failed.Count -ne 0) { $reasons.Add("$($failed.Count) test case(s) failed") }
    if ($failedSuites.Count -ne 0) { $reasons.Add("$($failedSuites.Count) test suite(s) failed in setup or teardown") }
    if ($summary.GetAttribute('result').StartsWith('Failed')) { $reasons.Add("Unity reported the run as '$($summary.GetAttribute('result'))'") }
    if ($passed -le 0) { $reasons.Add('no test passed (none ran?)') }
    if ($reasons.Count -ne 0) { throw "Unity EditMode tests failed: $($reasons -join '; ')" }
} finally {
    if ($process -and !$process.HasExited) { $process.Kill($true); $process.WaitForExit() }
    # A failed copy to Output still fails the run, but never leaves the generated project behind.
    try {
        foreach ($file in $artifacts) {
            $path = Join-Path $results $file
            if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination $Output }
        }
    } finally {
        if ($runLock) { $runLock.Dispose() }
        # Delete only this generated project; never mutate the source or template.
        $resolvedOwned = [IO.Path]::GetFullPath($ownedProject)
        if (!$resolvedOwned.StartsWith($ownedBase + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
            throw 'Refusing cleanup outside the owned EditMode directory'
        }
        for ($attempt = 0; $attempt -lt 5; $attempt++) {
            if (!(Test-Path -LiteralPath $resolvedOwned)) { break }
            try { Remove-Item -LiteralPath $resolvedOwned -Recurse -Force; break }
            catch {
                if ($attempt -eq 4) { Write-Warning "Generated project cleanup failed: $($_.Exception.Message)" }
                else { Start-Sleep -Seconds 1 }
            }
        }
    }
}
