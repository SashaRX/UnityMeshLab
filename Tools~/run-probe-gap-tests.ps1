#requires -Version 7.0
<#
Run in PowerShell 7 on a machine with an activated Unity 6000.2.6f2 editor.
The first run needs Unity Package Manager access (or its populated package cache).
Only a new temporary consumer project and a package copy are opened by Unity;
the source checkout and the game's scenes are never opened or changed.

Example: pwsh -File .\Tools~\run-probe-gap-tests.ps1
Use -UnityPath for a nonstandard installation and -KeepProject to inspect the copy.
#>
param(
    [string]$PackagePath = (Split-Path -Parent $PSScriptRoot),
    [string]$UnityPath = 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe',
    [string]$Output = (Join-Path ([IO.Path]::GetTempPath()) ('UnityMeshLab-ProbeGaps-' + [Guid]::NewGuid().ToString('N'))),
    [ValidateRange(60, 7200)][int]$TimeoutSeconds = 1800,
    [switch]$KeepProject
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$source = (Resolve-Path -LiteralPath $PackagePath).Path
$outputRoot = [IO.Path]::GetFullPath($Output)
$packageInfo = Get-Content -LiteralPath (Join-Path $source 'package.json') -Raw | ConvertFrom-Json
if ($packageInfo.name -ne 'com.sasharx.unitymeshlab') { throw 'PackagePath must point to UnityMeshLab.' }
if (!(Test-Path -LiteralPath $UnityPath -PathType Leaf)) { throw "Unity editor not found: $UnityPath" }
if ((Test-Path -LiteralPath $outputRoot) -or $outputRoot.StartsWith($source + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Output must be a new directory outside the source checkout.'
}
$packageCopy = Join-Path $outputRoot 'package'
$consumer = Join-Path $outputRoot 'consumer'
New-Item -ItemType Directory -Path $outputRoot, $packageCopy, (Join-Path $consumer 'Assets'),
    (Join-Path $consumer 'Packages'), (Join-Path $consumer 'ProjectSettings') | Out-Null
$process = $null
$summaries = [Collections.Generic.List[object]]::new()
try {
    foreach ($folder in @('Editor', 'Tests', 'Runtime', 'Plugins', 'Shaders')) {
        $item = Join-Path $source $folder
        if (Test-Path -LiteralPath $item) { Copy-Item -LiteralPath $item -Destination $packageCopy -Recurse }
        if (Test-Path -LiteralPath "$item.meta") { Copy-Item -LiteralPath "$item.meta" -Destination $packageCopy }
    }
    Copy-Item -LiteralPath (Join-Path $source 'package.json') -Destination $packageCopy
    # Test Framework version follows Tools~/prepare-transfer-benchmark.ps1. The AI module is explicit so the native
    # NavMesh cases cannot disappear because MESHLAB_AI_MODULE was absent from a consumer's manifest.
    $dependencies = @{
        'com.sasharx.unitymeshlab' = 'file:' + $packageCopy.Replace('\', '/')
        'com.unity.test-framework' = '1.6.0'
    }
    foreach ($module in @('ai', 'physics', 'terrain', 'terrainphysics', 'imgui', 'ui', 'jsonserialize',
            'imageconversion', 'animation', 'audio', 'assetbundle', 'unitywebrequest', 'unitywebrequesttexture')) {
        $dependencies['com.unity.modules.' + $module] = '1.0.0'
    }
    @{ dependencies = $dependencies; testables = @('com.sasharx.unitymeshlab') } |
        ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $consumer 'Packages/manifest.json') -Encoding utf8
    'm_EditorVersion: 6000.2.6f2' | Set-Content -LiteralPath (Join-Path $consumer 'ProjectSettings/ProjectVersion.txt') -Encoding utf8
    $hashes = @{}
    Get-ChildItem -LiteralPath $packageCopy -Filter '*.cs' -File -Recurse | ForEach-Object {
        $hashes[[IO.Path]::GetRelativePath($packageCopy, $_.FullName).Replace('\', '/')] =
            (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    @{ source = $source; packageVersion = $packageInfo.version; unity = $UnityPath; expectedUnity = '6000.2.6f2'; files = $hashes } |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $outputRoot 'sources.json') -Encoding utf8
    $runs = @(
        @{ name = 'physics'; suites = @('ProbeGapReachabilityTests') },
        @{ name = 'regression'; suites = @('ProbeBakedPredictionTests', 'ProbeOutdoorTests', 'ProbeRunTests', 'ProbeMovingCentresTests', 'ProbeSceneChangesTests') }
    )
    foreach ($run in $runs) {
        $xmlPath = Join-Path $outputRoot ($run.name + '.xml')
        $logPath = Join-Path $outputRoot ($run.name + '.log')
        $filter = ($run.suites | ForEach-Object { 'SashaRX.UnityMeshLab.Tests.' + $_ }) -join ';'
        # Do not add -quit: the test runner exits after EditMode tests, including the temporary Play Mode transitions.
        $arguments = @('-batchmode', '-projectPath', $consumer, '-runTests', '-testPlatform', 'EditMode',
            '-testFilter', $filter, '-testResults', $xmlPath, '-logFile', $logPath)
        $start = [Diagnostics.ProcessStartInfo]::new($UnityPath)
        $start.UseShellExecute = $false
        foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
        Write-Output "Running $($run.name): $filter"
        $process = [Diagnostics.Process]::Start($start)
        if (!$process.WaitForExit($TimeoutSeconds * 1000)) { throw "Owned Unity $($run.name) run timed out; see $logPath" }
        $exitCode = $process.ExitCode
        if (!(Test-Path -LiteralPath $xmlPath)) { throw "Unity exited $exitCode without test results; see $logPath" }
        [xml]$tests = Get-Content -LiteralPath $xmlPath -Raw
        $result = $tests.'test-run'
        if ($null -eq $result) { throw "Invalid NUnit results: $xmlPath" }
        $summaries.Add(@{ run = $run.name; exitCode = $exitCode; result = [string]$result.result;
            passed = [int]$result.passed; failed = [int]$result.failed; skipped = [int]$result.skipped; xml = $xmlPath; log = $logPath })
        foreach ($failed in $tests.SelectNodes("//test-case[@result='Failed']")) {
            $message = $failed.SelectSingleNode('failure/message')
            Write-Output "FAILED $($failed.fullname): $(if ($message) { $message.InnerText } else { 'No failure message' })"
        }
        if ($exitCode -ne 0 -or $result.result -ne 'Passed' -or [int]$result.failed -ne 0 -or [int]$result.passed -le 0) {
            throw "Unity $($run.name) did not pass; exit=$exitCode, result=$($result.result). See $xmlPath"
        }
        foreach ($suite in $run.suites) {
            if ($tests.SelectNodes("//test-suite[@name='$suite']//test-case[@result='Passed']").Count -eq 0) {
                throw "Required fixture did not execute successfully: $suite"
            }
        }
        if ($run.name -eq 'physics') {
            $native = $tests.SelectNodes("//test-case[@name='ARealGroundNavMeshDoesNotSeedTheTableAboveIt' and @result='Passed']")
            if ($native.Count -ne 1 -or [int]$result.skipped -ne 0) { throw 'Physical/NavMesh cases must execute; skipped cases are not verification.' }
        }
        Write-Output "$($run.name): $($result.passed) passed, $($result.skipped) skipped"
        $process.Dispose()
        $process = $null
    }
} finally {
    if ($process) {
        if (!$process.HasExited) { $process.Kill($true); $process.WaitForExit() }
        $process.Dispose()
    }
    ConvertTo-Json -InputObject @($summaries.ToArray()) -Depth 5 |
        Set-Content -LiteralPath (Join-Path $outputRoot 'results.json') -Encoding utf8
    if (!$KeepProject) {
        # These exact paths were created above under a new output directory; source paths are never cleanup targets.
        foreach ($owned in @($consumer, $packageCopy)) {
            if (Test-Path -LiteralPath $owned) {
                try { Remove-Item -LiteralPath $owned -Recurse -Force }
                catch { Write-Warning "Could not remove temporary copy ${owned}: $($_.Exception.Message)" }
            }
        }
    }
    Write-Output "Results and logs: $outputRoot"
}
