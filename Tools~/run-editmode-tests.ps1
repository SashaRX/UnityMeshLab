#requires -Version 7.0
<#
.SYNOPSIS
Run every EditMode test of the package in a new, isolated Unity project (the
Unity Tests workflow on the self-hosted runner, or by hand).
.DESCRIPTION
The package (Editor, Tests, Runtime, Plugins, Shaders, package.json) is copied
into a generated project next to a copy of the template project, the template's
manifest gains the package and lists it in testables, and Unity runs all
EditMode tests. tests.xml and unity.log are copied to Output. Failed cases are
named in the output. Only the generated project is deleted; the source and the
template are never changed.
.EXAMPLE
pwsh -File Tools~/run-editmode-tests.ps1 -Root . -TemplateProject D:\Unity\MeshLabTemplate -UnityPath 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' -Output D:\Temp\EditMode
#>
param(
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][string]$TemplateProject,
    [Parameter(Mandatory)][string]$UnityPath,
    [Parameter(Mandatory)][string]$Output,
    [string]$TestFilter,
    [int]$TimeoutSeconds = 5400
)
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path -LiteralPath $Root).Path
$TemplateProject = (Resolve-Path -LiteralPath $TemplateProject).Path
if (!(Test-Path -LiteralPath $UnityPath -PathType Leaf)) { throw "Unity executable missing: $UnityPath" }
$ownedBase = [IO.Path]::GetFullPath($(if (Test-Path -LiteralPath 'D:/Temp') { 'D:/Temp/UnityMeshLab-EditMode' } else { Join-Path ([IO.Path]::GetTempPath()) 'UnityMeshLab-EditMode' }))
$ownedProject = Join-Path $ownedBase ([Guid]::NewGuid().ToString('N'))
$packageRoot = Join-Path $ownedProject 'package'
$consumer = Join-Path $ownedProject 'consumer'
$results = Join-Path $ownedProject 'results'
New-Item -ItemType Directory -Force -Path $packageRoot,$consumer,$results,$Output | Out-Null
$process = $null
try {
    foreach ($folder in @('Editor','Tests','Runtime','Plugins','Shaders')) {
        $source = Join-Path $Root $folder
        if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $packageRoot -Recurse }
        if (Test-Path -LiteralPath ($source + '.meta')) { Copy-Item -LiteralPath ($source + '.meta') -Destination $packageRoot }
    }
    Copy-Item -LiteralPath (Join-Path $Root 'package.json') -Destination $packageRoot
    foreach ($folder in @('Assets','ProjectSettings','Packages')) {
        Copy-Item -LiteralPath (Join-Path $TemplateProject $folder) -Destination $consumer -Recurse
    }
    $manifestPath = Join-Path $consumer 'Packages/manifest.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
    $manifest.dependencies['com.sasharx.unitymeshlab'] = 'file:' + $packageRoot.Replace('\','/')
    $testables = @()
    if ($manifest.ContainsKey('testables')) { $testables = @($manifest.testables) }
    if ($testables -notcontains 'com.sasharx.unitymeshlab') { $testables += 'com.sasharx.unitymeshlab' }
    $manifest['testables'] = $testables
    $manifest | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $manifestPath
    # A copied lockfile may bind the template's package to its previous location.
    $lockfile = Join-Path $consumer 'Packages/packages-lock.json'
    if (Test-Path -LiteralPath $lockfile) { Remove-Item -LiteralPath $lockfile }

    $arguments = @('-batchmode','-projectPath',$consumer,'-runTests','-testPlatform','EditMode',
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

    $testsPath = Join-Path $results 'tests.xml'
    if (!(Test-Path -LiteralPath $testsPath)) {
        $log = Join-Path $results 'unity.log'
        if (Test-Path -LiteralPath $log) {
            Get-Content -LiteralPath $log | Select-String -Pattern 'error CS|Exception|Aborting' | Select-Object -First 40 | ForEach-Object { Write-Output $_.Line }
        }
        throw "Unity exited with code $($process.ExitCode) and wrote no test results (compile error or crash; see unity.log)"
    }
    [xml]$run = Get-Content -LiteralPath $testsPath
    $summary = $run.'test-run'
    $failed = @($run.SelectNodes("//test-case[@result='Failed']"))
    Write-Output "Unity tests: $($summary.passed) passed, $($failed.Count) failed, $($summary.skipped) skipped, $($summary.inconclusive) inconclusive (of $($summary.total))"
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
    if ($failed.Count -ne 0 -or [int]$summary.passed -le 0) { throw 'Unity EditMode tests failed or did not execute' }
    # A run can fail without a failed case (a OneTimeSetUp error, a crash after the XML): trust neither alone.
    if (!"$($summary.result)".StartsWith('Passed')) { throw "Unity reported the run as '$($summary.result)'" }
    if ($process.ExitCode -ne 0) { throw "Unity exited with code $($process.ExitCode)" }
} finally {
    if ($process -and !$process.HasExited) { $process.Kill($true); $process.WaitForExit() }
    foreach ($file in @('tests.xml','unity.log')) {
        $path = Join-Path $results $file
        if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination $Output }
    }
    # Delete only this generated project; never mutate the source or template.
    $resolvedOwned = [IO.Path]::GetFullPath($ownedProject)
    if (!$resolvedOwned.StartsWith($ownedBase + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing cleanup outside the owned EditMode directory'
    }
    for ($attempt = 0; $attempt -lt 5; $attempt++) {
        try { Remove-Item -LiteralPath $resolvedOwned -Recurse -Force; break }
        catch {
            if ($attempt -eq 4) { Write-Warning "Generated project cleanup failed: $($_.Exception.Message)" }
            else { Start-Sleep -Seconds 1 }
        }
    }
}
